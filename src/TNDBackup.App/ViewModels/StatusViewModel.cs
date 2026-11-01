using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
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
    private readonly DispatcherQueueTimer _clock;
    private readonly CancellationTokenSource _lifetime = new();

    private RunState _state;
    private RunReport? _shownReport;
    private bool _disposed;

    // 実行
    private CancellationTokenSource? _runCts;
    private bool _isRunning;
    private bool _isDryRunning;
    private bool _isCancelling;
    private Action? _afterRun;

    // 結果
    private string _resultTitle = string.Empty;
    private string _resultTimeText = string.Empty;
    private string _resultFinalLine = string.Empty;
    private InfoBarSeverity _resultSeverity = InfoBarSeverity.Informational;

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
    private bool _remnantsScanned;
    private bool _isScanningRemnants;
    private CancellationTokenSource? _remnantCts;
    private bool _isCleanupBusy;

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
        _watcher = new StateWatcher(services.Paths.DataRoot, services.Paths.StatePath, services.Log, queue, OnStateLoaded);

        // 「N 分前」を時間の経過に合わせて書き直す (表示だけ。ファイルは読まない)。
        _clock = queue.CreateTimer();
        _clock.Interval = TimeSpan.FromMinutes(1);
        _clock.IsRepeating = true;
        _clock.Tick += OnClockTick;
        _clock.Start();

        _settings.PropertyChanged += OnSettingsChanged;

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

    /// <summary>「今すぐバックアップ」「お試し実行」を押せる (実行中でなく、設定に実行を止める問題が無い)。</summary>
    public bool CanStart => !_isRunning && _settings.CanRun;

    public bool CanCancel => _isRunning && !_isCancelling;

    public string RunningText => _isCancelling
        ? Strings.Get("Status_Cancelling")
        : _isDryRunning ? Strings.Get("Status_DryRunning") : Strings.Get("Status_Running");

    /// <summary>実行できない理由をボタンの横に出すか (保存先が未設定のときは上の案内が言うので出さない)。</summary>
    public bool ShowRunBlockedReason => !_settings.CanRun && DestinationConfig == Headless.DestinationConfig.Ok;

    public string RunBlockedText => _settings.CanRun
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

    public InfoBarSeverity ResultSeverity => _resultSeverity;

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

    public bool CanDeleteOrphans => _orphanPaths.Count > 0 && !_isCleanupBusy && !_isRunning && IsDestinationVerified;

    /// <summary>除外の残り (保存先の PC 名フォルダーからの相対パス)。</summary>
    public ObservableCollection<string> RemnantNames { get; } = [];

    public string RemnantSummaryText => !_remnantsScanned
        ? string.Empty
        : _remnantPaths.Count == 0
            ? Strings.Get("Status_Remnants_None")
            : string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_Count"), _remnantPaths.Count);

    public bool IsScanningRemnants => _isScanningRemnants;

    public bool CanScanRemnants => !_isScanningRemnants && !_isCleanupBusy && !_isRunning && IsDestinationVerified;

    public bool CanDeleteRemnants => _remnantPaths.Count > 0 && !_isScanningRemnants && !_isCleanupBusy && !_isRunning && IsDestinationVerified;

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
    /// 閉じるのを待たせたら true。
    /// </summary>
    public bool DeferCloseWhileRunning(Action close)
    {
        if (!_isRunning)
        {
            return false;
        }

        _services.Log.Info(Module, "実行中にウインドウを閉じようとしたため、取り消してから閉じます。");
        _afterRun = close;
        Cancel();
        return true;
    }

    // ---- 実行 ----

    /// <summary>「今すぐバックアップ」(間引きを無視する)。</summary>
    public Task RunNowAsync() => RunAsync(dryRun: false, overrideGuard: false);

    /// <summary>「このまま実行」(歯止めを外す)。前回の結果に歯止めで止めた対象があるときだけ出す。</summary>
    public Task ContinueDespiteGuardAsync() => RunAsync(dryRun: false, overrideGuard: true);

    /// <summary>「お試し実行」(保存先に何も書かず、state.json も変えない)。</summary>
    public Task DryRunAsync() => RunAsync(dryRun: true, overrideGuard: false);

    /// <summary>「中止」。robocopy を止めて、記録はしない。</summary>
    public void Cancel()
    {
        if (_runCts is not { } cts || _isCancelling)
        {
            return;
        }

        _isCancelling = true;
        NotifyRun();
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 終わった直後。
        }
    }

    private async Task RunAsync(bool dryRun, bool overrideGuard)
    {
        if (_disposed || _isRunning || !_settings.CanRun)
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
        }

        if (!_disposed)
        {
            ShowRunResult(result);
            NotifyRun();
        }

        var after = _afterRun;
        _afterRun = null;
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
                ct.ThrowIfCancellationRequested();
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

    private void ShowRunResult(RunResult result)
    {
        switch (result.End)
        {
            case RunEnd.Completed:
                if (result.StateAfter is { } applied)
                {
                    ApplyState(applied);
                }

                ShowReport(result.Report, result.Settings, failureNote: SeeLog(result.LogFile));
                break;

            case RunEnd.SaveFailed:
                ShowReport(result.Report, result.Settings, finalOverride: string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_SaveFailed"), SeeLog(result.LogFile)));
                break;

            case RunEnd.Cancelled:
                Message.Show(InfoBarSeverity.Warning, Strings.Get("Status_Run_Cancelled"));
                break;

            case RunEnd.StopFailed:
                Message.Show(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_StopFailed"), SeeLog(result.LogFile)));
                break;

            case RunEnd.SettingsUnreadable:
                Message.Show(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_SettingsUnreadable"), SeeLog(result.LogFile)));
                break;

            case RunEnd.Failed:
                Message.Show(InfoBarSeverity.Error, string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Status_Run_Failed"), SeeLog(result.LogFile)));
                break;
        }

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
        }

        RebuildSourceRows();
        Notify();
        _ = RefreshDestinationAsync();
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
            _resultSeverity = InfoBarSeverity.Informational;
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
            _resultSeverity = InfoBarSeverity.Error;
        }
        else
        {
            var note = failureNote ?? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SeeLog"), _services.Paths.LogDir);
            _resultFinalLine = ReportText.FinalLine(report, settings ?? _settings.Current, note);
            _resultSeverity = Severity(StatusPageRules.ResultLevel(report));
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

        // 保存先が変わったら確かめ直す (初回の案内で保存先を選んだときなど)。
        if (!string.Equals(_settings.Current.Destination?.Path, _checkedDestinationPath, StringComparison.OrdinalIgnoreCase))
        {
            ClearRemnants();
            _ = RefreshDestinationAsync();
        }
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
            // Query は例外を投げない約束だが、念のため「確かめられなかった」と同じ扱いにする。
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
                // 生の理由は画面に出さず、ログにだけ書く。
                _services.Log.Warn(Module, "予約の状態を確かめられませんでした: " + status.Error);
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
        _destinationCheck = null;
        _dayCount = null;
        _deletedSize = null;
        _orphansUnknown = false;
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

        // 日数と対象から外れた複製 (軽い)。
        int? days;
        IReadOnlyList<string>? orphans;
        try
        {
            (days, orphans) = await Task.Run(() =>
            {
                var count = StatusPageRules.CountDayFolders(layout.DeletedRoot);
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

                return (count, found);
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (generation != _infoGeneration || _disposed)
        {
            return;
        }

        _dayCount = days;
        _isCountingDays = false;
        _orphansUnknown = orphans is null;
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
            DestinationMessage.Show(InfoBarSeverity.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_OpenFailed"), _services.Paths.LogDir));
        }
    }

    /// <summary>「ログを開く」。</summary>
    public void OpenLogs()
    {
        DestinationMessage.Clear();
        if (!OpenInExplorer(_services.Paths.LogDir))
        {
            DestinationMessage.Show(InfoBarSeverity.Error,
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
        var sources = (_settings.Current.Sources ?? [])
            .Where(s => s is not null && ((s.ExcludeDirNames?.Count ?? 0) > 0 || (s.ExcludePaths?.Count ?? 0) > 0))
            .ToList();

        _isScanningRemnants = true;
        NotifyCleanup();
        IReadOnlyList<string> found;
        try
        {
            found = await Task.Run(() =>
            {
                var all = new List<string>();
                foreach (var source in sources)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var mirror = layout.MirrorPath(source.DisplayName);
                        all.AddRange(_cleanup.FindExcludedRemnants(
                            source.Path, mirror, source.ExcludeDirNames ?? [], source.ExcludePaths ?? [], ct));
                    }
                    catch (ArgumentException e)
                    {
                        // 表示名をフォルダー名に使えない・元のパスが完全でない対象 (実行でも飛ばされる)。
                        _services.Log.Warn(Module, $"除外の残りを調べられない対象を飛ばしました: {source.DisplayName}: {e.Message}");
                    }
                }

                return (IReadOnlyList<string>)all;
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, "除外の残りを調べられませんでした。", ex);
            found = [];
            CleanupMessage.Show(InfoBarSeverity.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Remnants_ScanFailed"), _services.Paths.LogDir));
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

        _remnantsScanned = true;
        SetRemnants(found, layout.MachineRoot);
        _services.Log.Info(Module, $"除外の残りを調べました: {found.Count} 個");
        NotifyCleanup();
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
            _services.Log.Warn(Module, $"保存先の管理用のフォルダーを含むため削除の対象から外しました: {path}");
        }

        if (deletable.Count == 0)
        {
            CleanupMessage.Show(InfoBarSeverity.Warning, FormatCleanup(0, 0, skipped.Count, onlySkipped: true));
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

        _isCleanupBusy = true;
        NotifyCleanup();
        try
        {
            if (!await _ui.ConfirmAsync(
                    Strings.Get(remnants ? "Status_DeleteRemnants_Title" : "Status_DeleteOrphans_Title"),
                    message, Strings.Get("Status_Delete_Primary"), Strings.Get("Dialog_Cancel"), destructive: true))
            {
                return;
            }

            CleanupResult result;
            try
            {
                var ct = _lifetime.Token;
                result = await Task.Run(() => _cleanup.Delete(destination, machine, deletable, ct));
            }
            catch (MarkerVerificationException ex)
            {
                // 何も消していない。保存先が差し替わった・目印が変わった。
                _services.Log.Warn(Module, ex.Message);
                CleanupMessage.Show(InfoBarSeverity.Error, Strings.Get("Status_Cleanup_MarkerMismatch"));
                return;
            }
            catch (ArgumentException ex)
            {
                // 何も消していない (検証に通らないパス。先に外しているので通常は来ない)。
                _services.Log.Error(Module, "削除の対象の検証に通らないパスがあったため、何も削除しませんでした。", ex);
                CleanupMessage.Show(InfoBarSeverity.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Refused"), _services.Paths.LogDir));
                return;
            }
            catch (OperationCanceledException)
            {
                return; // ウインドウを閉じた
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 目印を読めなかった (切断など)。何も消していない。
                _services.Log.Error(Module, "保存先の目印を確かめられなかったため、何も削除しませんでした。", ex);
                CleanupMessage.Show(InfoBarSeverity.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Unreachable"), _services.Paths.LogDir));
                return;
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, "対象から外れた複製を整理できませんでした。", ex);
                CleanupMessage.Show(InfoBarSeverity.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_Cleanup_Failed"), _services.Paths.LogDir));
                return;
            }

            var level = StatusPageRules.CleanupLevel(result.Failures.Count, skipped.Count);
            CleanupMessage.Show(Severity(level), FormatCleanup(result.Deleted, result.Failures.Count, skipped.Count, onlySkipped: false));
        }
        finally
        {
            _isCleanupBusy = false;
            NotifyCleanup();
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
        _remnantsScanned = false;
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

    private static InfoBarSeverity Severity(StatusLevel level) => level switch
    {
        StatusLevel.Normal => InfoBarSeverity.Informational,
        StatusLevel.Success => InfoBarSeverity.Success,
        StatusLevel.Warning => InfoBarSeverity.Warning,
        StatusLevel.Error => InfoBarSeverity.Error,
    };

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
        OnPropertyChanged(nameof(ResultSeverity));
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
        _watcher?.Dispose();
        _clock.Stop();
        _clock.Tick -= OnClockTick;
        try
        {
            _runCts?.Cancel(); // 後始末 (Dispose) は RunAsync の finally が行う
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
