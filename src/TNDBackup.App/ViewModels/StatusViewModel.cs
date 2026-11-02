using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using TNDBackup.App.Services;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Scheduling;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.State;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>対象ごとの前回集計の 1 行 (表示用。作り直して入れ替える)。</summary>
public sealed class SourceRowItem(string name, string lastSuccessText, bool isStale, string streakText, bool showStreak)
{
    public string Name { get; } = name;

    public string LastSuccessText { get; } = lastSuccessText;

    public bool IsStale { get; } = isStale;

    public bool IsNotStale => !IsStale;

    public string StreakText { get; } = streakText;

    public bool ShowStreak { get; } = showStreak;
}

/// <summary>
/// 状態画面 (と初回の案内のお試し実行) の中身。メインウインドウが 1 つ持ち、ページを行き来しても実行と結果を保つ。
/// <para>
/// 実行 (今すぐ / お試し / このまま実行) は画面なしの実行 (HeadlessRun) と同じ順序: settings.json を読む → state.json を読む →
/// BackupRunner → 表示 → 記録してよいとき (HeadlessRun.ShouldRecord) だけ StateStore.Save。取り消し・robocopy を止められない・
/// そのほかの失敗は 1 行の案内とログ。画面からの実行はトーストを出さない (ToastObserver を作らない)。
/// </para>
/// <para>
/// ファイル・COM (予約)・保存先の確認はすべてバックグラウンドで行い、結果を UI スレッドに戻す。UI スレッドから使う。
/// state.json の変更 (予約の実行の終わり) は <see cref="StateWatcher"/> が知らせる。
/// </para>
/// </summary>
public sealed class StatusViewModel : ObservableObject, IDisposable
{
    private const string Module = "status";
    private const int MaxProgressLines = 200;
    private static readonly TimeSpan DeletedSizeBudget = TimeSpan.FromSeconds(60);

    private readonly AppServices _services;
    private readonly SettingsViewModel _settings;
    private readonly IUiHost _ui;
    private readonly ITaskScheduler _scheduler;
    private readonly Action _openSettings;
    private readonly Action _openStatus;
    private readonly MirrorCleanup _cleanup;
    private readonly StateWatcher? _watcher;
    private readonly DispatcherQueue _queue;
    private readonly DispatcherQueueTimer _clock;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>画面の中の実行・整理の削除・復元の排他 (復元の画面と共有)。</summary>
    private readonly OperationGate _gate;

    private RunState _state;
    private RunReport? _shownReport;
    private bool _disposed;

    // 実行
    private CancellationTokenSource? _runCts;
    private bool _isRunning;
    private bool _isDryRunning;
    private bool _isCancelling;
    private Action? _afterRun;

    /// <summary>閉じるのを待っている実行が robocopy を止められずに終わったとき、閉じるのを拒否する口 (MainWindow)。</summary>
    private Action? _afterRunVeto;

    /// <summary>
    /// 「中止」の受け付けと、Runner が返ったあとの「もう中止しない」の境目を 1 つにする錠 (UI スレッドの Cancel と
    /// バックグラウンドの ExecuteAsync が取り合う)。
    /// </summary>
    private readonly object _commitLock = new();

    /// <summary>Runner が返り、中止を受け付けない段に入った (記録と表示は最後まで行う)。_commitLock の中で書く。</summary>
    private volatile bool _runCommitted;

    // 結果
    private string _resultTitle = string.Empty;
    private string _resultTimeText = string.Empty;
    private string _resultFinalLine = string.Empty;
    private StatusLevel _resultLevel = StatusLevel.Normal;

    // 予約
    private string _nextRunText = string.Empty;

    // 保存先
    private int _infoGeneration;
    private CancellationTokenSource? _infoCts;
    private string? _checkedDestinationPath;
    private bool _isCheckingDestination;
    private DestinationCheck? _destinationCheck;
    private bool _isCountingDays;
    private int? _dayCount;
    private bool _isEstimatingDeleted;
    private FolderSizeEstimate? _deletedSize;
    private bool _orphansUnknown;

    // 整理
    private IReadOnlyList<string> _orphanPaths = [];
    private IReadOnlyList<string> _remnantPaths = [];
    private RemnantScanState _remnantState = RemnantScanState.NotScanned;
    private int _remnantUnchecked;
    private bool _isScanningRemnants;
    private CancellationTokenSource? _remnantCts;

    /// <summary>整理の確認のダイアログから削除の終わりまで真 (実行と整理は同時にしない)。</summary>
    private bool _isCleanupBusy;

    /// <summary>削除そのもの (ダイアログを閉じたあと) の間だけ真。ウインドウを閉じるのはこれが終わるまで待つ。</summary>
    private bool _isDeleting;

    private CancellationTokenSource? _deleteCts;
    private Action? _afterDelete;

    /// <summary>
    /// 候補を調べたときの設定の世代 (StatusPageRules.CleanupGeneration)。今の世代と違えば候補は古い (捨てて調べ直す。削除もしない)。
    /// </summary>
    private string? _orphanGeneration;
    private string? _remnantGeneration;

    /// <summary>画面の設定が保存し直された回数 (UI スレッドだけが読み書きする)。候補を調べ始めたときの値と比べる。</summary>
    private int _settingsVersion;

    /// <summary>最後に数えた設定 (SettingsViewModel.Current は保存に成功したときだけ替わる)。</summary>
    private BackupSettings? _lastSettings;

    /// <summary>最後に始めた保存先の確認 (対象から外れた複製を含む) が使った <see cref="_settingsVersion"/>。</summary>
    private int _refreshVersion = -1;

    /// <summary>最後に始めた除外の残りの走査が使った <see cref="_settingsVersion"/>。</summary>
    private int _remnantVersion = -1;

    /// <param name="openSettings">設定の画面に移る (保存先が未設定のときの案内から)。</param>
    /// <param name="openStatus">状態の画面に移る (初回の案内の「あとで」から)。</param>
    public StatusViewModel(AppServices services, SettingsViewModel settings, IUiHost ui, ITaskScheduler scheduler,
                           Action openSettings, Action openStatus)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _openSettings = openSettings ?? throw new ArgumentNullException(nameof(openSettings));
        _openStatus = openStatus ?? throw new ArgumentNullException(nameof(openStatus));
        _cleanup = new MirrorCleanup(services.Log);
        _state = services.State;

        var queue = DispatcherQueue.GetForCurrentThread();
        _queue = queue;
        _watcher = new StateWatcher(services.Paths.DataRoot, services.Paths.StatePath, services.Log, queue, OnStateLoaded);

        // 「N 分前」を時間の経過に合わせて書き直す (表示だけ。ファイルは読まない)。
        _clock = queue.CreateTimer();
        _clock.Interval = TimeSpan.FromMinutes(1);
        _clock.IsRepeating = true;
        _clock.Tick += OnClockTick;
        _clock.Start();

        _lastSettings = settings.Current;
        _settings.PropertyChanged += OnSettingsChanged;
        _gate = services.Operations;
        _gate.Changed += OnGateChanged;

        ShowReport(_state.LastReport, null);
        RebuildSourceRows();
    }

    // ---- 全体 ----

    /// <summary>実行の結果 (中断・失敗など) の案内。ページの上のほうに出す。</summary>
    public InfoMessage Message { get; } = new();

    /// <summary>保存先を開けなかったときの案内。</summary>
    public InfoMessage DestinationMessage { get; } = new();

    /// <summary>対象から外れた複製・除外の残りの整理の結果。</summary>
    public InfoMessage CleanupMessage { get; } = new();

    // ---- 最終成功と次回 ----

    public string LastSuccessText => FormatRelative(StatusPageRules.DescribeLastSuccess(_state.LastSuccess, DateTimeOffset.Now));

    /// <summary>48 時間を超えた (赤で出す)。</summary>
    public bool IsLastSuccessStale => StatusPageRules.DescribeLastSuccess(_state.LastSuccess, DateTimeOffset.Now).IsStale;

    public bool IsLastSuccessNotStale => !IsLastSuccessStale;

    public string NextRunText => _nextRunText;

    // ---- 実行 ----

    public bool IsRunning => _isRunning;

    /// <summary>「今すぐバックアップ」「お試し実行」を押せる (実行中・整理中でなく、設定に実行を止める問題が無い)。</summary>
    public bool CanStart => !_isRunning && !_isCleanupBusy && !IsBlockedByRestore && _settings.CanRun;

    /// <summary>復元の画面で復元が進んでいる (実行と整理の削除は始められない。理由をボタンの横に出す)。</summary>
    private bool IsBlockedByRestore => _gate.Busy == OperationKind.Restore;

    /// <summary>整理の削除のボタンの近くに「復元の実行中は始められません」を出すか。</summary>
    public bool ShowCleanupBlockedReason => IsBlockedByRestore;

    public string BlockedByRestoreText => Strings.Get("Status_BlockedByRestore");

    /// <summary>中止を押せる (実行中で、まだ中止していない。Runner が返ったあとは記録まで進むので押せない)。</summary>
    public bool CanCancel => _isRunning && !_isCancelling && !_runCommitted;

    public string RunningText => _isCancelling
        ? Strings.Get("Status_Cancelling")
        : _isDryRunning ? Strings.Get("Status_DryRunning") : Strings.Get("Status_Running");

    /// <summary>
    /// 実行できない理由をボタンの横に出すか (復元の実行中、または設定に実行を止める問題があるとき。
    /// 保存先が未設定のときは上の案内が言うので出さない)。
    /// </summary>
    public bool ShowRunBlockedReason => IsBlockedByRestore
                                        || (!_settings.CanRun && DestinationConfig == Headless.DestinationConfig.Ok);

    public string RunBlockedText => IsBlockedByRestore
        ? Strings.Get("Status_BlockedByRestore")
        : _settings.CanRun
            ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_RunBlocked"), _settings.RunBlockedReason);

    /// <summary>進捗の行 (最後の <see cref="MaxProgressLines"/> 行だけを残す)。</summary>
    public ObservableCollection<string> ProgressLines { get; } = [];

    public bool HasProgress => ProgressLines.Count > 0;

    // ---- 今回の結果 ----

    public bool HasResult => _shownReport is not null;

    public bool HasNoResult => _shownReport is null;

    public string ResultTitle => _resultTitle;

    public string ResultTimeText => _resultTimeText;

    public ObservableCollection<string> ResultLines { get; } = [];

    public string ResultFinalLine => _resultFinalLine;

    public StatusLevel ResultLevel => _resultLevel;

    /// <summary>「このまま実行」を出すか (出している結果に歯止めで止めた対象がある)。押せるかは <see cref="CanStart"/>。</summary>
    public bool ShowGuardOverride => StatusPageRules.OffersGuardOverride(_shownReport);

    // ---- 保存先 ----

    private DestinationConfig DestinationConfig => StatusPageRules.ClassifyDestination(_settings.Current, Environment.MachineName);

    /// <summary>保存先が未設定・設定が正しくないときの案内を出すか。</summary>
    public bool ShowDestinationNotice => DestinationConfig != Headless.DestinationConfig.Ok;

    public string DestinationNoticeText => StatusPageRules.DestinationConfigKey(DestinationConfig) switch
    {
        "Status_DestinationNotSet" => Strings.Get("Status_DestinationNotSet"),
        "Status_DestinationInvalid" => Strings.Get("Status_DestinationInvalid"),
        _ => string.Empty,
    };

    public bool ShowDestinationDetails => !ShowDestinationNotice;

    public string DestinationPathText => _settings.Current.Destination?.Path ?? string.Empty;

    private DestinationStateDisplay? DestinationDisplay => !_isCheckingDestination && _destinationCheck is { } check
        ? StatusPageRules.DescribeDestination(check.Status, _state.DestinationMissingSince, DateTimeOffset.Now)
        : null;

    public string DestinationStateText => DestinationDisplay is { } d
        ? string.Format(CultureInfo.CurrentCulture, Strings.Get(d.Key), d.Days)
        : Strings.Get("Status_Checking");

    public bool IsDestinationStateNormal => DestinationDisplay is not { Level: StatusLevel.Warning or StatusLevel.Error };

    public bool IsDestinationStateWarning => DestinationDisplay is { Level: StatusLevel.Warning };

    public bool IsDestinationStateError => DestinationDisplay is { Level: StatusLevel.Error };

    public string FreeSpaceText => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_FreeSpace"),
        _isCheckingDestination || _destinationCheck is null
            ? Strings.Get("Status_Checking")
            : StatusPageRules.FreeSpaceText(_destinationCheck.FreeBytes, Strings.Get("Status_Unknown")));

    public string DeletedText
    {
        get
        {
            string days, size;
            if (_isCheckingDestination || _isCountingDays)
            {
                days = Strings.Get("Status_Checking");
            }
            else if (_destinationCheck?.Status != DestinationStatus.Ok || _dayCount is not { } count)
            {
                days = Strings.Get("Status_Unknown");
            }
            else
            {
                days = string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_DeletedDays"), count);
            }

            if (_isEstimatingDeleted)
            {
                size = Strings.Get("Size_Calculating");
            }
            else if (_deletedSize is { } estimate && _destinationCheck?.Status == DestinationStatus.Ok)
            {
                size = Formatters.SizeEstimate(estimate);
            }
            else
            {
                size = Strings.Get("Status_Unknown");
            }

            return string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Deleted"), days, size);
        }
    }

    // ---- 対象ごとの前回集計 ----

    public ObservableCollection<SourceRowItem> SourceRows { get; } = [];

    public bool HasSourceRows => SourceRows.Count > 0;

    public bool HasNoSourceRows => SourceRows.Count == 0;

    // ---- 対象から外れた複製・除外の残り ----

    /// <summary>対象から外れた複製の名前 (保存先の PC 名フォルダーの直下)。</summary>
    public ObservableCollection<string> OrphanNames { get; } = [];

    public string OrphanSummaryText
    {
        get
        {
            if (_destinationCheck?.Status != DestinationStatus.Ok || _isCheckingDestination)
            {
                return Strings.Get("Status_Orphans_NeedDestination");
            }

            if (_orphansUnknown)
            {
                return string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Orphans_Unknown"), _services.Paths.LogDir);
            }

            return _orphanPaths.Count == 0
                ? Strings.Get("Status_Orphans_None")
                : string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Orphans_Count"), _orphanPaths.Count);
        }
    }

    public bool CanDeleteOrphans => _orphanPaths.Count > 0 && !_isCleanupBusy && !_isRunning && !IsBlockedByRestore && IsDestinationVerified;

    /// <summary>除外の残り (保存先の PC 名フォルダーからの相対パス)。</summary>
    public ObservableCollection<string> RemnantNames { get; } = [];

    /// <summary>除外の残りの欄の 1 行 (「ありません」はすべての対象を確かめられたときだけ。失敗は「確かめられませんでした」)。</summary>
    public string RemnantSummaryText
    {
        get
        {
            var summary = StatusPageRules.DescribeRemnants(_remnantState, _remnantPaths.Count, _remnantUnchecked);
            var log = _services.Paths.LogDir;
            return summary.Key switch
            {
                null => string.Empty,
                "Status_Remnants_Stale" => Strings.Get("Status_Remnants_Stale"),
                "Status_Remnants_ScanFailed" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_ScanFailed"), log),
                "Status_Remnants_None" => Strings.Get("Status_Remnants_None"),
                "Status_Remnants_Count" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_Count"), summary.Count),
                "Status_Remnants_PartialNone" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_PartialNone"),
                    summary.Unchecked, log),
                "Status_Remnants_PartialCount" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_PartialCount"),
                    summary.Count, summary.Unchecked, log),
                _ => string.Empty,
            };
        }
    }

    public bool IsScanningRemnants => _isScanningRemnants;

    public bool CanScanRemnants => !_isScanningRemnants && !_isCleanupBusy && !_isRunning && IsDestinationVerified;

    public bool CanDeleteRemnants => _remnantPaths.Count > 0 && !_isScanningRemnants && !_isCleanupBusy && !_isRunning
                                     && !IsBlockedByRestore && IsDestinationVerified;

    public bool IsCleanupBusy => _isCleanupBusy;

    /// <summary>保存先に届き、目印が一致した (この画面の最後の確認で)。整理は Delete が直前にもう一度照合する。</summary>
    private bool IsDestinationVerified => !_isCheckingDestination && _destinationCheck?.Status == DestinationStatus.Ok
                                          && DestinationConfig == Headless.DestinationConfig.Ok;

    // ---- ページ・ウインドウから ----

    /// <summary>状態画面が出た: 予約・保存先・状態ファイルを確かめ直す。</summary>
    public void OnPageShown()
    {
        if (_disposed)
        {
            return;
        }

        _watcher?.ReloadNow();
        ClearRemnants();
        _ = RefreshScheduleAsync();
        _ = RefreshDestinationAsync();
        Notify();
    }

    /// <summary>ウインドウが前面に来た: 状態ファイルを読み直す (変わっていれば画面を合わせる)。</summary>
    public void OnWindowActivated()
    {
        if (!_disposed)
        {
            _watcher?.ReloadNow();
        }
    }

    public void OpenSettings() => _openSettings();

    public void OpenStatus() => _openStatus();

    /// <summary>設定の中身 (初回の案内が保存先・対象・予約の部品に渡す。設定画面と同じインスタンス)。</summary>
    public SettingsViewModel Settings => _settings;

    /// <summary>
    /// ウインドウを閉じようとしたとき。実行中なら取り消して、終わってから close を呼ぶ (robocopy を残して終わらないため)。
    /// 整理の削除の途中なら、項目の境目で止めてから close を呼ぶ。閉じるのを待たせたら true。
    /// robocopy を止められなかったときは close を呼ばずに veto を呼ぶ (案内を残す。ほかの待ちの終わりでも閉じさせない。
    /// もう一度閉じるを押せば、そのときは閉じる)。
    /// </summary>
    public bool DeferCloseWhileRunning(Action close, Action veto)
    {
        if (_isRunning)
        {
            _services.Log.Info(Module, "実行中にウインドウを閉じようとしたため、取り消してから閉じます。");
            _afterRun = close;
            _afterRunVeto = veto;
            Cancel();
            return true;
        }

        if (_isDeleting)
        {
            _services.Log.Info(Module, "整理の削除の途中でウインドウを閉じようとしたため、止めてから閉じます。");
            _afterDelete = close;
            try
            {
                _deleteCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 終わった直後。
            }

            return true;
        }

        return false;
    }

    // ---- 実行 ----

    /// <summary>「今すぐバックアップ」(間引きを無視する)。</summary>
    public Task RunNowAsync() => RunAsync(dryRun: false, overrideGuard: false);

    /// <summary>「このまま実行」(歯止めを外す)。前回の結果に歯止めで止めた対象があるときだけ出す。</summary>
    public Task ContinueDespiteGuardAsync() => RunAsync(dryRun: false, overrideGuard: true);

    /// <summary>「お試し実行」(保存先に何も書かず、state.json も変えない)。</summary>
    public Task DryRunAsync() => RunAsync(dryRun: true, overrideGuard: false);

    /// <summary>
    /// 「中止」。robocopy を止めて、記録はしない。Runner が返ったあと (記録に進んだあと) は受け付けない
    /// (受け付けたように見せて、実際には記録と表示が最後まで進むのを防ぐ)。
    /// </summary>
    public void Cancel()
    {
        if (_runCts is not { } cts || _isCancelling)
        {
            return;
        }

        lock (_commitLock)
        {
            if (_runCommitted)
            {
                return;
            }

            _isCancelling = true;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 終わった直後。
            }
        }

        NotifyRun();
    }

    private async Task RunAsync(bool dryRun, bool overrideGuard)
    {
        // 画面の中の排他は押した瞬間に (同期で) 取る。復元が進んでいれば始めない (ボタンは無効で、理由が横に出ている)。
        if (_disposed || _isRunning || _isCleanupBusy || !_settings.CanRun || !_gate.TryEnter(OperationKind.Run))
        {
            return;
        }

        Message.Clear();
        ProgressLines.Clear();
        var cts = new CancellationTokenSource();
        _runCts = cts;
        _isRunning = true;
        _isDryRunning = dryRun;
        _isCancelling = false;
        _runCommitted = false;
        NotifyRun();

        var progress = new Progress<string>(AppendProgress);
        RunResult result;
        try
        {
            result = await Task.Run(() => ExecuteAsync(dryRun, overrideGuard, progress, cts.Token));
        }
        catch (Exception ex)
        {
            // ExecuteAsync は例外を結果に変える。ここに来るのはそれより外の失敗だけ。
            result = RunResult.Failure(RunEnd.Failed, _services.FileLog.TryError(Module, "処理に失敗しました。", ex));
        }
        finally
        {
            _runCts = null;
            cts.Dispose();
            _isRunning = false;
            _isDryRunning = false;
            _isCancelling = false;
            _runCommitted = false;
            _gate.Exit();
        }

        var after = _afterRun;
        var veto = _afterRunVeto;
        _afterRun = null;
        _afterRunVeto = null;
        if (!_disposed)
        {
            ShowRunResult(result, closeRequested: after is not null);
            NotifyRun();
        }

        if (after is not null && result.End == RunEnd.StopFailed)
        {
            // robocopy が残っているかもしれない。閉じると案内が消えるので、閉じずに残す (もう一度閉じるを押せば閉じる)。
            // ウインドウにも拒否を伝える (復元などほかの待ちが後で終わっても、それを合図に閉じないため)。
            _services.Log.Warn(Module, "robocopy を停止できなかったため、ウインドウを閉じずに残しました。");
            veto?.Invoke();
            return;
        }

        after?.Invoke();
    }

    /// <summary>実行の本体 (バックグラウンド)。例外は外に出さず、結果の種類に変える。</summary>
    private async Task<RunResult> ExecuteAsync(bool dryRun, bool overrideGuard, IProgress<string> progress, CancellationToken ct)
    {
        var log = _services.FileLog;
        var paths = _services.Paths;
        try
        {
            BackupSettings settings;
            try
            {
                settings = SettingsStore.Load(paths.SettingsPath);
            }
            catch (SettingsLoadException e)
            {
                return RunResult.Failure(RunEnd.SettingsUnreadable, log.TryError(Module, "設定ファイルを読めませんでした。", e));
            }

            RunState state;
            try
            {
                state = StateStore.Load(paths.StatePath);
            }
            catch (StateLoadException e)
            {
                // state.json は実行の結果から作り直せる情報なので、空の状態から続ける (画面なしの実行と同じ)。
                log.Warn(Module, $"状態ファイルを読めないため、空の状態から始めます: {e.Message} ({e.InnerException?.Message})");
                state = RunState.Empty;
            }

            Directory.CreateDirectory(paths.RobocopyLogDir);
            var options = new RunOptions(dryRun, Force: true, overrideGuard, Environment.MachineName, HeadlessRun.AppVersion());
            var runner = new BackupRunner(paths, new RealFileSystemProbe(), new ProcessRobocopyRunner(log), log, () => DateTimeOffset.Now);

            RunReport report;
            try
            {
                report = await runner.RunAsync(settings, state, options, progress, ct).ConfigureAwait(false);

                // Core の最後の取り消し確認を通ったあとに押された「中止」も中断として扱い、記録しない (画面なしの実行と同じ)。
                // ここを境に中止を受け付けない (Cancel と同じ錠の中で確かめて印を立てる。以後の記録と表示は止めない)。
                lock (_commitLock)
                {
                    ct.ThrowIfCancellationRequested();
                    _runCommitted = true;
                }

                _queue.TryEnqueue(() =>
                {
                    if (!_disposed)
                    {
                        NotifyRun();
                    }
                });
            }
            catch (OperationCanceledException)
            {
                log.Warn(Module, "取り消されたため中断しました。");
                return RunResult.Failure(RunEnd.Cancelled, null);
            }
            catch (RobocopyStopFailedException e)
            {
                return RunResult.Failure(RunEnd.StopFailed, log.TryError(Module, "取り消しで robocopy を停止できませんでした。", e));
            }

            var failureLog = report.Outcome == RunOutcome.Failed ? log.TryError(Module, HeadlessRun.FailureSummary(report)) : null;

            if (!HeadlessRun.ShouldRecord(report))
            {
                return new RunResult(RunEnd.Completed, report, settings, null, failureLog);
            }

            RunState applied;
            try
            {
                applied = StateStore.Apply(state, report);
                StateStore.Save(paths.StatePath, applied);
            }
            catch (Exception e)
            {
                // 複製は済んでいる (または実行しなかった) が、その記録が無いと次回の間引きと通知が正しく判断できない。
                return new RunResult(RunEnd.SaveFailed, report, settings, null,
                    log.TryError(Module, "実行の結果を状態ファイルに記録できませんでした。", e));
            }

            return new RunResult(RunEnd.Completed, report, settings, applied, failureLog);
        }
        catch (Exception e)
        {
            return RunResult.Failure(RunEnd.Failed, log.TryError(Module, "処理に失敗しました。", e));
        }
    }

    /// <param name="closeRequested">ウインドウを閉じようとして取り消した実行か (止められなかったときに、閉じずに残したと言う)。</param>
    private void ShowRunResult(RunResult result, bool closeRequested)
    {
        switch (result.End)
        {
            case RunEnd.Completed:
                if (result.StateAfter is { } applied)
                {
                    // 実行の前に始まった状態ファイルの読み込みが、記録した状態を後から古い中身で上書きしないように、見張りの世代を進める。
                    _watcher?.Invalidate();
                    ApplyState(applied);
                }

                ShowReport(result.Report, result.Settings, failureNote: SeeLog(result.LogFile));
                break;

            case RunEnd.SaveFailed:
                ShowReport(result.Report, result.Settings, finalOverride: string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_SaveFailed"), SeeLog(result.LogFile)));
                break;

            case RunEnd.Cancelled:
                Message.Show(StatusLevel.Warning, Strings.Get("Status_Run_Cancelled"));
                break;

            case RunEnd.StopFailed:
                var text = string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Run_StopFailed"), SeeLog(result.LogFile));
                if (closeRequested)
                {
                    text += " " + Strings.Get("Status_Run_StopFailedKeptOpen");
                }

                Message.Show(StatusLevel.Error, text);
                break;

            case RunEnd.SettingsUnreadable:
                Message.Show(StatusLevel.Error, string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_SettingsUnreadable"), SeeLog(result.LogFile)));
                break;

            case RunEnd.Failed:
                Message.Show(StatusLevel.Error, string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_Failed"), SeeLog(result.LogFile)));
                break;
        }

        // 実行のあとに一度、状態ファイルを読み直す (見張りの世代を進めたので、ここから読んだものが正)。
        _watcher?.ReloadNow();

        // 複製・退避で保存先の中身が変わったかもしれない (お試しでも保存先の状態は確かめ直してよい)。
        _ = RefreshDestinationAsync();
    }

    private void AppendProgress(string line)
    {
        if (_disposed)
        {
            return;
        }

        while (ProgressLines.Count >= MaxProgressLines)
        {
            ProgressLines.RemoveAt(0);
        }

        ProgressLines.Add(line);
        if (ProgressLines.Count == 1)
        {
            OnPropertyChanged(nameof(HasProgress));
        }
    }

    // ---- 状態と結果の表示 ----

    private void OnStateLoaded(RunState state)
    {
        if (!_disposed)
        {
            ApplyState(state);
        }
    }

    /// <summary>読み直した (または画面の実行で記録した) 状態を表示に写す。中身が変わっていなければ何もしない。</summary>
    private void ApplyState(RunState state)
    {
        if (state.Equals(_state))
        {
            return;
        }

        var reportChanged = !Equals(state.LastReport, _state.LastReport);
        _state = state;
        if (reportChanged)
        {
            // 予約の実行など、別の実行の結果が記録された。お試しの結果を出していても、新しい記録に替える。
            ShowReport(state.LastReport, null);

            // 予約の実行が終わると次回の予定も変わる (画面に入ったときだけでなく、ここでも読み直す)。
            _ = RefreshScheduleAsync();
        }

        RebuildSourceRows();
        Notify();

        // 保存先の確認は対象から外れた複製も調べ直す (今の設定の世代で)。除外の残りは世代が変わっていれば捨てる。
        _ = RefreshDestinationAsync();
        _ = DiscardStaleRemnantsAsync();
    }

    /// <summary>
    /// 結果の欄を report で書き直す。settings は文言の言い分け (保存先が無いのか正しくないのか) に使う (null なら今の設定)。
    /// failureNote は失敗ありのときのログの案内 (null なら記録された結果用にログの置き場を示す)。
    /// finalOverride があれば締めの 1 行をそれに替える (記録できなかったとき)。
    /// </summary>
    private void ShowReport(RunReport? report, BackupSettings? settings, string? failureNote = null, string? finalOverride = null)
    {
        _shownReport = report;
        ResultLines.Clear();
        if (report is null)
        {
            _resultTitle = string.Empty;
            _resultTimeText = string.Empty;
            _resultFinalLine = string.Empty;
            _resultLevel = StatusLevel.Normal;
            NotifyResult();
            return;
        }

        // 歯止めの行の案内: 本番の報告は「このまま実行」、お試しの報告は「今すぐバックアップ」(お試しでは「このまま実行」を出さない)。
        var guardHint = StatusPageRules.GuardHintKey(report) switch
        {
            "Status_GuardHint_DryRun" => Strings.Get("Status_GuardHint_DryRun"),
            _ => Strings.Get("Status_GuardHint"),
        };
        foreach (var line in ReportText.SourceLines(report, guardHint))
        {
            ResultLines.Add(line);
        }

        _resultTitle = report.DryRun ? Strings.Get("Status_ResultTitle_DryRun") : Strings.Get("Status_ResultTitle");
        _resultTimeText = Formatters.DateTime(report.EndedAt);
        if (finalOverride is not null)
        {
            _resultFinalLine = finalOverride;
            _resultLevel = StatusLevel.Error;
        }
        else
        {
            var note = failureNote ?? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SeeLog"), _services.Paths.LogDir);
            _resultFinalLine = ReportText.FinalLine(report, settings ?? _settings.Current, note);
            _resultLevel = StatusPageRules.ResultLevel(report);
        }

        NotifyResult();
    }

    private void RebuildSourceRows()
    {
        var now = DateTimeOffset.Now;
        SourceRows.Clear();
        foreach (var summary in StatusPageRules.SourceSummaries(_state.LastReport, _state.Sources, _settings.Current.Sources))
        {
            var last = StatusPageRules.DescribeSourceLastSuccess(summary.LastSuccess, now);
            SourceRows.Add(new SourceRowItem(
                summary.DisplayName,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SourceLastSuccess"), FormatRelative(last)),
                last.IsStale,
                summary.ShowStreak
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SourceStreak"), summary.DisplayName, summary.ConsecutiveSkips)
                    : string.Empty,
                summary.ShowStreak));
        }

        OnPropertyChanged(nameof(HasSourceRows));
        OnPropertyChanged(nameof(HasNoSourceRows));
    }

    private void OnClockTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        OnPropertyChanged(nameof(LastSuccessText));
        OnPropertyChanged(nameof(IsLastSuccessStale));
        OnPropertyChanged(nameof(IsLastSuccessNotStale));
        RebuildSourceRows();
    }

    /// <summary>画面の中の排他が変わった (復元が始まった・終わった): ボタンの押せる・押せないと理由を合わせ直す。</summary>
    private void OnGateChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            NotifyRun();
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        NotifyRun();
        OnPropertyChanged(nameof(ShowDestinationNotice));
        OnPropertyChanged(nameof(DestinationNoticeText));
        OnPropertyChanged(nameof(ShowDestinationDetails));
        OnPropertyChanged(nameof(DestinationPathText));

        // 設定が保存し直された (SettingsViewModel は保存のたびに全項目を知らせ直す)。前回の報告に対象の行が無いときは
        // 設定の対象を出しているので、作り直す。
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            RebuildSourceRows();
        }

        // 設定が保存し直された回数を数える。保存されなかった操作 (同じ値の書き戻しや失敗) でも知らせは来るので、
        // Current が替わったときだけ数える (削除の直前の照合と、候補の入れ替えに使う)。
        var saved = string.IsNullOrEmpty(e.PropertyName) && !ReferenceEquals(_lastSettings, _settings.Current);
        if (saved)
        {
            _lastSettings = _settings.Current;
            _settingsVersion++;
        }

        // 保存先が変わったら確かめ直す (初回の案内で保存先を選んだときなど)。
        if (!string.Equals(_settings.Current.Destination?.Path, _checkedDestinationPath, StringComparison.OrdinalIgnoreCase))
        {
            ClearRemnants();
            _ = RefreshDestinationAsync();
            return;
        }

        // 対象・除外などが保存し直された: 整理の候補はもう今の設定のものではない (対象から外れた複製は調べ直し、
        // 除外の残りは捨てて「もう一度調べてください」)。削除の確認中・削除中は触らない (削除の直前に世代を照合し、
        // 終わったあとで RecheckCandidatesAfterBusy が合わせる)。
        if (saved)
        {
            RecheckCandidatesAfterBusy();
        }
    }

    // ---- 整理の候補の世代 ----

    /// <summary>settings の世代 (設定ファイルの最終更新時刻を読むので、バックグラウンドで呼ぶ)。</summary>
    private string GenerationOf(BackupSettings settings)
        => StatusPageRules.CleanupGeneration(settings, SettingsWriteTime(_services.Paths.SettingsPath));

    /// <summary>設定ファイルの最終更新時刻 (UTC)。見に行けなければ null (世代には「分からない」として入る)。</summary>
    private static DateTime? SettingsWriteTime(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>状態が変わったあと (ApplyState): 今の設定の世代と、除外の残りを調べた世代が違えば捨てる。</summary>
    private async Task DiscardStaleRemnantsAsync()
    {
        if (_remnantGeneration is null)
        {
            return;
        }

        string current;
        try
        {
            var settings = _settings.Current;
            current = await Task.Run(() => GenerationOf(settings));
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"設定の世代を確かめられませんでした: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (!_disposed && !_isCleanupBusy)
        {
            DiscardRemnantsIfStale(byVersion: false, current);
        }
    }

    /// <summary>
    /// 除外の残りの候補 (調べた結果と、調べている途中のもの) が古ければ捨てて「もう一度調べてください」にする。
    /// byVersion: 画面の設定の版で比べる (設定の保存の直後)。そうでなければ current (今の世代) と調べた世代を比べる。
    /// </summary>
    private void DiscardRemnantsIfStale(bool byVersion, string? current)
    {
        var hasCandidates = _isScanningRemnants || _remnantState is RemnantScanState.Done or RemnantScanState.Failed;
        if (!hasCandidates)
        {
            return;
        }

        var stale = byVersion
            ? _remnantVersion != _settingsVersion
            : _remnantGeneration is not null && current is not null && _remnantGeneration != current;
        if (!stale)
        {
            return;
        }

        _services.Log.Info(Module, "設定が変わったため、除外の残りの一覧を捨てました (調べ直しを案内します)。");
        ClearRemnants();
        _remnantState = RemnantScanState.Stale;
        NotifyCleanup();
    }

    // ---- 予約 ----

    private async Task RefreshScheduleAsync()
    {
        _nextRunText = Strings.Get("Status_Checking");
        OnPropertyChanged(nameof(NextRunText));

        ScheduledTaskStatus status;
        try
        {
            status = await Task.Run(_scheduler.Query);
        }
        catch (Exception ex)
        {
            // Query は例外を投げない約束だが、念のため「確かめられなかった」と同じ扱いにする (この経路だけは Core がログに書かない)。
            _services.Log.Warn(Module, $"予約の状態を確かめられませんでした: {ex.GetType().Name}: {ex.Message}");
            status = new ScheduledTaskStatus(TaskStatusKind.Unavailable, null, null, ex.Message);
        }

        if (_disposed)
        {
            return;
        }

        switch (status.Kind)
        {
            case TaskStatusKind.Registered:
                _nextRunText = status.NextRun is { } next
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_NextRun"), Formatters.DateTime(next))
                    : Strings.Get("Status_NextRun_None");
                break;
            case TaskStatusKind.NotRegistered:
                _nextRunText = Strings.Get("Status_NextRun_NotRegistered");
                break;
            case TaskStatusKind.Unavailable:
                // 生の理由は画面に出さない (ログには Core の Query が書く)。
                _nextRunText = Strings.Get("Status_NextRun_Unavailable");
                break;
        }

        OnPropertyChanged(nameof(NextRunText));
    }

    // ---- 保存先 ----

    /// <summary>
    /// 保存先の到達・目印・空き容量、_deleted の日数と容量、対象から外れた複製を確かめ直す (バックグラウンド)。
    /// 新しい確認が始まったら古い確認の結果は捨て、容量の見積もりは取り消す。
    /// </summary>
    private async Task RefreshDestinationAsync()
    {
        if (_disposed)
        {
            return;
        }

        var generation = ++_infoGeneration;
        _infoCts?.Cancel();
        _infoCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _infoCts = cts;
        var ct = cts.Token;

        var settings = _settings.Current;
        _checkedDestinationPath = settings.Destination?.Path;
        _refreshVersion = _settingsVersion;
        _destinationCheck = null;
        _dayCount = null;
        _deletedSize = null;
        _orphansUnknown = false;
        _orphanGeneration = null;
        SetOrphans([]);
        if (StatusPageRules.ClassifyDestination(settings, Environment.MachineName) != Headless.DestinationConfig.Ok
            || settings.Destination is not { } destination)
        {
            _isCheckingDestination = false;
            _isCountingDays = false;
            _isEstimatingDeleted = false;
            NotifyDestination();
            return;
        }

        var machine = Environment.MachineName;
        var layout = new DestinationLayout(destination.Path, machine);
        var known = (settings.Sources ?? []).Where(s => s is not null).Select(s => s.DisplayName).ToList();

        _isCheckingDestination = true;
        _isCountingDays = true;
        _isEstimatingDeleted = true;
        NotifyDestination();

        DestinationCheck check;
        try
        {
            check = await Task.Run(() => new DestinationProbe(new RealFileSystemProbe()).Check(destination), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"保存先を確かめられませんでした: {destination.Path}: {ex.GetType().Name}: {ex.Message}");
            check = new DestinationCheck(DestinationStatus.Unreachable, null, DestinationCheck.UnknownFreeBytes);
        }

        if (generation != _infoGeneration || _disposed)
        {
            return;
        }

        _destinationCheck = check;
        _isCheckingDestination = false;
        if (check.Status != DestinationStatus.Ok)
        {
            // 届かない・目印が違う保存先の中は数えない (別の保存先の中身を、この保存先のものとして出さない)。
            _isCountingDays = false;
            _isEstimatingDeleted = false;
            NotifyDestination();
            return;
        }

        NotifyDestination();

        // 日数と対象から外れた複製 (軽い)。候補には、調べたときの設定の世代を結び付ける (削除の直前に照合する)。
        int? days;
        IReadOnlyList<string>? orphans;
        string? orphanGeneration;
        try
        {
            (days, orphans, orphanGeneration) = await Task.Run(() =>
            {
                var count = StatusPageRules.CountDayFolders(layout.DeletedRoot);
                var gen = GenerationOf(settings);
                IReadOnlyList<string>? found;
                try
                {
                    found = _cleanup.FindOrphans(layout, known);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _services.Log.Warn(Module, $"対象から外れた複製を確かめられませんでした: {layout.MachineRoot}: {e.GetType().Name}: {e.Message}");
                    found = null;
                }

                return (count, found, (string?)gen);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 想定外の失敗でも「確かめています…」のまま止めない (不明にする)。
            _services.Log.Warn(Module, $"退避の日数と対象から外れた複製を確かめられませんでした: {layout.MachineRoot}: {ex.GetType().Name}: {ex.Message}");
            (days, orphans, orphanGeneration) = (null, null, null);
        }

        if (generation != _infoGeneration || _disposed)
        {
            return;
        }

        _dayCount = days;
        _isCountingDays = false;
        _orphansUnknown = orphans is null;
        _orphanGeneration = orphans is null ? null : orphanGeneration;
        SetOrphans(orphans ?? []);
        NotifyDestination();

        // 退避の容量 (重い。時間の上限つき)。
        FolderSizeEstimate? size;
        try
        {
            size = await Task.Run(() =>
            {
                try
                {
                    return FolderSizeEstimator.Estimate(layout.DeletedRoot, [], DeletedSizeBudget, ct);
                }
                catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
                {
                    return new FolderSizeEstimate(0, 0, false); // まだ退避が無い
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _services.Log.Warn(Module, $"退避の容量を数えられませんでした: {layout.DeletedRoot}: {e.GetType().Name}: {e.Message}");
                    return null;
                }
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 想定外の失敗でも「計算中」のまま止めない (不明にする)。
            _services.Log.Warn(Module, $"退避の容量を数えられませんでした: {layout.DeletedRoot}: {ex.GetType().Name}: {ex.Message}");
            size = null;
        }

        if (generation != _infoGeneration || _disposed)
        {
            return;
        }

        _deletedSize = size;
        _isEstimatingDeleted = false;
        NotifyDestination();
    }

    /// <summary>「保存先を開く」: PC 名フォルダーがあればそこを、無ければ保存先を開く。</summary>
    public async Task OpenDestinationAsync()
    {
        DestinationMessage.Clear();
        var settings = _settings.Current;
        if (StatusPageRules.ClassifyDestination(settings, Environment.MachineName) != Headless.DestinationConfig.Ok
            || settings.Destination is not { } destination)
        {
            return;
        }

        var machineRoot = new DestinationLayout(destination.Path, Environment.MachineName).MachineRoot;
        string target;
        try
        {
            target = await Task.Run(() =>
            {
                try
                {
                    File.GetAttributes(machineRoot);
                    return machineRoot;
                }
                catch (Exception)
                {
                    // 無い・見に行けない。保存先そのものを開く (エクスプローラーが届かない旨を出す)。
                    return destination.Path;
                }
            });
        }
        catch (Exception)
        {
            target = destination.Path;
        }

        if (!OpenInExplorer(target))
        {
            DestinationMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_OpenFailed"), _services.Paths.LogDir));
        }
    }

    /// <summary>「ログを開く」。</summary>
    public void OpenLogs()
    {
        DestinationMessage.Clear();
        if (!OpenInExplorer(_services.Paths.LogDir))
        {
            DestinationMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_OpenFailed"), _services.Paths.LogDir));
        }
    }

    private bool OpenInExplorer(string path)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe")
            {
                ArgumentList = { path },
                UseShellExecute = false,
            });
            return true;
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, $"エクスプローラーで開けませんでした: {path}", ex);
            return false;
        }
    }

    // ---- 対象から外れた複製・除外の残りの整理 ----

    /// <summary>「対象から外れた複製を削除」。名前を並べたダイアログで確かめてから消す。</summary>
    public Task DeleteOrphansAsync() => DeleteAsync(_orphanPaths, remnants: false);

    /// <summary>「除外の残りを削除」。</summary>
    public Task DeleteRemnantsAsync() => DeleteAsync(_remnantPaths, remnants: true);

    /// <summary>「除外の残りを調べる」: すべての対象について、除外の設定に当たるのに複製側に残っているフォルダーを探す。</summary>
    public Task ScanRemnantsAsync() => ScanRemnantsCoreAsync(clearMessage: true);

    /// <param name="clearMessage">
    /// 前の案内を消すか。削除の後の見直しでは消さない (「N 個を削除しました」を見直しで消さないため)。
    /// </param>
    private async Task ScanRemnantsCoreAsync(bool clearMessage)
    {
        if (!CanScanRemnants || _settings.Current.Destination is not { } destination)
        {
            return;
        }

        if (clearMessage)
        {
            CleanupMessage.Clear();
        }

        _remnantCts?.Cancel();
        _remnantCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _remnantCts = cts;
        var ct = cts.Token;

        var layout = new DestinationLayout(destination.Path, Environment.MachineName);
        var settings = _settings.Current;
        var sources = (settings.Sources ?? [])
            .Where(s => s is not null && ((s.ExcludeDirNames?.Count ?? 0) > 0 || (s.ExcludePaths?.Count ?? 0) > 0))
            .ToList();

        _remnantVersion = _settingsVersion;
        _isScanningRemnants = true;
        NotifyCleanup();
        IReadOnlyList<string> found;
        int uncheckedSources;
        string scanGeneration;
        var failed = false;
        try
        {
            (found, uncheckedSources, scanGeneration) = await Task.Run(() =>
            {
                // 候補には、調べ始めたときの設定の世代を結び付ける (削除の直前に照合する)。
                var gen = GenerationOf(settings);
                var all = new List<string>();
                var skippedSources = 0;
                foreach (var source in sources)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var mirror = layout.MirrorPath(source.DisplayName);
                        // 修正波 C5 の最小の追従: 確かめられなかったフォルダーの数は一旦「確かめていない対象」に足す (受け方は A12 で直す)。
                        var scan = _cleanup.FindExcludedRemnants(
                            source.Path, mirror, source.ExcludeDirNames ?? [], source.ExcludePaths ?? [], ct);
                        all.AddRange(scan.Paths);
                        skippedSources += scan.Unverified;
                    }
                    catch (ArgumentException e)
                    {
                        // 表示名をフォルダー名に使えない・元のパスが完全でない対象 (実行でも飛ばされる)。この対象は確かめていない。
                        _services.Log.Warn(Module, $"除外の残りを確かめられない対象を飛ばしました: {source.DisplayName}: {e.Message}");
                        skippedSources++;
                    }
                }

                return ((IReadOnlyList<string>)all, skippedSources, gen);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 確かめられなかった。「見つかりませんでした」とは言わない (件数も記録しない)。
            _services.Log.Error(Module, "除外の残りを確かめられませんでした。", ex);
            (found, uncheckedSources, scanGeneration) = ([], 0, string.Empty);
            failed = true;
        }
        finally
        {
            if (ReferenceEquals(_remnantCts, cts))
            {
                _isScanningRemnants = false;
            }
        }

        if (_disposed || !ReferenceEquals(_remnantCts, cts))
        {
            return;
        }

        if (failed)
        {
            _remnantState = RemnantScanState.Failed;
            _remnantUnchecked = 0;
            _remnantGeneration = null;
            SetRemnants([], layout.MachineRoot);
            NotifyCleanup();
            return;
        }

        _remnantState = RemnantScanState.Done;
        _remnantUnchecked = uncheckedSources;
        _remnantGeneration = scanGeneration;
        SetRemnants(found, layout.MachineRoot);
        _services.Log.Info(Module, uncheckedSources == 0
            ? $"除外の残りを調べました: {found.Count} 個"
            : $"除外の残りを調べました: {found.Count} 個 (確かめられなかった対象 {uncheckedSources} 件)");
        NotifyCleanup();

        // 走査の間に設定が保存し直されていれば、この結果はもう古い。
        if (!_isCleanupBusy)
        {
            DiscardRemnantsIfStale(byVersion: true, current: null);
        }
    }

    private async Task DeleteAsync(IReadOnlyList<string> paths, bool remnants)
    {
        if (_isCleanupBusy || _isRunning || !IsDestinationVerified || paths.Count == 0
            || _settings.Current.Destination is not { } destination)
        {
            return;
        }

        CleanupMessage.Clear();
        var machine = Environment.MachineName;
        var layout = new DestinationLayout(destination.Path, machine);

        // Delete が断るパス (除外名に _deleted を書いたときの複製の中の _deleted など) は先に外して知らせる。
        var (deletable, skipped) = StatusPageRules.PartitionForDelete(layout.MachineRoot, paths);
        foreach (var path in skipped)
        {
            _services.Log.Warn(Module, $"削除できない場所のため削除の対象から外しました: {path}");
        }

        if (deletable.Count == 0)
        {
            CleanupMessage.Show(StatusLevel.Warning, FormatCleanup(0, 0, skipped.Count, onlySkipped: true));
            return;
        }

        var names = deletable.Select(p => Path.GetRelativePath(layout.MachineRoot, p)).ToList();
        var message = string.Format(CultureInfo.CurrentCulture,
            Strings.Get(remnants ? "Status_DeleteRemnants_Message" : "Status_DeleteOrphans_Message"),
            deletable.Count, layout.MachineRoot, string.Join(Environment.NewLine, names.Select(n => "・" + n)));
        if (skipped.Count > 0)
        {
            message += Environment.NewLine + Environment.NewLine
                       + string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Skipped"), skipped.Count);
        }

        // 候補を調べたときの設定の世代と版。ダイアログのあいだに設定が変われば、削除の直前の照合で断る。
        var candidateGeneration = remnants ? _remnantGeneration : _orphanGeneration;
        var candidateVersion = remnants ? _remnantVersion : _refreshVersion;
        var settingsAtStart = _settings.Current;

        // 画面の中の排他 (復元が進んでいれば始めない。ボタンは無効で、理由が出ている)。放すのは下の finally。
        if (!_gate.TryEnter(OperationKind.Cleanup))
        {
            return;
        }

        _isCleanupBusy = true;
        NotifyRun();
        var stopped = false;
        try
        {
            if (!await _ui.ConfirmAsync(
                    Strings.Get(remnants ? "Status_DeleteRemnants_Title" : "Status_DeleteOrphans_Title"),
                    message, Strings.Get("Status_Delete_Primary"), Strings.Get("Dialog_Cancel"), destructive: true))
            {
                return;
            }

            if (_disposed)
            {
                return;
            }

            // 削除の直前に、候補が今の設定のものかを照合する (対象・除外・保存先・設定ファイルの更新時刻)。
            string? currentGeneration;
            try
            {
                var settingsNow = _settings.Current;
                currentGeneration = await Task.Run(() => GenerationOf(settingsNow));
            }
            catch (Exception ex)
            {
                _services.Log.Warn(Module, $"設定の世代を確かめられませんでした: {ex.GetType().Name}: {ex.Message}");
                currentGeneration = null;
            }

            if (candidateGeneration is null || currentGeneration != candidateGeneration
                || candidateVersion != _settingsVersion || !ReferenceEquals(settingsAtStart, _settings.Current))
            {
                _services.Log.Warn(Module, "候補を調べたあとで設定が変わったため、何も削除しませんでした。");
                CleanupMessage.Show(StatusLevel.Warning, Strings.Get("Status_Cleanup_SettingsChanged"));
                return;
            }

            CleanupResult result;
            var deleteCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _deleteCts = deleteCts;
            _isDeleting = true;
            try
            {
                var ct = deleteCts.Token;
                result = await Task.Run(() => _cleanup.Delete(destination, machine, deletable, ct));
            }
            catch (OperationCanceledException)
            {
                // ウインドウを閉じようとして止めた (項目の境目。それまでに消したものの数は Core がログに書く)。
                stopped = true;
                return;
            }
            catch (MarkerVerificationException ex)
            {
                // 何も消していない。保存先が差し替わった・目印が変わった (途中の項目で変わったときは Core が Failures に入れて返す)。
                _services.Log.Warn(Module, ex.Message);
                CleanupMessage.Show(StatusLevel.Error, Strings.Get("Status_Cleanup_MarkerMismatch"));
                return;
            }
            catch (ArgumentException ex)
            {
                // 何も消していない (検証に通らないパス。先に外しているので通常は来ない)。
                _services.Log.Error(Module, "削除の対象の検証に通らないパスがあったため、何も削除しませんでした。", ex);
                CleanupMessage.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Refused"), _services.Paths.LogDir));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 目印を読めなかった (切断など)。何も消していない。
                _services.Log.Error(Module, "保存先の目印を確かめられなかったため、何も削除しませんでした。", ex);
                CleanupMessage.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Unreachable"), _services.Paths.LogDir));
                return;
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, "対象から外れた複製を整理できませんでした。", ex);
                CleanupMessage.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Failed"), _services.Paths.LogDir));
                return;
            }
            finally
            {
                _isDeleting = false;
                _deleteCts = null;
                deleteCts.Dispose();
            }

            var level = StatusPageRules.CleanupLevel(result.Failures.Count, skipped.Count);
            CleanupMessage.Show(level, FormatCleanup(result.Deleted, result.Failures.Count, skipped.Count, onlySkipped: false));
        }
        finally
        {
            _isCleanupBusy = false;
            _gate.Exit();
            if (!_disposed)
            {
                NotifyRun();

                // ダイアログ・削除の間に設定が変わっていれば、候補を今の設定に合わせる。
                RecheckCandidatesAfterBusy();
            }

            // 閉じるのを待っていたら閉じる (MainWindow がほかに待つものが無いかを確かめ直す)。
            var after = _afterDelete;
            _afterDelete = null;
            after?.Invoke();
        }

        if (stopped || _disposed)
        {
            return;
        }

        // 消えたものを一覧から外す (実際に残っているかを見直す)。
        if (remnants)
        {
            _ = ScanRemnantsCoreAsync(clearMessage: false);
        }
        else
        {
            _ = RefreshDestinationAsync();
        }
    }

    /// <summary>
    /// 確認のダイアログ・削除の間は候補を入れ替えないので、終わったあとに、その間の設定の変更を反映する。
    /// </summary>
    private void RecheckCandidatesAfterBusy()
    {
        if (_disposed || _isCleanupBusy)
        {
            return;
        }

        if (_refreshVersion != _settingsVersion && DestinationConfig == Headless.DestinationConfig.Ok)
        {
            _ = RefreshDestinationAsync();
        }

        DiscardRemnantsIfStale(byVersion: true, current: null);
    }

    private string FormatCleanup(int deleted, int failures, int skipped, bool onlySkipped)
    {
        var lines = StatusPageRules.DescribeCleanup(deleted, failures, skipped)
            .Where(l => !onlySkipped || l.Key != "Status_Cleanup_Deleted")
            .Select(l => l.Key switch
            {
                "Status_Cleanup_Deleted" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Deleted"), l.Count),
                "Status_Cleanup_Failures" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Failures"), l.Count, _services.Paths.LogDir),
                "Status_Cleanup_Skipped" => string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Skipped"), l.Count),
                _ => string.Empty,
            });
        return string.Join(" ", lines);
    }

    private void SetOrphans(IReadOnlyList<string> paths)
    {
        _orphanPaths = paths;
        OrphanNames.Clear();
        foreach (var path in paths)
        {
            OrphanNames.Add(Path.GetFileName(path));
        }
    }

    private void SetRemnants(IReadOnlyList<string> paths, string machineRoot)
    {
        _remnantPaths = paths;
        RemnantNames.Clear();
        foreach (var path in paths)
        {
            RemnantNames.Add(Path.GetRelativePath(machineRoot, path));
        }
    }

    private void ClearRemnants()
    {
        _remnantCts?.Cancel();
        _remnantCts?.Dispose();
        _remnantCts = null;
        _isScanningRemnants = false;
        _remnantState = RemnantScanState.NotScanned;
        _remnantUnchecked = 0;
        _remnantGeneration = null;
        _remnantPaths = [];
        RemnantNames.Clear();
        NotifyCleanup();
    }

    // ---- 共通 ----

    private static string FormatRelative(RelativeTime t)
        => string.Format(CultureInfo.CurrentCulture, Strings.Get(t.Key), t.Value);

    /// <summary>ログの案内。書けたファイルがあればそれを、書けなかったときは「ログにも記録できませんでした」。</summary>
    private string SeeLog(string? logFile) => logFile is not null
        ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SeeLog"), logFile)
        : string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_LogNotWritten"), _services.Paths.LogDir);

    private void Notify()
    {
        OnPropertyChanged(nameof(LastSuccessText));
        OnPropertyChanged(nameof(IsLastSuccessStale));
        OnPropertyChanged(nameof(IsLastSuccessNotStale));
        NotifyRun();
        NotifyDestination();
    }

    private void NotifyRun()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(RunningText));
        OnPropertyChanged(nameof(ShowRunBlockedReason));
        OnPropertyChanged(nameof(RunBlockedText));
        OnPropertyChanged(nameof(ShowGuardOverride));
        NotifyCleanup();
    }

    private void NotifyResult()
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(HasNoResult));
        OnPropertyChanged(nameof(ResultTitle));
        OnPropertyChanged(nameof(ResultTimeText));
        OnPropertyChanged(nameof(ResultFinalLine));
        OnPropertyChanged(nameof(ResultLevel));
        OnPropertyChanged(nameof(ShowGuardOverride));
    }

    private void NotifyDestination()
    {
        OnPropertyChanged(nameof(ShowDestinationNotice));
        OnPropertyChanged(nameof(DestinationNoticeText));
        OnPropertyChanged(nameof(ShowDestinationDetails));
        OnPropertyChanged(nameof(DestinationPathText));
        OnPropertyChanged(nameof(DestinationStateText));
        OnPropertyChanged(nameof(IsDestinationStateNormal));
        OnPropertyChanged(nameof(IsDestinationStateWarning));
        OnPropertyChanged(nameof(IsDestinationStateError));
        OnPropertyChanged(nameof(FreeSpaceText));
        OnPropertyChanged(nameof(DeletedText));
        OnPropertyChanged(nameof(ShowRunBlockedReason));
        NotifyCleanup();
    }

    private void NotifyCleanup()
    {
        OnPropertyChanged(nameof(OrphanSummaryText));
        OnPropertyChanged(nameof(CanDeleteOrphans));
        OnPropertyChanged(nameof(RemnantSummaryText));
        OnPropertyChanged(nameof(IsScanningRemnants));
        OnPropertyChanged(nameof(CanScanRemnants));
        OnPropertyChanged(nameof(CanDeleteRemnants));
        OnPropertyChanged(nameof(IsCleanupBusy));
        OnPropertyChanged(nameof(ShowCleanupBlockedReason));
    }

    /// <summary>ウインドウを閉じたとき (UI スレッド)。見張り・時計・バックグラウンドの確認を止める。実行中なら取り消す。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.PropertyChanged -= OnSettingsChanged;
        _gate.Changed -= OnGateChanged;
        _watcher?.Dispose();
        _clock.Stop();
        _clock.Tick -= OnClockTick;
        try
        {
            _runCts?.Cancel(); // 後始末 (Dispose) は RunAsync の finally が行う
            _deleteCts?.Cancel(); // 同じく DeleteAsync の finally
        }
        catch (ObjectDisposedException)
        {
        }

        _infoCts?.Cancel();
        _infoCts?.Dispose();
        _infoCts = null;
        _remnantCts?.Cancel();
        _remnantCts?.Dispose();
        _remnantCts = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private enum RunEnd
    {
        Completed,
        SaveFailed,
        Cancelled,
        StopFailed,
        SettingsUnreadable,
        Failed,
    }

    /// <param name="StateAfter">記録できた状態 (記録しなかったときは null)。</param>
    /// <param name="LogFile">ログに書けたファイル (失敗の案内用)。書けなかった・書いていないときは null。</param>
    private sealed record RunResult(RunEnd End, RunReport? Report, BackupSettings? Settings, RunState? StateAfter, string? LogFile)
    {
        public static RunResult Failure(RunEnd end, string? logFile) => new(end, null, null, null, logFile);
    }
}
