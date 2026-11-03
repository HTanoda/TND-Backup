using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Tests.Fakes;

/// <summary>ログの呼び出しを (レベル, モジュール, 文言, 例外) として控える ILogger。</summary>
public sealed class RecordingLogger : ILogger
{
    public sealed record Entry(string Level, string Module, string Message, Exception? Exception);

    public List<Entry> Entries { get; } = new();

    public void Info(string module, string message) => Entries.Add(new Entry("INFO", module, message, null));

    public void Warn(string module, string message) => Entries.Add(new Entry("WARN", module, message, null));

    public void Error(string module, string message, Exception? ex = null) => Entries.Add(new Entry("ERROR", module, message, ex));
}
