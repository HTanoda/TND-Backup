using Microsoft.UI.Dispatching;
using TNDBackup.Core.Logging;
using TNDBackup.Core.State;

namespace TNDBackup.App.Services;

/// <summary>
/// state.json の変更を見張り、読み直した状態を UI スレッドに渡す (予約の実行が終わったら状態画面が更新される)。
/// 変更の通知は 500 ms まとめてから読む (書き込みは一時ファイル → 置き換えなので、通知が数回続く)。
/// 読み込みはバックグラウンドで行い、壊れている・読めないときはログに Warn を書いて前の状態のまま (何も渡さない)。
/// 古い読み込みが新しい読み込みより後に終わっても、新しいほうだけを渡す。画面の実行が状態を記録したときは
/// <see cref="Invalidate"/> で世代を進め、それより前に始まった読み込みを捨てる。UI スレッドで作り、UI スレッドで Dispose する。
/// </summary>
internal sealed class StateWatcher : IDisposable
{
    private const string Module = "status";
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(500);

    private readonly string _statePath;
    private readonly ILogger _log;
    private readonly DispatcherQueue _queue;
    private readonly Action<RunState> _loaded;
    private readonly DispatcherQueueTimer _timer;
    private readonly FileSystemWatcher? _watcher;

    /// <summary>読み込みの通し番号 (UI スレッドだけが読み書きする)。最後に始めたものだけを渡す。</summary>
    private int _generation;
    private bool _disposed;

    /// <param name="loaded">読み直せた状態 (UI スレッドで呼ぶ)。前と同じ中身でも呼ぶ (比べるのは受け取る側)。</param>
    public StateWatcher(string dataRoot, string statePath, ILogger log, DispatcherQueue queue, Action<RunState> loaded)
    {
        _statePath = statePath;
        _log = log;
        _queue = queue;
        _loaded = loaded;

        _timer = queue.CreateTimer();
        _timer.Interval = Debounce;
        _timer.IsRepeating = false;
        _timer.Tick += OnTick;

        try
        {
            _watcher = new FileSystemWatcher(dataRoot, Path.GetFileName(statePath))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Deleted += OnFileEvent;
            _watcher.Renamed += OnFileEvent;
            _watcher.Error += OnWatcherError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            // 見張れなくても、ウインドウのアクティブ化と画面からの実行では読み直す。
            _log.Warn(Module, $"状態ファイルの変更を見張れません (ウインドウを前面に出したときに読み直します): {ex.GetType().Name}: {ex.Message}");
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    /// <summary>今すぐ読み直す (ウインドウのアクティブ化など。UI スレッドから)。待っているまとめは取り消す。</summary>
    public void ReloadNow()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
        _ = LoadAsync();
    }

    /// <summary>
    /// 読み込みの世代を進める (UI スレッドから)。画面の実行が状態を記録して表示に写したときに呼ぶ:
    /// それより前に始まった読み込みの結果は、記録より古い中身かもしれないので渡さない。続けて <see cref="ReloadNow"/> で読み直すこと。
    /// </summary>
    public void Invalidate()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
        _generation++;
    }

    /// <summary>FileSystemWatcher のスレッドから。UI スレッドでまとめの時計をかけ直す。</summary>
    private void OnFileEvent(object sender, FileSystemEventArgs e) => _queue.TryEnqueue(Restart);

    /// <summary>通知のあふれなど。何が変わったか分からないので読み直す。</summary>
    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _log.Warn(Module, "状態ファイルの見張りで通知を取りこぼした可能性があります。読み直します: " + e.GetException().Message);
        _queue.TryEnqueue(Restart);
    }

    private void Restart()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
        _timer.Start();
    }

    private void OnTick(DispatcherQueueTimer sender, object args) => _ = LoadAsync();

    private async Task LoadAsync()
    {
        var generation = ++_generation;
        RunState state;
        try
        {
            var path = _statePath;
            state = await Task.Run(() => StateStore.Load(path));
        }
        catch (Exception ex) when (ex is StateLoadException or IOException or UnauthorizedAccessException)
        {
            // 書き込みの途中・壊れている・見に行けない。前の状態のまま (空の状態で上書きしない)。
            _log.Warn(Module, $"状態ファイルを読み直せませんでした (前の表示のままにします): {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (_disposed || generation != _generation)
        {
            return;
        }

        _loaded(state);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnFileEvent;
            _watcher.Created -= OnFileEvent;
            _watcher.Deleted -= OnFileEvent;
            _watcher.Renamed -= OnFileEvent;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
        }
    }
}
