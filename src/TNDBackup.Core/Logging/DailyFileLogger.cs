using System.Globalization;
using System.Text;

namespace TNDBackup.Core.Logging;

public sealed class DailyFileLogger : ILogger, IDisposable
{
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly Func<DateTime> _clock;
    private StreamWriter? _writer;
    private DateTime _date;
    private string? _path;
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
            try
            {
                var now = _clock();
                if (_writer is null || _date != now.Date)
                {
                    CloseWriter();
                    var path = Path.Combine(_directory, AppPaths.LogFileName(now));
                    _writer = new StreamWriter(path, append: true, new UTF8Encoding(false));
                    _writer.AutoFlush = true;
                    _path = path;
                    _date = now.Date;
                }

                var timestamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                _writer.WriteLine($"{timestamp} [{level}] {SingleLine(module)}: {SingleLine(message)}");
                if (ex is not null)
                {
                    _writer.WriteLine($"    HResult: 0x{ex.HResult:X8}");
                    using var details = new StringReader(ex.ToString());
                    while (details.ReadLine() is { } line)
                        _writer.WriteLine($"    {line}");
                }

                return _path;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // ログの失敗で呼び出し側のエラー回復を止めない。次回また開き直す。
                CloseWriter();
                return null;
            }
        }
    }

    private static string SingleLine(string value) => value.Replace('\r', ' ').Replace('\n', ' ');

    private void CloseWriter()
    {
        var writer = _writer;
        _writer = null;
        try
        {
            writer?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Dispose がバッファを書き出すときに同じ書き込み失敗に当たることがある。
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            CloseWriter();
        }
    }
}
