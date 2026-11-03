using System.Globalization;
using System.Text;

namespace TNDBackup.Core.Logging;

/// <summary>
/// logs\app-YYYYMMDD.log へ 1 行ずつ追記するロガー。
/// <para>
/// <b>1 行ごとに開いて、書いて、閉じる</b> (FileShare.ReadWrite)。画面を出す起動が窓を開いている間も、予約の実行
/// (別のプロセス) が同じ日次ログへ書けるようにするため。ファイルを開いたままにすると、ほかのプロセスの追記は
/// 共有違反になり、その失敗は握りつぶされて行が黙って消える。共有違反 (相手が一瞬だけ開いている) は数回まで
/// 待ってやり直し、それでも書けなければその行はあきらめる (<see cref="TryError"/> は null)。
/// 例外の詳細の複数行は 1 回の書き込みにまとめ、ほかのプロセスの行と混ざらないようにする。
/// </para>
/// <para>
/// 開いて書いて閉じる区間は名前付き Mutex (<c>Global\TNDBackup.Log</c>、作れなければ <c>Local\TNDBackup.Log</c>) で
/// プロセスをまたいで直列化する。追記の位置は開いた時点の末尾なので、同時に開いた 2 つの書き込みは同じ位置に重なり、
/// 片方の行が消える。待つのは最大 2 秒で、取れなければそのまま書く (ログを落とすより競合のほうがまし)。
/// 相手が持ったまま終了した (AbandonedMutexException) ときは取れたものとして扱う。
/// </para>
/// </summary>
public sealed class DailyFileLogger : ILogger, IDisposable
{
    private const int MaxRetries = 3;
    private const int RetryDelayMilliseconds = 15;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int MutexWaitMilliseconds = 2000;

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly string[] MutexNames = [@"Global\TNDBackup.Log", @"Local\TNDBackup.Log"];

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly Func<DateTime> _clock;
    private readonly Mutex? _crossProcess;
    private bool _disposed;

    public DailyFileLogger(string directory, Func<DateTime>? clock = null)
    {
        _directory = Path.GetFullPath(directory);
        _clock = clock ?? (() => DateTime.Now);
        Directory.CreateDirectory(_directory);
        _crossProcess = OpenSharedMutex();
    }

    /// <summary>名前付き Mutex を開く (無ければ作る)。Global が駄目なら Local、それも駄目なら null (直列化なしで書く)。</summary>
    private static Mutex? OpenSharedMutex()
    {
        foreach (var name in MutexNames)
        {
            try
            {
                return new Mutex(initiallyOwned: false, name);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
            {
                // 次の名前を試す
            }
        }

        return null;
    }

    /// <summary>Mutex を待つ。取れたら true (呼び出し側が手放す)。取れない・Mutex が無いなら false (直列化なしで書く)。</summary>
    private bool AcquireCrossProcess()
    {
        if (_crossProcess is null)
            return false;
        try
        {
            return _crossProcess.WaitOne(MutexWaitMilliseconds);
        }
        catch (AbandonedMutexException)
        {
            return true;   // 前の持ち主が手放さずに終わった。所有権はこちらに移っている
        }
    }

    public void Info(string module, string message) => Write("INFO", module, message);
    public void Warn(string module, string message) => Write("WARN", module, message);
    public void Error(string module, string message, Exception? ex = null)
        => Write("ERROR", module, message, ex);

    /// <summary>
    /// Error を 1 行書き、<b>書けたファイルのパス</b>を返す (書けなければ null)。<see cref="Error"/> は IO / 権限の失敗を握りつぶして普通に戻るので、
    /// 「書けたか」を知って利用者への案内を決める呼び出し側はこちらを使う。
    /// 閉じたあとは <see cref="ObjectDisposedException"/>。パスは書いた時点の日付のファイル。
    /// </summary>
    public string? TryError(string module, string message, Exception? ex = null) => Write("ERROR", module, message, ex);

    private string? Write(string level, string module, string message, Exception? ex = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = _clock();
            var path = Path.Combine(_directory, AppPaths.LogFileName(now));
            var bytes = Utf8NoBom.GetBytes(Format(now, level, module, message, ex));

            var held = AcquireCrossProcess();
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        // 開いてすぐ 1 回で書く (追記の位置は開いた時点の末尾。開いてから書くまでを短くする)。
                        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        {
                            stream.Write(bytes);
                        }

                        return path;
                    }
                    catch (IOException failure) when (IsSharingViolation(failure) && attempt < MaxRetries)
                    {
                        Thread.Sleep(RetryDelayMilliseconds);
                    }
                    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                    {
                        // ログの失敗で呼び出し側のエラー回復を止めない。次の行はまた開き直す。
                        return null;
                    }
                }
            }
            finally
            {
                if (held)
                    _crossProcess!.ReleaseMutex();
            }
        }
    }

    private static string Format(DateTime now, string level, string module, string message, Exception? ex)
    {
        var text = new StringBuilder();
        var timestamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        text.Append(timestamp).Append(" [").Append(level).Append("] ").Append(SingleLine(module)).Append(": ")
            .Append(SingleLine(message)).Append(Environment.NewLine);
        if (ex is not null)
        {
            text.Append("    HResult: 0x").Append(ex.HResult.ToString("X8", CultureInfo.InvariantCulture)).Append(Environment.NewLine);
            using var details = new StringReader(ex.ToString());
            while (details.ReadLine() is { } line)
                text.Append("    ").Append(line).Append(Environment.NewLine);
        }

        return text.ToString();
    }

    private static bool IsSharingViolation(IOException failure)
        => (failure.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation;

    private static string SingleLine(string value) => value.Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>ファイルは行ごとに閉じているので、閉じるのは Mutex だけ。以後の書き込みは <see cref="ObjectDisposedException"/>。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _crossProcess?.Dispose();
        }
    }
}
