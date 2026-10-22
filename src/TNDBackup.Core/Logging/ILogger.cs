namespace TNDBackup.Core.Logging;

public interface ILogger
{
    void Info(string module, string message);
    void Warn(string module, string message);
    void Error(string module, string message, Exception? ex = null);
}

/// <summary>何も書かないロガー。テストやログ不要の場面で使う。</summary>
public sealed class NullLogger : ILogger
{
    public void Info(string module, string message) { }
    public void Warn(string module, string message) { }
    public void Error(string module, string message, Exception? ex = null) { }
}
