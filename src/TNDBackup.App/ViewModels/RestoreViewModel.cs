using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using TNDBackup.App.Services;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Restore;
using TNDBackup.Core.Run;
using TNDBackup.Core.Sources;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 復元の画面の中身。メインウインドウが 1 つ持ち、ページを行き来しても一覧と実行中の復元を保つ。UI スレッドから使う。
/// <para>
/// 走査元は既定で設定の保存先とこの PC の名前。「別の保存先を開く」で、目印のある保存先と PC 名を選べる (設定なし)。
/// 設定なしのときは元のパスが分からないので「元の場所に戻す」を出さない (取り出すだけ)。
/// </para>
/// <para>
/// 走査の前に必ず保存先に届くこと (設定の保存先は目印の一致、設定なしは目印があること) を確かめる。届かない保存先を走査すると
/// 空の一覧になり、「複製がありません」と誤って言ってしまうため。
/// 一覧は <see cref="IReadOnlyList{T}"/> のまま持ち、絞り込みの結果だけを行の包みにして ListView に差し替える (1 件ずつ足さない)。
/// ファイルの確認・走査・同名の数え上げ・復元はすべてバックグラウンドで行う。
/// </para>
/// </summary>
public sealed class RestoreViewModel : ObservableObject, IDisposable
{
    private const string Module = "restore";
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(300);

    private readonly AppServices _services;
    private readonly SettingsViewModel _settings;
    private readonly IUiHost _ui;
    private readonly RestoreCatalog _catalog;
    private readonly RestoreRunner _runner;
    private readonly DispatcherQueueTimer _searchTimer;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>画面の中の実行・整理の削除・復元の排他 (状態の画面と共有)。</summary>
    private readonly OperationGate _gate;
    private bool _disposed;

    // 走査元
    private RestoreSourceKind _sourceKind = RestoreSourceKind.Settings;
    private string? _otherPath;
    private IReadOnlyList<string> _machineNames = [];
    private int _machineIndex = -1;
    private bool _isOpeningOther;

    // 出している一覧 (どの走査元から作ったか)
    private string? _shownSourceKey;
    private bool _shownFromSettings;
    private bool _hasList;
    private IReadOnlyList<RestoreEntry> _all = [];
    private IReadOnlyList<RestoreEntryViewModel> _items = [];
    private IReadOnlyList<VersionFilter> _versionFilters = [VersionFilter.All, VersionFilter.Current];
    private IReadOnlyList<string> _versionLabels = [];
    private int _versionIndex;
    private IReadOnlyList<string> _displayNames = [];
    private IReadOnlyList<string> _targetLabels = [];
    private int _targetIndex;
    private string _searchText = string.Empty;
    private string? _appliedText;
    private int _selectionCount;

    // 走査
    private int _scanGeneration;
    private CancellationTokenSource? _scanCts;
    private bool _isScanning;
    private int _scanCount;

    // 復元
    private CancellationTokenSource? _restoreCts;
    private bool _isRestoring;
    private bool _isCountingConflicts;
    private bool _isCancellingRestore;
    private int _restoreDone;
    private int _restoreTotal;
    private Action? _afterRestore;

    public RestoreViewModel(AppServices services, SettingsViewModel settings, IUiHost ui)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _catalog = new RestoreCatalog(services.Log);
        _runner = new RestoreRunner(services.Log);
        _gate = services.Operations;
        _gate.Changed += OnGateChanged;

        _searchTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _searchTimer.Interval = SearchDelay;
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += OnSearchTimerTick;

        RebuildFilterChoices();
    }

    /// <summary>走査元・一覧の案内 (届かない、目印が無い、走査の失敗など)。</summary>
    public InfoMessage Message { get; } = new();

    /// <summary>取り出す・元の場所に戻すの結果。操作のボタンのそばに出す。</summary>
    public InfoMessage ResultMessage { get; } = new();

    // ---- 走査元 ----

    public bool IsOtherSource => _sourceKind == RestoreSourceKind.Other;

    public bool IsSettingsSource => _sourceKind == RestoreSourceKind.Settings;

    public string SourceTitleText => IsOtherSource ? Strings.Get("Restore_Source_Other") : Strings.Get("Restore_Source_Settings");

    public string SourcePathText => IsOtherSource
        ? _otherPath ?? string.Empty
        : _settings.Current.Destination is { Path.Length: > 0 } d ? d.Path : Strings.Get("Restore_Source_NotSet");

    public string MachineText => string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_MachineText"), Environment.MachineName);

    public IReadOnlyList<string> MachineNames => _machineNames;

    /// <summary>設定なしのときの PC 名の選択 (ComboBox と TwoWay)。変わったらその PC 名で走査し直す。-1 (選択が外れた) は無視する。</summary>
    public int MachineIndex
    {
        get => _machineIndex;
        set
        {
            if (value < 0 || value == _machineIndex || value >= _machineNames.Count)
            {
                return;
            }

            _machineIndex = value;
            OnPropertyChanged();
            _ = ScanAsync();
        }
    }

    /// <summary>「設定の保存先に戻す」を出すか (設定なしで開いていて、設定に保存先がある)。</summary>
    public bool ShowUseSettings => IsOtherSource
        && StatusPageRules.ClassifyDestination(_settings.Current, Environment.MachineName) == DestinationConfig.Ok;

    public bool CanChangeSource => !_isRestoring && !_isOpeningOther && !_disposed;

    public bool CanRescan => CanChangeSource && !_isScanning;

    // ---- 走査 ----

    public bool IsScanning => _isScanning;

    public string ScanText => string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Scanning"), _scanCount);

    // ---- 絞り込み ----

    /// <summary>検索欄 (TwoWay)。打つたびに 300 ms 待ってから絞り込む。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            value ??= string.Empty;
            if (value == _searchText)
            {
                return;
            }

            _searchText = value;
            OnPropertyChanged();
            _searchTimer.Stop();
            _searchTimer.Start();
        }
    }

    public IReadOnlyList<string> VersionLabels => _versionLabels;

    public int VersionIndex
    {
        get => _versionIndex;
        set
        {
            if (value < 0 || value == _versionIndex || value >= _versionFilters.Count)
            {
                return;
            }

            _versionIndex = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    /// <summary>対象の選択肢 (先頭は「すべての対象」)。</summary>
    public IReadOnlyList<string> TargetLabels => _targetLabels;

    public int TargetIndex
    {
        get => _targetIndex;
        set
        {
            if (value < 0 || value == _targetIndex || value >= _targetLabels.Count)
            {
                return;
            }

            _targetIndex = value;
            OnPropertyChanged();
            ApplyFilter();
        }
    }

    public bool CanFilter => _hasList;

    // ---- 一覧 ----

    /// <summary>絞り込んだ一覧の行 (ListView.ItemsSource。差し替えるだけで、中身は変えない)。</summary>
    public IReadOnlyList<RestoreEntryViewModel> Items => _items;

    public string ListSummaryText => _hasList
        ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Count"), _items.Count, _all.Count)
        : string.Empty;

    /// <summary>空の一覧の文 (キーは Rules が決める。出すものが在れば空)。</summary>
    public string EmptyText => _hasList && RestorePageRules.EmptyKey(_all.Count, _items.Count) is { } key
        ? Strings.Get(key)
        : string.Empty;

    public bool ShowEmpty => EmptyText.Length > 0;

    public string SelectionText => string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Selected"), _selectionCount);

    // ---- 復元 ----

    public bool IsRestoring => _isRestoring;

    public bool CanExtract => !_isRestoring && !_isScanning && !_isOpeningOther && !IsBlockedByBackup && _selectionCount > 0;

    /// <summary>元の場所に戻せる: 設定の保存先から作った一覧で、選んだものがある。</summary>
    public bool CanRestoreToOriginal => CanExtract && IsSettingsSource && _shownFromSettings;

    /// <summary>状態の画面で実行か整理の削除が進んでいる (復元は始められない。理由をボタンの横に出す)。</summary>
    private bool IsBlockedByBackup => _gate.Busy is OperationKind.Run or OperationKind.Cleanup;

    /// <summary>復元を始められない理由 (実行中 / 整理の削除中) をボタンの横に出すか。</summary>
    public bool ShowBlockedReason => IsBlockedByBackup;

    public string BlockedReasonText => _gate.Busy switch
    {
        OperationKind.Run => Strings.Get("Restore_BlockedByRun"),
        OperationKind.Cleanup => Strings.Get("Restore_BlockedByCleanup"),
        OperationKind.None or OperationKind.Restore => string.Empty,
    };

    /// <summary>「元の場所に戻す」が使えない理由 (設定なし) をボタンの横に出すか (始められない理由を出しているときは出さない)。</summary>
    public bool ShowToOriginalReason => IsOtherSource && !IsBlockedByBackup;

    /// <summary>操作の説明をボタンの横に出すか (設定の保存先で、始められない理由を出していないとき)。</summary>
    public bool ShowActionsHint => IsSettingsSource && !IsBlockedByBackup;

    public bool CanCancelRestore => _isRestoring && !_isCancellingRestore && !_isCountingConflicts;

    public double RestoreProgressMaximum => Math.Max(1, _restoreTotal);

    public double RestoreProgressValue => _restoreDone;

    public bool IsRestoreProgressIndeterminate => _isCountingConflicts;

    public string RestoreText => _isCancellingRestore
        ? Strings.Get("Restore_Cancelling")
        : _isCountingConflicts
            ? Strings.Get("Restore_Counting")
            : string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Restoring"), _restoreDone, _restoreTotal);

    // ---- ページ・ウインドウから ----

    /// <summary>復元の画面が出た: 設定の保存先で、出している一覧が今の設定のものでなければ走査し直す。</summary>
    public void OnPageShown()
    {
        if (_disposed)
        {
            return;
        }

        NotifySource();
        if (_isScanning || _isRestoring || _isOpeningOther || IsOtherSource)
        {
            return;
        }

        if (!string.Equals(SettingsSourceKey(), _shownSourceKey, StringComparison.OrdinalIgnoreCase) || !_hasList)
        {
            _ = ScanAsync();
        }
    }

    /// <summary>ListView の選択が変わった (件数だけを持つ。項目は操作のときにページから受け取る)。</summary>
    public void SetSelectionCount(int count)
    {
        if (count == _selectionCount)
        {
            return;
        }

        _selectionCount = count;
        OnPropertyChanged(nameof(SelectionText));
        NotifyRestore();
    }

    /// <summary>
    /// ウインドウを閉じようとしたとき。復元の途中なら取り消して、項目の境目で止まってから close を呼ぶ
    /// (コピーの途中でアプリを終わらせない)。閉じるのを待たせたら true。
    /// </summary>
    public bool DeferCloseWhileBusy(Action close)
    {
        if (!_isRestoring)
        {
            return false;
        }

        _services.Log.Info(Module, "復元の途中でウインドウを閉じようとしたため、取り消してから閉じます。");
        _afterRestore = close;
        CancelRestore();
        return true;
    }

    // ---- 走査元の切り替え ----

    /// <summary>「別の保存先を開く」: フォルダーを選ばせ、目印があるときだけ受け付けて PC 名を選べるようにする。</summary>
    public async Task OpenOtherAsync()
    {
        if (!CanChangeSource)
        {
            return;
        }

        Message.Clear();
        ResultMessage.Clear();

        // 選択の画面を開いている間から「開いている途中」にする (二度押しで 2 つ目の画面を開かない。走査元を変えるボタンも押せない)。
        _isOpeningOther = true;
        NotifySource();
        NotifyRestore();
        var outcome = await _ui.PickFolderAsync();
        if (outcome.Kind != PickOutcomeKind.Picked || outcome.Path is not { } path || _disposed)
        {
            _isOpeningOther = false;
            if (!_disposed)
            {
                NotifySource();
                NotifyRestore();
                switch (outcome.Kind)
                {
                    case PickOutcomeKind.NoPath:
                        Message.Show(StatusLevel.Warning, Strings.Get("Picker_NoPath"));
                        break;
                    case PickOutcomeKind.Failed:
                        // 理由は UiHost がログに書いた。
                        Message.Show(StatusLevel.Error,
                            string.Format(CultureInfo.CurrentCulture, Strings.Get("Picker_Failed"), _services.Paths.LogDir));
                        break;
                    case PickOutcomeKind.Picked:
                    case PickOutcomeKind.Cancelled:
                        break;
                }
            }

            return;
        }

        OtherInspection inspection;
        try
        {
            inspection = await Task.Run(() => InspectOther(path), _lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, $"選んだ保存先を確かめられませんでした: {path}", ex);
            inspection = new OtherInspection(DestinationInspection.Unreachable, [], false);
        }
        finally
        {
            _isOpeningOther = false;
            if (!_disposed)
            {
                NotifySource();
                NotifyRestore();
            }
        }

        if (_disposed)
        {
            return;
        }

        if (inspection.InvalidPath)
        {
            Message.Show(StatusLevel.Warning, Strings.Get("Restore_Other_Invalid"));
            return;
        }

        if (RestorePageRules.InspectKey(inspection.Kind) is { } refusal)
        {
            Message.Show(StatusLevel.Warning, InspectText(refusal));
            return;
        }

        if (inspection.Machines.Count == 0)
        {
            Message.Show(StatusLevel.Warning, Strings.Get("Restore_Other_NoMachines"));
            return;
        }

        _services.Log.Info(Module, $"別の保存先を開きました: {path} (PC 名 {inspection.Machines.Count} 個)");
        _sourceKind = RestoreSourceKind.Other;
        _otherPath = path;
        _machineNames = inspection.Machines;
        _machineIndex = RestorePageRules.DefaultMachineIndex(inspection.Machines, Environment.MachineName);
        NotifySource();
        await ScanAsync();
    }

    /// <summary>「設定の保存先に戻す」。</summary>
    public Task UseSettingsDestinationAsync()
    {
        if (!CanChangeSource || IsSettingsSource)
        {
            return Task.CompletedTask;
        }

        Message.Clear();
        ResultMessage.Clear();
        _sourceKind = RestoreSourceKind.Settings;
        _otherPath = null;
        _machineNames = [];
        _machineIndex = -1;
        NotifySource();
        return ScanAsync();
    }

    /// <summary>「読み直す」。</summary>
    public Task RescanAsync() => CanRescan ? ScanAsync() : Task.CompletedTask;

    /// <summary>走査の「中止」。出していた一覧はそのまま残す。</summary>
    public void CancelScan()
    {
        try
        {
            _scanCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 終わった直後。
        }
    }

    private sealed record OtherInspection(DestinationInspection Kind, IReadOnlyList<string> Machines, bool InvalidPath);

    /// <summary>選んだフォルダーの目印と PC 名 (バックグラウンド)。</summary>
    private OtherInspection InspectOther(string path)
    {
        DestinationInspected inspected;
        try
        {
            inspected = DestinationSetup.Inspect(path, Environment.MachineName);
        }
        catch (ArgumentException e)
        {
            _services.Log.Warn(Module, $"選んだフォルダーを保存先として確かめられませんでした: {path}: {e.Message}");
            return new OtherInspection(DestinationInspection.Unreachable, [], true);
        }

        if (inspected.Kind != DestinationInspection.HasMarker)
        {
            _services.Log.Info(Module, $"選んだフォルダーを受け付けませんでした ({inspected.Kind}): {path}");
            return new OtherInspection(inspected.Kind, [], false);
        }

        // 属性も読む: 保存先がドライブ直下のとき、隠し・システムのフォルダー ($RECYCLE.BIN など) を PC 名の候補にしない。
        IReadOnlyList<(string Name, FileAttributes Attributes)> folders;
        try
        {
            folders = new DirectoryInfo(path).EnumerateDirectories().Select(d => (d.Name, d.Attributes)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 目印は読めたが一覧を読めなかった。目印の PC 名だけで続ける。
            _services.Log.Warn(Module, $"保存先の PC 名のフォルダーを一覧できませんでした: {path}: {e.GetType().Name}: {e.Message}");
            folders = [];
        }

        return new OtherInspection(inspected.Kind, RestorePageRules.MachineNamesFromFolders(inspected.Marker?.Machines, folders), false);
    }

    // ---- 走査 ----

    /// <summary>走査元を確かめてから一覧を作る。前の走査は取り消す。走査元が出している一覧と違えば、先に一覧を空にする。</summary>
    private async Task ScanAsync()
    {
        if (_disposed || _isRestoring)
        {
            return;
        }

        Message.Clear();
        CancelScan();
        var generation = ++_scanGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scanCts = cts;
        var ct = cts.Token;
        string? where = null;
        try
        {
            DestinationLayout layout;
            string key;
            var fromSettings = IsSettingsSource;
            if (fromSettings)
            {
                var settings = _settings.Current;
                switch (StatusPageRules.ClassifyDestination(settings, Environment.MachineName))
                {
                    case DestinationConfig.NotSet:
                        ClearList();
                        Message.Show(StatusLevel.Normal, Strings.Get("Restore_DestinationNotSet"));
                        return;
                    case DestinationConfig.Invalid:
                        ClearList();
                        Message.Show(StatusLevel.Warning, Strings.Get("Restore_DestinationInvalid"));
                        return;
                    case DestinationConfig.Ok:
                        break;
                }

                var destination = settings.Destination!;
                key = SettingsSourceKey()!;
                layout = new DestinationLayout(destination.Path, Environment.MachineName);
                where = layout.MachineRoot;
                PrepareScan(key);

                // 「中止」を確認の完了 (SMB のタイムアウトは数十秒) まで待たせない: 待つのをやめるだけで、確認そのものは裏で終わり、
                // 結果は世代で捨てる。
                DestinationCheck check;
                try
                {
                    check = await Task.Run(() => new DestinationProbe(new RealFileSystemProbe()).Check(destination)).WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _services.Log.Warn(Module, $"保存先を確かめられませんでした: {destination.Path}: {ex.GetType().Name}: {ex.Message}");
                    check = new DestinationCheck(DestinationStatus.Unreachable, null, DestinationCheck.UnknownFreeBytes);
                }

                if (generation != _scanGeneration || _disposed)
                {
                    return;
                }

                if (RestorePageRules.DestinationKey(check.Status) is { } refusal)
                {
                    // 前の一覧は確かめられない保存先のものになったので出さない (目印が違うなら別のドライブの中身かもしれない)。
                    _services.Log.Warn(Module, $"保存先を確かめられないため一覧を作りません ({check.Status}): {destination.Path}");
                    ClearList();
                    Message.Show(StatusLevel.Warning, DestinationText(refusal));
                    return;
                }
            }
            else
            {
                if (_otherPath is not { } path || _machineIndex < 0 || _machineIndex >= _machineNames.Count)
                {
                    return;
                }

                var machine = _machineNames[_machineIndex];
                key = OtherSourceKey(path, machine);
                layout = new DestinationLayout(path, machine);
                where = layout.MachineRoot;
                PrepareScan(key);

                var inspection = await Task.Run(() =>
                {
                    try
                    {
                        return (DestinationInspection?)DestinationSetup.Inspect(path, Environment.MachineName).Kind;
                    }
                    catch (ArgumentException)
                    {
                        return null;
                    }
                }).WaitAsync(ct); // 「中止」で待つのをやめる (確認は裏で終わり、結果は世代で捨てる)

                if (generation != _scanGeneration || _disposed)
                {
                    return;
                }

                if (inspection is not { } kind)
                {
                    ClearList();
                    Message.Show(StatusLevel.Warning, Strings.Get("Restore_Other_Invalid"));
                    return;
                }

                if (RestorePageRules.InspectKey(kind) is { } refusal)
                {
                    _services.Log.Warn(Module, $"保存先を確かめられないため一覧を作りません ({kind}): {path}");
                    ClearList();
                    Message.Show(StatusLevel.Warning, InspectText(refusal));
                    return;
                }
            }

            var progress = new Progress<ScanProgress>(p =>
            {
                if (generation == _scanGeneration && !_disposed)
                {
                    _scanCount = p.Entries;
                    OnPropertyChanged(nameof(ScanText));
                }
            });
            var started = Stopwatch.StartNew();
            var entries = await _catalog.ScanAsync(layout, progress, ct);
            if (generation != _scanGeneration || _disposed)
            {
                return;
            }

            _services.Log.Info(Module, $"復元の一覧を作りました: {entries.Count} 件 ({started.Elapsed.TotalSeconds:0.0} 秒) {layout.MachineRoot}");
            ShowList(entries, key, fromSettings);
        }
        catch (OperationCanceledException)
        {
            if (generation == _scanGeneration && !_disposed)
            {
                Message.Show(StatusLevel.Normal, Strings.Get("Restore_ScanCancelled"));
            }
        }
        catch (Exception ex)
        {
            if (generation == _scanGeneration && !_disposed)
            {
                // 前の一覧は、もう確かめられない場所のものになった (PC 名フォルダーが再解析ポイントに差し替わったなど)。
                // 保存先を確かめられないときと同じく出さない (その一覧から元の場所に戻さないため)。
                ClearList();
                var file = _services.FileLog.TryError(Module, $"復元の一覧を作れませんでした: {where}", ex);
                Message.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_ScanFailed"), SeeLog(file)));
            }
        }
        finally
        {
            if (generation == _scanGeneration)
            {
                _scanCts = null;
                _isScanning = false;
                if (!_disposed)
                {
                    NotifyScan();
                }
            }

            cts.Dispose();
        }
    }

    /// <summary>走査を始めた印。走査元が出している一覧と違えば、別の保存先の一覧を新しい走査元のものとして見せないよう空にする。</summary>
    private void PrepareScan(string key)
    {
        if (!string.Equals(key, _shownSourceKey, StringComparison.OrdinalIgnoreCase))
        {
            ClearList();
        }

        _scanCount = 0;
        _isScanning = true;
        NotifyScan();
    }

    private string? SettingsSourceKey()
        => _settings.Current.Destination is { } d
            ? "settings|" + d.Path + "|" + d.MarkerId.ToString("N", CultureInfo.InvariantCulture) + "|" + Environment.MachineName
            : null;

    private static string OtherSourceKey(string path, string machine) => "other|" + path + "|" + machine;

    // ---- 一覧と絞り込み ----

    private void ShowList(IReadOnlyList<RestoreEntry> entries, string key, bool fromSettings)
    {
        _all = entries;
        _shownSourceKey = key;
        _shownFromSettings = fromSettings;
        _hasList = true;
        RebuildFilterChoices();
        ApplyFilter();
    }

    private void ClearList()
    {
        _all = [];
        _shownSourceKey = null;
        _shownFromSettings = false;
        _hasList = false;
        RebuildFilterChoices();
        ApplyFilter();
    }

    /// <summary>版と対象の選択肢を一覧から作り直す。選んでいたものが新しい一覧にもあれば、それを選んだままにする。</summary>
    private void RebuildFilterChoices()
    {
        var oldVersion = _versionIndex >= 0 && _versionIndex < _versionFilters.Count ? _versionFilters[_versionIndex] : VersionFilter.All;
        var oldTarget = _targetIndex > 0 && _targetIndex - 1 < _displayNames.Count ? _displayNames[_targetIndex - 1] : null;

        _versionFilters = RestorePageRules.VersionFilters(_all);
        var currentLabel = Strings.Get("Restore_Version_Current");
        _versionLabels = _versionFilters.Select(f => f.Kind switch
        {
            VersionFilterKind.All => Strings.Get("Restore_Version_All"),
            VersionFilterKind.Current => currentLabel,
            VersionFilterKind.Day => RestorePageRules.VersionText(f.Day, currentLabel, CultureInfo.CurrentCulture),
        }).ToList();
        var versionIndex = -1;
        for (var i = 0; i < _versionFilters.Count; i++)
        {
            if (_versionFilters[i] == oldVersion)
            {
                versionIndex = i;
                break;
            }
        }

        _versionIndex = Math.Max(0, versionIndex);

        _displayNames = RestorePageRules.DisplayNames(_all);
        _targetLabels = [Strings.Get("Restore_Target_All"), .. _displayNames];
        var targetIndex = 0;
        if (oldTarget is not null)
        {
            for (var i = 0; i < _displayNames.Count; i++)
            {
                if (string.Equals(_displayNames[i], oldTarget, StringComparison.OrdinalIgnoreCase))
                {
                    targetIndex = i + 1;
                    break;
                }
            }
        }

        _targetIndex = targetIndex;

        // ComboBox は ItemsSource が替わると選択を外すので、選択肢を先に、選択を後に知らせる。
        OnPropertyChanged(nameof(VersionLabels));
        OnPropertyChanged(nameof(VersionIndex));
        OnPropertyChanged(nameof(TargetLabels));
        OnPropertyChanged(nameof(TargetIndex));
        OnPropertyChanged(nameof(CanFilter));
    }

    private void OnSearchTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (_disposed)
        {
            return;
        }

        var text = string.IsNullOrWhiteSpace(_searchText) ? null : _searchText.Trim();
        if (text == _appliedText)
        {
            return;
        }

        _appliedText = text;
        ApplyFilter();
    }

    /// <summary>今の検索・版・対象で絞り込み、行の包みを作って ListView の中身を差し替える。</summary>
    private void ApplyFilter()
    {
        var version = _versionIndex >= 0 && _versionIndex < _versionFilters.Count ? _versionFilters[_versionIndex] : VersionFilter.All;
        var target = _targetIndex > 0 && _targetIndex - 1 < _displayNames.Count ? _displayNames[_targetIndex - 1] : null;
        var filtered = RestorePageRules.Filter(_all, version, _appliedText, target);

        var currentLabel = Strings.Get("Restore_Version_Current");
        var rows = new RestoreEntryViewModel[filtered.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i] = new RestoreEntryViewModel(filtered[i], currentLabel);
        }

        _items = rows;
        _selectionCount = 0; // ItemsSource を替えると ListView の選択は外れる
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ListSummaryText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(SelectionText));
        NotifyRestore();
    }

    // ---- 取り出す・元の場所に戻す ----

    /// <summary>「取り出す」: デスクトップの「復元」の下の新しいフォルダーへコピーし、エクスプローラーで開く。</summary>
    public async Task ExtractAsync(IReadOnlyList<RestoreEntry> selected)
    {
        if (!CanExtract || selected.Count == 0 || RefuseDuplicates(RestorePageRules.DuplicateTargets(selected)))
        {
            return;
        }

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var baseRoot = RestoreRunner.ExtractRoot(desktop, DateTimeOffset.Now);
        string? root = null;
        await RunAsync(selected.Count, async (progress, ct) =>
        {
            // 同じ秒の 2 回目が前の取り出しの中へ上書きで重ならないよう、在れば -2、-3 … を付ける (見に行けないものは在る側に倒す)。
            root = await Task.Run(() => RestorePageRules.UniqueExtractRoot(baseRoot, FolderEntryMayExist), ct)
                ?? throw new IOException($"取り出し先のフォルダーを決められませんでした (同じ名前が続いています): {baseRoot}");
            _services.Log.Info(Module, $"取り出します: {selected.Count} 件 → {root}");

            // 新しいフォルダーなので普段は上書きするものが無い (動きは Overwrite と同じ)。確かめた後に先へ現れたものがあっても、
            // 確認なしには上書きしない。
            var result = await _runner.RestoreAsync(selected, RestoreMode.Extract, root,
                new Dictionary<string, string>(), ConflictPolicy.SkipExisting, progress, ct);
            var opens = RestorePageRules.OpensExtractFolder(result);
            var text = ResultLine(Strings.Get("Restore_Result_Extract"), result);
            if (opens)
            {
                text += " " + string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Result_Folder"), root);
            }

            ShowResult(result, text);
            if (opens && !OpenInExplorer(root))
            {
                ResultMessage.Show(StatusLevel.Warning, text + " " + string.Format(CultureInfo.CurrentCulture,
                    Strings.Get("Restore_OpenFailed"), _services.Paths.LogDir));
            }
        }, cancelledNote: async () => root is { } made && await FolderEntryMayExistOffUiAsync(made)
            // 取り出し先は作った後 (在る、または見に行けないので在りうる) だけ案内する (まだ無いフォルダーを指さない)。
            // 1 件処理したことは「作った」の証拠にならない (上の階層を確かめられず全件を失敗にした場合など) ので、見に行く。
            ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Result_Folder"), made)
            : null);
    }

    /// <summary>中止の案内で取り出し先を見に行くときの待ちの上限 (超えたら在る側に倒す)。</summary>
    private static readonly TimeSpan CancelNoteCheckTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// <see cref="FolderEntryMayExist"/> を UI スレッドの外で見る (デスクトップがリダイレクトされた共有で回線が切れると、
    /// UI スレッドで見ると画面が固まるため)。上限までに答えが無ければ、見に行けないときと同じく在る側に倒す。
    /// </summary>
    private static async Task<bool> FolderEntryMayExistOffUiAsync(string path)
    {
        try
        {
            return await Task.Run(() => FolderEntryMayExist(path)).WaitAsync(CancelNoteCheckTimeout);
        }
        catch (TimeoutException)
        {
            return true;
        }
    }

    /// <summary>
    /// フォルダー (またはファイル) が在りうるか。「無い」と言われた (FileNotFound / DirectoryNotFound) ときだけ false。
    /// 見に行けないとき (権限・切断など) は在る側に倒す (取り出し先を重ねないため)。
    /// </summary>
    private static bool FolderEntryMayExist(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// 「元の場所に戻す」: 設定の対象 (有効・無効を問わない) の元フォルダーの同じ相対パスへコピーする。
    /// 同名のファイルが 1 件でもあれば、確認のダイアログ (上書き / 既にあるものは飛ばす / やめる) を 1 回だけ出す。
    /// </summary>
    public async Task RestoreToOriginalAsync(IReadOnlyList<RestoreEntry> selected)
    {
        // 重なりは実際の先のパスで判定する (入れ子の対象では、表示名が違っても同じファイルを指すことがある)。
        var sources = RestorePageRules.SourcePaths(_settings.Current.Sources);
        if (!CanRestoreToOriginal || selected.Count == 0 || RefuseDuplicates(RestorePageRules.DuplicateOriginalTargets(selected, sources)))
        {
            return;
        }

        await RunAsync(selected.Count, async (progress, ct) =>
        {
            // 書く先の保存先 (一覧を作った保存先と同じであること。走査の後に設定の保存先が変わっていれば何も書かない)。
            // 照合は 2 回: 数え上げの前 (ここ) と、確認のダイアログの後・実行の錠を取る直前 (下)。ダイアログの間に設定の画面で
            // 保存先を替えられても、一覧を作った保存先の複製を、替えた後の保存先のつもりで書かない。
            if (!StillShownDestination() || _settings.Current.Destination is not { } destination)
            {
                return;
            }

            _isCountingConflicts = true;
            NotifyRestore();
            ConflictCount count;
            try
            {
                count = await Task.Run(() => _runner.CountConflicts(selected, sources, ct), ct);
            }
            finally
            {
                _isCountingConflicts = false;
                NotifyRestore();
            }

            ct.ThrowIfCancellationRequested();
            var conflicts = count.Existing + count.Unverified;
            var plan = RestorePageRules.PlanToOriginal(conflicts);
            ConflictPolicy policy;
            if (plan.AskUser && RestorePageRules.DescribeConflicts(count.Existing, count.Unverified) is { } prompt)
            {
                // 言い切るのは在ると確かめた数だけ。見に行けなかった数は別に言う (書く時点でも見に行けなければ、方針によらず失敗になる)。
                var choice = await _ui.ChooseAsync(
                    FormatPart(prompt.Title),
                    string.Join(" ", prompt.Parts.Select(FormatPart)),
                    Strings.Get("Restore_Conflict_Overwrite"),
                    Strings.Get("Restore_Conflict_Skip"),
                    Strings.Get("Restore_Conflict_Cancel"));
                if (choice == DialogChoice.Failed)
                {
                    // ダイアログを出せなかった (理由は UiHost がログに書いた)。何も書かずに案内する。
                    ResultMessage.Show(StatusLevel.Warning,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_DialogFailed"), _services.Paths.LogDir));
                    return;
                }

                ConflictPolicy? chosen = choice switch
                {
                    DialogChoice.Primary => ConflictPolicy.Overwrite,
                    DialogChoice.Secondary => ConflictPolicy.SkipExisting,
                    DialogChoice.Close => null,
                    DialogChoice.Failed => null,
                };
                if (chosen is not { } picked)
                {
                    _services.Log.Info(Module, $"元の場所に戻すのをやめました (同名 {count.Existing} 件、確かめられなかった {count.Unverified} 件)。");
                    return;
                }

                policy = picked;

                // ダイアログの間にウインドウを閉じようとした。
                ct.ThrowIfCancellationRequested();
            }
            else
            {
                policy = plan.Policy ?? ConflictPolicy.SkipExisting;
            }

            // 2 回目の照合 (数え上げ・確認の間に設定の保存先が替わっていれば、錠を取らずに何も書かない)。
            if (!StillShownDestination())
            {
                return;
            }

            // 予約の実行 (別のプロセス) と並ばないよう、書く直前に実行の排他を取る (取れなければ何も書かない)。
            // 錠は復元の終わり (この本体を抜けるとき) に放す。
            var machineRoot = new DestinationLayout(destination.Path, Environment.MachineName).MachineRoot;
            using var runLock = await Task.Run(() => RunLock.TryAcquire(machineRoot, _services.Log), ct);
            if (runLock is null)
            {
                _services.Log.Warn(Module, $"バックアップの実行が進行中のため、元の場所に戻しませんでした: {machineRoot}");
                ResultMessage.Show(StatusLevel.Warning, Strings.Get("Restore_BlockedByScheduledRun"));
                return;
            }

            // 錠を取ったあと、書く直前に保存先と目印をもう一度確かめる (走査の後・確認の間に差し替わった保存先の中身を、
            // 元のファイルの上に書かない)。
            DestinationCheck check;
            try
            {
                // 走査と同じく WaitAsync で待つ: SMB が応答しないとき、「中止」で錠を持ったまま待ち続けない
                // (中止で抜けた後も確かめの処理は裏で終わるまで走るが、結果は使わない)。
                check = await Task.Run(() => new DestinationProbe(new RealFileSystemProbe()).Check(destination), ct).WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _services.Log.Warn(Module, $"保存先を確かめ直せませんでした: {destination.Path}: {ex.GetType().Name}: {ex.Message}");
                check = new DestinationCheck(DestinationStatus.Unreachable, null, DestinationCheck.UnknownFreeBytes);
            }

            if (check.Status != DestinationStatus.Ok)
            {
                _services.Log.Warn(Module, $"保存先を確かめ直せなかったため、元の場所に戻しませんでした ({check.Status}): {destination.Path}");
                ResultMessage.Show(StatusLevel.Warning, Strings.Get("Restore_DestinationChanged"));
                return;
            }

            ct.ThrowIfCancellationRequested();
            _services.Log.Info(Module, $"元の場所に戻します: {selected.Count} 件 (同名 {count.Existing} 件、確かめられなかった {count.Unverified} 件、{policy})");
            var result = await _runner.RestoreAsync(selected, RestoreMode.ToOriginal, null, sources, policy, progress, ct);
            ShowResult(result, ResultLine(Strings.Get("Restore_Result_ToOriginal"), result));
        });
    }

    /// <summary>
    /// 今の設定の保存先が、一覧を作った保存先と同じか。違えば (または保存先が無くなっていれば) 案内とログを出して false
    /// (「元の場所に戻す」は何も書かずにやめる)。
    /// </summary>
    private bool StillShownDestination()
    {
        if (_settings.Current.Destination is not null
            && string.Equals(SettingsSourceKey(), _shownSourceKey, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        _services.Log.Warn(Module, "一覧を作った後で設定の保存先が変わったため、元の場所に戻しませんでした。");
        ResultMessage.Show(StatusLevel.Warning, Strings.Get("Restore_DestinationChanged"));
        return false;
    }

    /// <summary>同じ先を指す項目が 2 つ以上選ばれていたら、実行せずに案内する (RestoreRunner はそれらを全部失敗にするため)。</summary>
    private bool RefuseDuplicates(IReadOnlyList<string> duplicates)
    {
        ResultMessage.Clear();
        if (duplicates.Count == 0)
        {
            return false;
        }

        ResultMessage.Show(StatusLevel.Warning,
            string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Duplicates"), duplicates.Count, duplicates[0]));
        return true;
    }

    /// <summary>復元の 1 回分 (数え上げ・確認・コピー)。取り消しと想定外の失敗をここで受け、終わったら閉じるのを待っていた処理を呼ぶ。</summary>
    /// <param name="cancelledNote">
    /// 中止したときの案内に添える 1 文 (取り出し先の場所など)。無ければ null を返す。ファイルシステムを見るなら UI スレッドの外で見ること
    /// (デスクトップがリダイレクトされた共有で回線が切れると、画面が固まるため)。
    /// </param>
    private async Task RunAsync(int total, Func<IProgress<int>, CancellationToken, Task> body, Func<Task<string?>>? cancelledNote = null)
    {
        // 画面の中の排他は押した瞬間に (同期で) 取る。実行・整理の削除が進んでいれば始めない (ボタンは無効で、理由が横に出ている)。
        if (_disposed || _isRestoring || !_gate.TryEnter(OperationKind.Restore))
        {
            return;
        }

        // 錠を取った直後から try に入る: 下の準備 (CreateLinkedTokenSource・通知の購読側) が投げても finally で必ず放す
        // (放さないと、以後は実行・整理の削除・復元のどれも押せなくなる)。
        CancellationTokenSource? cts = null;
        ReportedProgress? tracking = null;
        try
        {
            var own = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            cts = own;
            _restoreCts = own;
            _isRestoring = true;
            _isCancellingRestore = false;
            _restoreDone = 0;
            _restoreTotal = total;
            NotifySource();
            NotifyScan();
            NotifyRestore();

            var progress = new Progress<int>(done =>
            {
                if (ReferenceEquals(_restoreCts, own) && !_disposed)
                {
                    _restoreDone = done;
                    OnPropertyChanged(nameof(RestoreProgressValue));
                    OnPropertyChanged(nameof(RestoreText));
                }
            });

            // 1 件でも処理したか (Core が項目を処理するたびに、その場で印を立てる)。Progress<T> の知らせは UI スレッドへ後から届くので、
            // 中止の案内を決めるときにはまだ届いていないことがある。そこで知らせとは別に、報告の呼び出しそのもので数える。
            tracking = new ReportedProgress(progress);

            await body(tracking, own.Token);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                // 項目の境目で止めた。1 件でも処理していれば、それまでに復元したものは残る (件数は Core がログに書く)。取り出しなら、
                // その場所も案内する。1 件も処理していなければ (数え上げ中・確認の後・最初の項目の前)、何も書いていないと言う。
                string text;
                if (tracking?.Reported == true)
                {
                    text = string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Cancelled"), _services.Paths.LogDir);
                    if (cancelledNote is not null && await cancelledNote() is { Length: > 0 } note)
                    {
                        text += " " + note;
                    }
                }
                else
                {
                    text = Strings.Get("Restore_CancelledNothingWritten");
                }

                // 添える文を待つ間に閉じられたら出さない。
                if (!_disposed)
                {
                    ResultMessage.Show(StatusLevel.Warning, text);
                }
            }
        }
        catch (Exception ex)
        {
            var file = _services.FileLog.TryError(Module, "復元できませんでした。", ex);
            if (!_disposed)
            {
                ResultMessage.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Restore_Failed"), SeeLog(file)));
            }
        }
        finally
        {
            _restoreCts = null;
            cts?.Dispose();
            _isRestoring = false;
            _isCountingConflicts = false;
            _isCancellingRestore = false;
            _gate.Exit();
            if (!_disposed)
            {
                NotifySource();
                NotifyScan();
                NotifyRestore();
            }
        }

        var after = _afterRestore;
        _afterRestore = null;
        after?.Invoke();
    }

    /// <summary>復元の「中止」(項目の境目で止まる)。</summary>
    public void CancelRestore()
    {
        if (_restoreCts is not { } cts || _isCancellingRestore)
        {
            return;
        }

        _isCancellingRestore = true;
        NotifyRestore();
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 終わった直後。
        }
    }

    /// <summary>「取り出し: 復元 N / 飛ばした M / 失敗 K」(件数だけを言う。復元は先の大きさまで確かめた数)。</summary>
    private static string ResultLine(string format, RestoreResult result)
        => string.Format(CultureInfo.CurrentCulture, format, result.Restored, result.Skipped, result.Failures.Count);

    private void ShowResult(RestoreResult result, string text)
    {
        if (result.Failures.Count > 0)
        {
            var file = _services.FileLog.TryError(Module, $"復元できなかったファイルが {result.Failures.Count} 件あります (理由はこの前の行)。");
            text += " " + SeeLog(file);
        }

        ResultMessage.Show(RestorePageRules.ResultLevel(result), text);
    }

    /// <summary>
    /// エクスプローラーで path を開く。作った直後のフォルダー (初めての「復元」フォルダー) で、エクスプローラーが取り出し先でなく
    /// 起動元の作業フォルダーを開いたことがあった (手動確認で 1 回。原因は確かめていない: 作った直後のパスをエクスプローラーが
    /// まだ読めなかったと推定)。作業フォルダーも path にして、どちらでも取り出し先が開くようにする。
    /// </summary>
    private bool OpenInExplorer(string path)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe")
            {
                ArgumentList = { path },
                UseShellExecute = false,
                WorkingDirectory = path,
            });
            return true;
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, $"エクスプローラーで開けませんでした: {path}", ex);
            return false;
        }
    }

    // ---- 文言 ----

    private string SeeLog(string? logFile) => logFile is not null
        ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_SeeLog"), logFile)
        : string.Format(CultureInfo.CurrentCulture, Strings.Get("Status_LogNotWritten"), _services.Paths.LogDir);

    // 保存先の確認・別の保存先の確認の文は、Rules (RestorePageRules.DestinationKey / InspectKey) が返すキーをそのまま引く
    // (どのキーも ja の resw に在ることは単体テストで固定)。
    private static string DestinationText(string key) => Strings.Get(key);

    private static string InspectText(string key) => Strings.Get(key);

    /// <summary>Rules が返した文の部品 (キーと引数) を画面の文にする。</summary>
    private static string FormatPart(TextPart part)
        => string.Format(CultureInfo.CurrentCulture, Strings.Get(part.Key), part.Args);

    // ---- 変更の通知 ----

    private void NotifySource()
    {
        OnPropertyChanged(nameof(IsOtherSource));
        OnPropertyChanged(nameof(IsSettingsSource));
        OnPropertyChanged(nameof(SourceTitleText));
        OnPropertyChanged(nameof(SourcePathText));
        OnPropertyChanged(nameof(MachineText));
        OnPropertyChanged(nameof(MachineNames));
        OnPropertyChanged(nameof(MachineIndex));
        OnPropertyChanged(nameof(ShowUseSettings));
        OnPropertyChanged(nameof(CanChangeSource));
        OnPropertyChanged(nameof(CanRescan));
        OnPropertyChanged(nameof(ShowToOriginalReason));
        OnPropertyChanged(nameof(ShowActionsHint));
    }

    private void NotifyScan()
    {
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(ScanText));
        OnPropertyChanged(nameof(CanRescan));
        NotifyRestore();
    }

    private void NotifyRestore()
    {
        OnPropertyChanged(nameof(IsRestoring));
        OnPropertyChanged(nameof(CanExtract));
        OnPropertyChanged(nameof(CanRestoreToOriginal));
        OnPropertyChanged(nameof(CanCancelRestore));
        OnPropertyChanged(nameof(RestoreProgressMaximum));
        OnPropertyChanged(nameof(RestoreProgressValue));
        OnPropertyChanged(nameof(IsRestoreProgressIndeterminate));
        OnPropertyChanged(nameof(RestoreText));
        OnPropertyChanged(nameof(ShowBlockedReason));
        OnPropertyChanged(nameof(BlockedReasonText));
        OnPropertyChanged(nameof(ShowToOriginalReason));
        OnPropertyChanged(nameof(ShowActionsHint));
    }

    /// <summary>画面の中の排他が変わった (状態の画面で実行・整理の削除が始まった・終わった): ボタンと理由を合わせ直す。</summary>
    private void OnGateChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            NotifyRestore();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Changed -= OnGateChanged;
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTimerTick;
        try
        {
            _scanCts?.Cancel(); // 後始末 (Dispose) は ScanAsync の finally が行う
            _restoreCts?.Cancel(); // 同じく RunAsync の finally
        }
        catch (ObjectDisposedException)
        {
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private enum RestoreSourceKind
    {
        Settings,
        Other,
    }

    /// <summary>報告を受けたらその場で印を立て、画面の Progress に渡す (中止の案内で「1 件でも処理したか」を確かに知るため)。</summary>
    private sealed class ReportedProgress(IProgress<int> inner) : IProgress<int>
    {
        private volatile bool _reported;

        public bool Reported => _reported;

        public void Report(int value)
        {
            _reported = true;
            inner.Report(value);
        }
    }
}
