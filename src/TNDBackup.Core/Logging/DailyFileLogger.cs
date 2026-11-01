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
/// </summary>
public sealed class DailyFileLogger : ILogger, IDisposable
{
    private const int MaxRetries = 3;
    private const int RetryDelayMilliseconds = 15;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly Func<DateTime> _clock;
    private bool _disposed;

    public DailyFileLogger(string directory, Func<DateTime>? clock = null)
    {
        _directory = Path.GetFullPath(directory);
        _clock = clock ?? (() => DateTime.Now);
        Directory.CreateDirectory(_directory);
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

    /// <summary>ファイルは行ごとに閉じているので、閉じるものは無い。以後の書き込みを <see cref="ObjectDisposedException"/> にするだけ。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }
    }
}
