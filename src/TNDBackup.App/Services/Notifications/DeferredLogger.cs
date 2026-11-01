using TNDBackup.Core.Logging;

namespace TNDBackup.App.Services.Notifications;

/// <summary>
/// 書いた行をためておき、あとで本物のロガーへ写す。画面なしの実行で <see cref="ToastObserver"/> に渡す。
/// <para>
/// 観測者が呼ばれる間は HeadlessRun の <see cref="DailyFileLogger"/> が同じ日次ログを開いたままにしている
/// (FileShare.Read)。同じファイルへ 2 つ目の DailyFileLogger を開くと共有違反になり、その失敗は握りつぶされて
/// 行が黙って消える (実測)。そのため実行中はここにため、HeadlessRun が終わってログを閉じたあとで同じ置き場の
/// ログへ写す (<see cref="Program"/>)。時刻は写した時点のものになる (観測者のあとに残る処理は締めの 1 行だけ)。
/// </para>
/// </summary>
internal sealed class DeferredLogger : ILogger
{
    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];

    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count == 0;
            }
        }
    }

    public void Info(string module, string message) => Add(new Entry(Level.Info, module, message, null));

    public void Warn(string module, string message) => Add(new Entry(Level.Warn, module, message, null));

    public void Error(string module, string message, Exception? ex = null) => Add(new Entry(Level.Error, module, message, ex));

    /// <summary>ためた行を順に target へ書き、ためた分を空にする。</summary>
    public void FlushTo(ILogger target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Entry[] entries;
        lock (_gate)
        {
            entries = [.. _entries];
            _entries.Clear();
        }

        foreach (var e in entries)
        {
            // 既定の腕 (_) は書かない (Level に値を足したら書き忘れをビルドで止める)。
            Action write = e.Level switch
            {
                Level.Info => () => target.Info(e.Module, e.Message),
                Level.Warn => () => target.Warn(e.Module, e.Message),
                Level.Error => () => target.Error(e.Module, e.Message, e.Exception),
            };
            write();
        }
    }

    private void Add(Entry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }
    }

    private enum Level
    {
        Info,
        Warn,
        Error,
    }

    private sealed record Entry(Level Level, string Module, string Message, Exception? Exception);
}
