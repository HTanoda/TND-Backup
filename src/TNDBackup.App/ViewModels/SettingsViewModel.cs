using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TNDBackup.App.Services;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Scheduling;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Headless;
using TaskSchedulerException = TNDBackup.Core.Scheduling.TaskSchedulerException;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 設定画面 (と初回の案内) の中身。<see cref="Current"/> が画面の正で、変更のたびに
/// <c>SettingsStore.Save(SettingsPath, SettingsStore.Clamp(next))</c> を行い、保存できたときだけ <c>Current = next</c> にする
/// (保存ボタンは無い)。保存できなければ、操作した場所の InfoBar に案内を出し、画面を <see cref="Current"/> の値に戻す。
/// <para>
/// 検証 (<see cref="Problems"/>) は Clamp を通す前の <see cref="Current"/> に対して <see cref="SettingsEditor.Validate"/> で行う
/// (規則は Core の門と同じ関数。ここには持たない)。
/// </para>
/// <para>
/// ファイル・COM (予約)・フォルダーの判定はすべてバックグラウンドで行い、結果を UI スレッドに戻す。UI スレッドから使う。
/// 部品 (DestinationPicker / SourceList / SchedulePanel) は設定画面と初回の案内で同じインスタンスを共有する。
/// </para>
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private const string Module = "settings";

    private readonly AppServices _services;
    private readonly IUiHost _ui;
    private readonly ITaskScheduler _scheduler;

    /// <summary>保存を 1 つずつ行う (速い連続操作で、古い内容が後から書かれないように)。</summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    /// <summary>予約の操作 (問い合わせ・登録・解除) を 1 つずつ行う。</summary>
    private readonly SemaphoreSlim _scheduleGate = new(1, 1);

    /// <summary>概算サイズを同時に数える数。</summary>
    private readonly SemaphoreSlim _estimateSlots = new(2, 2);

    /// <summary>
    /// 起動時に設定ファイルを読めなかった (壊れている・見に行けない) ときは真。画面からの最初の保存の前に、元のファイルを
    /// 同じフォルダーに残す (起動時の「上書きしない」を、画面で何かを変えただけで破らないため)。残せなければ保存しない。
    /// </summary>
    private bool _preserveBrokenFile;

    /// <summary>読み込めなかった設定ファイルを写し終えた (保存に失敗しても、次の保存で写し直さない)。</summary>
    private bool _brokenCopyDone;

    /// <summary>写した先 (元が「無い」と言われて写すものが無かったときは null)。</summary>
    private string? _brokenCopyPath;

    /// <summary>ウインドウを閉じるときに、保存・予約の操作を待つ上限。</summary>
    private static readonly TimeSpan CloseWaitLimit = TimeSpan.FromSeconds(10);

    /// <summary>進行中の保存と予約の操作 (UI スレッドだけが読み書きする)。</summary>
    private readonly List<Task> _pending = [];

    private bool _isWaitingForClose;

    /// <summary>保存に失敗した回数 (閉じるのを待っている間に失敗したかを見分ける)。</summary>
    private int _saveFailures;

    /// <summary>画面の項目ごとの、利用者が最後に要求した値 (保存待ち) と、その要求の番号 (<see cref="Request{T}"/>)。</summary>
    private readonly Dictionary<string, (object? Value, int Ticket)> _requested = [];

    private int _requestTicket;

    private IReadOnlyList<SettingsProblem> _problems = [];
    private ScheduledTaskStatus? _scheduleStatus;
    private bool _isScheduleBusy;
    private string _scheduleBusyText = string.Empty;
    private bool _isDestinationBusy;
    private bool _isPickingFolder;
    private bool _knownFoldersRequested;
    private int _sourcesActivations;

    public SettingsViewModel(AppServices services, IUiHost ui, ITaskScheduler scheduler)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        Current = services.Settings;
        _preserveBrokenFile = services.SettingsOutcome != SettingsLoadOutcome.Loaded;
        Refresh();
    }

    // ---- 全体 ----

    /// <summary>画面の正。保存に成功した設定だけが入る。</summary>
    public BackupSettings Current { get; private set; }

    /// <summary><see cref="Current"/> の検証結果 (SettingsEditor.Validate)。</summary>
    public IReadOnlyList<SettingsProblem> Problems => _problems;

    /// <summary>実行を止める問題が無い (「今すぐバックアップ」「予約を登録」を押せる)。</summary>
    public bool CanRun => SettingsPageRules.FirstBlocking(_problems) is null;

    public bool IsRunBlocked => !CanRun;

    /// <summary>実行できない理由 (最初の 1 件)。実行できるときは空。</summary>
    public string RunBlockedReason => SettingsPageRules.FirstBlocking(_problems) is { } p ? ProblemText(p.Kind) : string.Empty;

    /// <summary>設定ファイルを読めずに既定の設定を出していることの案内 (最初の保存で元のファイルを残すまで)。</summary>
    public bool ShowBrokenSettingsNotice => _preserveBrokenFile;

    /// <summary>保持日数・通知・配色など、ページに直接置く項目の結果。</summary>
    public InfoMessage GeneralMessage { get; } = new();

    /// <summary>ページの先頭に出す知らせ (読み込めなかった設定ファイルを残したこと)。</summary>
    public InfoMessage NoticeMessage { get; } = new();

    public InfoMessage DestinationMessage { get; } = new();

    public InfoMessage SourcesMessage { get; } = new();

    public InfoMessage ScheduleMessage { get; } = new();

    /// <summary>問題 1 件の文 (resw)。キーの対応は SettingsPageRules (単体テストで resw に在ることを固定)。</summary>
    public static string ProblemText(SettingsProblemKind kind) => Strings.Get(SettingsPageRules.ProblemKey(kind));

    // ---- 保存先 ----

    public bool IsDestinationSet => Current.Destination is { Path.Length: > 0 };

    public string DestinationText => Current.Destination is { Path.Length: > 0 } d ? d.Path : Strings.Get("Destination_NotSet");

    public bool IsDestinationBusy
    {
        get => _isDestinationBusy;
        private set
        {
            if (SetProperty(ref _isDestinationBusy, value))
            {
                OnPropertyChanged(nameof(CanPickDestination));
            }
        }
    }

    public bool CanPickDestination => !_isDestinationBusy;

    // ---- 対象 ----

    public ObservableCollection<KnownFolderItemViewModel> KnownFolders { get; } = [];

    public ObservableCollection<SourceItemViewModel> Sources { get; } = [];

    public bool HasNoSources => (Current.Sources ?? []).Count == 0;

    // ---- 保持・通知・配色 (TwoWay。書くと保存し、結果で正の値に戻る) ----

    // 書き込み (setter) の重ねの判断は、保存済みの Current ではなく「利用者が最後に要求した値」(保存待ちの値) と比べる。
    // - 速い二度押し (オフ → オン): 後の「オン」は保存済みの値と同じに見えるが、先の「オフ」がまだ保存待ち。最後に要求した
    //   値 (オフ) と比べるので捨てない (後の操作を失わない)。
    // - バインディングの書き戻し: 画面を合わせ直すたびに、部品が同じ値を書き戻してくる (TimePicker は毎回新しい値の箱で書く)。
    //   最後に要求した値・保存済みの値と同じなら積まない (積むと、保存 → 画面の合わせ直し → 書き戻し … が止まらない)。
    // getter も保存待ちの値を返す (合わせ直しで、保存待ちの操作の表示を古い値に戻さない)。保存が終わったら (成功でも失敗でも)
    // 要求を消してから画面を合わせ直す (失敗なら保存済みの値に戻る)。

    public double RetentionDays
    {
        get => Shown(nameof(RetentionDays), (double)Current.RetentionDays);
        set => RequestInt(nameof(RetentionDays), value, 1, 365, s => s.RetentionDays, (s, v) => s with { RetentionDays = v });
    }

    public bool NotifyOnFailure
    {
        get => Shown(nameof(NotifyOnFailure), NotificationsOf(Current).OnFailure);
        set => Request(nameof(NotifyOnFailure), value, NotificationsOf(Current).OnFailure,
            settled => ApplyAsync(s => NotificationsOf(s).OnFailure == value
                ? null
                : s with { Notifications = NotificationsOf(s) with { OnFailure = value } }, GeneralMessage, settled));
    }

    public double DestinationMissingDays
    {
        get => Shown(nameof(DestinationMissingDays), (double)NotificationsOf(Current).OnDestinationMissingDays);
        set => RequestInt(nameof(DestinationMissingDays), value, 1, 30, s => NotificationsOf(s).OnDestinationMissingDays,
            (s, v) => s with { Notifications = NotificationsOf(s) with { OnDestinationMissingDays = v } });
    }

    /// <summary>0 = Windows の設定に従う、1 = ライト、2 = ダーク。</summary>
    public int ThemeIndex
    {
        get => Shown(nameof(ThemeIndex), SavedThemeIndex);
        set
        {
            if (value < 0)
            {
                return; // ComboBox が選択なしを書くことがある
            }

            var theme = value switch
            {
                1 => ThemeService.LightValue,
                2 => ThemeService.DarkValue,
                _ => ThemeService.SystemValue,
            };
            Request(nameof(ThemeIndex), value, SavedThemeIndex, settled => SetThemeAsync(theme, settled));
        }
    }

    private int SavedThemeIndex => Current.Theme switch
    {
        ThemeService.LightValue => 1,
        ThemeService.DarkValue => 2,
        _ => 0,
    };

    // ---- 予約 ----

    /// <summary>実行時刻 (TimePicker。分まで)。</summary>
    public TimeSpan? DailyAtTime
    {
        get
        {
            if (_requested.TryGetValue(nameof(DailyAtTime), out var r) && r.Value is string pending
                && TimeOnly.TryParseExact(pending, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var p))
            {
                return new TimeSpan(p.Hour, p.Minute, 0);
            }

            var at = ExpectedDefinition().DailyAt;
            return new TimeSpan(at.Hour, at.Minute, 0);
        }
        set
        {
            if (value is not { } t)
            {
                _ = ApplyAsync(_ => null, ScheduleMessage); // 空にはできない。正の値に戻す
                return;
            }

            // 比べるのは「HH:mm」の文字 (TimePicker は秒や箱の違う同じ時刻を書き戻してくる)。
            var text = new TimeOnly(t.Hours, t.Minutes).ToString("HH:mm", CultureInfo.InvariantCulture);
            var saved = ExpectedDefinition().DailyAt.ToString("HH:mm", CultureInfo.InvariantCulture);
            Request(nameof(DailyAtTime), text, saved,
                settled => SetScheduleAsync(x => x.DailyAt == text ? null : x with { DailyAt = text }, settled));
        }
    }

    public bool RunAtLogon
    {
        get => Shown(nameof(RunAtLogon), ScheduleOf(Current).RunAtLogon);
        set => Request(nameof(RunAtLogon), value, ScheduleOf(Current).RunAtLogon,
            settled => SetScheduleAsync(x => x.RunAtLogon == value ? null : x with { RunAtLogon = value }, settled));
    }

    /// <summary>保存待ちの要求があればその値、無ければ保存済みの値。</summary>
    private T Shown<T>(string name, T saved)
        => _requested.TryGetValue(name, out var r) && r.Value is T pending ? pending : saved;

    /// <summary>
    /// 画面からの変更 1 回分。最後に要求した値 (無ければ保存済みの値) と同じなら積まない (書き戻し)。違えば要求として覚えて
    /// apply を積む。apply には「保存が終わった」を知らせる口 (settled) を渡す: 画面を合わせ直す直前に呼ばれ、この要求が
    /// 最後の要求なら消す (後から別の要求が積まれていれば、その要求を残す)。
    /// </summary>
    private void Request<T>(string name, T value, T saved, Func<Action, Task> apply)
    {
        if (EqualityComparer<T>.Default.Equals(value, Shown(name, saved)))
        {
            return;
        }

        var ticket = ++_requestTicket;
        _requested[name] = (value, ticket);
        _ = apply(() =>
        {
            if (_requested.TryGetValue(name, out var r) && r.Ticket == ticket)
            {
                _requested.Remove(name);
            }
        });
    }

    public bool IsScheduleBusy => _isScheduleBusy;

    /// <summary>予約の状態の 1 行 (登録済み + 次回予定 / 未登録 / 確かめられませんでした)。</summary>
    public string ScheduleStatusText
    {
        get
        {
            if (_isScheduleBusy)
            {
                return _scheduleBusyText;
            }

            if (_scheduleStatus is not { } status)
            {
                return string.Empty;
            }

            return SettingsPageRules.DescribeSchedule(status, ExpectedDefinition()) switch
            {
                ScheduleDisplay.Registered => status.NextRun is { } next
                    ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_Status_Registered"), Formatters.DateTime(next))
                    : Strings.Get("Schedule_Status_RegisteredNoNext"),
                ScheduleDisplay.RegisteredDiffers => Strings.Get(SettingsPageRules.ScheduleDiffersKey(CanRun)),
                ScheduleDisplay.NotRegistered => Strings.Get("Schedule_Status_NotRegistered"),
                ScheduleDisplay.Unavailable => string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_Status_Unavailable"), _services.Paths.LogDir),
            };
        }
    }

    /// <summary>「毎日の予約を登録する」を押せるか (実行を止める問題が無く、予約の操作中でない)。</summary>
    public bool CanRegister => CanRun && !_isScheduleBusy;

    /// <summary>「予約を解除」を押せるか (未登録と分かっているときと操作中は押せない)。</summary>
    public bool CanUnregister => !_isScheduleBusy && _scheduleStatus is { Kind: not TaskStatusKind.NotRegistered };

    /// <summary>「毎日の予約を登録する」の横に出す、押せない理由。</summary>
    public string RegisterBlockedText => CanRun
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_BlockedReason"), RunBlockedReason);

    // ---- 部品の表示・非表示 ----

    /// <summary>対象の一覧が画面に出た (SourceList の Loaded)。既知フォルダーを 1 回だけ読み、概算サイズを数え始める。</summary>
    public void ActivateSources()
    {
        _sourcesActivations++;
        if (!_knownFoldersRequested)
        {
            _knownFoldersRequested = true;
            _ = LoadKnownFoldersAsync();
        }

        foreach (var item in Sources)
        {
            item.StartEstimate(_estimateSlots, _services.Log);
        }
    }

    /// <summary>
    /// 対象の一覧が画面から消えた (SourceList の Unloaded)。数えている概算サイズを取り消す。ページの切り替えでは
    /// 新しいページの Loaded が古いページの Unloaded より先に来ることがあるので、数で釣り合いを取る。
    /// </summary>
    public void DeactivateSources()
    {
        _sourcesActivations = Math.Max(0, _sourcesActivations - 1);
        if (_sourcesActivations > 0)
        {
            return;
        }

        foreach (var item in Sources)
        {
            item.CancelEstimate();
        }
    }

    // ---- 保存先の選択 ----

    /// <summary>
    /// 「保存先を選ぶ」。フォルダー選択 → 置き場の重なりを断る → <see cref="DestinationSetup.Inspect"/> の結果で分岐
    /// (目印あり = 確認して採用、空 = ここに目印を作る、中身あり = 確認して中に「TND Backup」を作る、それ以外 = 案内)。
    /// </summary>
    public async Task PickDestinationAsync()
    {
        if (_isDestinationBusy)
        {
            return;
        }

        DestinationMessage.Clear();
        IsDestinationBusy = true;
        try
        {
            var path = await PickFolderAsync(DestinationMessage);
            if (path is not null)
            {
                await ChooseDestinationAsync(path);
            }
        }
        finally
        {
            IsDestinationBusy = false;
        }
    }

    private async Task ChooseDestinationAsync(string path)
    {
        var machine = Environment.MachineName;
        var version = AppServices.Version;

        // 中身のあるフォルダーの中に「TND Backup」が既に在れば、そのフォルダーで同じ判定をやり直す
        // (毎回、利用者の確認を挟むので、確認なしに深く潜ることはない)。
        // 目印を作る直前に別の誰かが目印を作っていた (MarkerExistsException) ときも、1 回だけ判定をやり直す。
        var markerRetries = 0;
        while (true)
        {
            switch (SettingsPageRules.CheckDestinationPath(_services.Paths.DataRoot, path))
            {
                case DestinationPathCheck.OverlapsDataRoot:
                    DestinationMessage.Show(StatusLevel.Warning,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_OverlapsDataRoot"), _services.Paths.DataRoot));
                    return;
                case DestinationPathCheck.InvalidPath:
                    DestinationMessage.Show(StatusLevel.Warning,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_InvalidPath"), path));
                    return;
                case DestinationPathCheck.Ok:
                    break;
            }

            DestinationInspected inspected;
            try
            {
                var target = path;
                inspected = await Task.Run(() => DestinationSetup.Inspect(target, machine));
            }
            catch (ArgumentException ex)
            {
                _services.Log.Warn(Module, $"保存先の候補を確かめられませんでした: {path}: {ex.Message}");
                DestinationMessage.Show(StatusLevel.Warning,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_InvalidPath"), path));
                return;
            }

            switch (SettingsPageRules.ForInspection(inspected.Kind))
            {
                case DestinationAction.ConfirmAdopt:
                {
                    if (inspected.Marker is not { } marker)
                    {
                        ShowUnreachable(path);
                        return;
                    }

                    var message = string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_AdoptMessage"), path);
                    if (inspected.HasThisMachine)
                    {
                        message += Environment.NewLine + Environment.NewLine + Strings.Get("Destination_AdoptThisMachine");
                    }

                    if (!Confirmed(await _ui.ConfirmAsync(Strings.Get("Destination_AdoptTitle"), message,
                            Strings.Get("Destination_AdoptPrimary"), Strings.Get("Dialog_Cancel"))))
                    {
                        return;
                    }

                    await SaveDestinationAsync(DestinationSetup.Adopt(path, marker),
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_Adopted"), path));
                    return;
                }

                case DestinationAction.CreateHere:
                {
                    var target = path;
                    DestinationSettings? created;
                    try
                    {
                        created = await CreateDestinationAsync(() => DestinationSetup.CreateHere(target, machine, version), target);
                    }
                    catch (MarkerExistsException ex) when (markerRetries++ == 0)
                    {
                        // 確かめた後に目印が作られていた (別の PC が同時に用意したなど)。上書きせず、判定をやり直して
                        // 「以前使った保存先です」の確認に流す (やり直しは 1 回だけ。続けば下の catch で失敗として案内する)。
                        _services.Log.Info(Module, $"保存先を用意する間に目印が作られていたため、判定をやり直します: {ex.MarkerPath}");
                        continue;
                    }
                    catch (MarkerExistsException ex)
                    {
                        ShowCreateFailed(target, ex);
                        return;
                    }

                    if (created is not null)
                    {
                        await SaveDestinationAsync(created,
                            string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_Created"), created.Path));
                    }

                    return;
                }

                case DestinationAction.ConfirmSubfolder:
                {
                    var parent = path;
                    var sub = System.IO.Path.Combine(parent, DestinationSetup.SubfolderName);
                    var message = string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_SubfolderMessage"), parent, sub);
                    if (!Confirmed(await _ui.ConfirmAsync(Strings.Get("Destination_SubfolderTitle"), message,
                            Strings.Get("Dialog_Ok"), Strings.Get("Dialog_Cancel"))))
                    {
                        return;
                    }

                    bool exists;
                    try
                    {
                        exists = await Task.Run(() => FolderEntryExists(sub));
                    }
                    catch (Exception ex)
                    {
                        _services.Log.Warn(Module, $"保存先の候補を確かめられませんでした: {sub}: {ex.GetType().Name}: {ex.Message}");
                        ShowUnreachable(sub);
                        return;
                    }

                    if (exists)
                    {
                        path = sub; // 既に在る。空でない・目印があるなどは、同じ判定に通す
                        continue;
                    }

                    DestinationSettings? created;
                    try
                    {
                        created = await CreateDestinationAsync(() => DestinationSetup.CreateSubfolder(parent, machine, version), sub);
                    }
                    catch (MarkerExistsException ex) when (markerRetries++ == 0)
                    {
                        // 中の「TND Backup」に目印が先に作られていた。そのフォルダーで判定をやり直す (上と同じく 1 回だけ)。
                        _services.Log.Info(Module, $"保存先を用意する間に目印が作られていたため、判定をやり直します: {ex.MarkerPath}");
                        path = sub;
                        continue;
                    }
                    catch (MarkerExistsException ex)
                    {
                        ShowCreateFailed(sub, ex);
                        return;
                    }

                    if (created is not null)
                    {
                        await SaveDestinationAsync(created,
                            string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_Created"), created.Path));
                    }

                    return;
                }

                case DestinationAction.RefuseUnreachable:
                    ShowUnreachable(path);
                    return;

                case DestinationAction.RefuseNotAFolder:
                    DestinationMessage.Show(StatusLevel.Warning,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_NotAFolder"), path));
                    return;

                case DestinationAction.RefuseMarkerCorrupt:
                    DestinationMessage.Show(StatusLevel.Warning, Strings.Get("Destination_MarkerCorrupt"));
                    return;
            }

            return;
        }
    }

    /// <summary>
    /// 確認のダイアログの答え。主ボタンのときだけ true。出せなかったとき (Failed) は保存先の欄に案内を出す
    /// (「やめる」と区別できずに無反応に見えないため。理由は UiHost がログに書いた)。
    /// </summary>
    private bool Confirmed(DialogChoice choice)
    {
        if (choice == DialogChoice.Failed)
        {
            DestinationMessage.Show(StatusLevel.Warning,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Settings_DialogFailed"), _services.Paths.LogDir));
        }

        return choice == DialogChoice.Primary;
    }

    private void ShowUnreachable(string path)
        => DestinationMessage.Show(StatusLevel.Warning,
            string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_Unreachable"), path));

    /// <summary>
    /// path が在るか。「無い」と言われた (FileNotFound / DirectoryNotFound) ときだけ false。
    /// それ以外 (権限・切断など) は例外のまま上に出す (見に行けなかったものを「無い」と読まない)。
    /// </summary>
    private static bool FolderEntryExists(string path)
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
    }

    /// <summary>
    /// 目印を作る (バックグラウンド)。失敗したらログと案内を出して null。目印が先に作られていた (<see cref="MarkerExistsException"/>)
    /// ときだけは投げ直す (呼び出し側が判定をやり直し、「以前使った保存先です」の確認に流す)。
    /// </summary>
    private async Task<DestinationSettings?> CreateDestinationAsync(Func<DestinationSettings> create, string target)
    {
        try
        {
            return await Task.Run(create);
        }
        catch (Exception ex) when (ex is not MarkerExistsException)
        {
            // 書き込めない、切断されたなど。目印は上書きしない。
            ShowCreateFailed(target, ex);
            return null;
        }
    }

    /// <summary>保存先を用意できなかった: ログに理由を書き、固定文で案内する。</summary>
    private void ShowCreateFailed(string target, Exception ex)
    {
        _services.Log.Error(Module, $"保存先を用意できませんでした: {target}", ex);
        DestinationMessage.Show(StatusLevel.Error,
            string.Format(CultureInfo.CurrentCulture, Strings.Get("Destination_CreateFailed"), _services.Paths.LogDir));
    }

    private async Task SaveDestinationAsync(DestinationSettings destination, string successText)
    {
        if (await ApplyAsync(s => s with { Destination = destination }, DestinationMessage))
        {
            _services.Log.Info(Module, $"保存先を設定しました: {destination.Path}");
            DestinationMessage.Show(StatusLevel.Success, successText);
        }
    }

    // ---- 対象の追加・削除・変更 ----

    /// <summary>同じフォルダーを指す対象があるか (既知フォルダーのチェックの表示)。</summary>
    internal bool HasSourceAt(string path) => (Current.Sources ?? []).Any(x => x is not null && SettingsPageRules.SamePath(x.Path, path));

    /// <param name="settled">保存が終わったとき (画面を合わせ直す直前) に呼ぶ (チェックの要求を消す)。</param>
    internal async Task SetKnownFolderAsync(KnownFolderItemViewModel folder, bool include, Action? settled = null)
    {
        SourcesMessage.Clear();
        if (include)
        {
            // 同じフォルダーが (先に積まれた変更の結果として) 既に在れば、「もう在る」と断らずに何もしない。
            await AddSourcePathAsync(folder.Path, quietIfPresent: true, settled);
        }
        else
        {
            // 外す = その対象を削除 (保存先の複製は残り、状態画面に「対象から外れた複製」として出る)。
            await ApplyAsync(s =>
            {
                var list = (s.Sources ?? []).ToList();
                return list.RemoveAll(x => x is not null && SettingsPageRules.SamePath(x.Path, folder.Path)) == 0
                    ? null
                    : s with { Sources = list };
            }, SourcesMessage, settled);
        }
    }

    /// <summary>「フォルダーを追加」。</summary>
    public async Task AddSourceAsync()
    {
        SourcesMessage.Clear();
        var path = await PickFolderAsync(SourcesMessage);
        if (path is not null)
        {
            await AddSourcePathAsync(path, quietIfPresent: false);
        }
    }

    /// <summary>
    /// 対象を加える。加えられるかは保存の順番の中 (gate の中) で、その時点の Current に対して判断する
    /// (先に積まれた変更がまだ保存待ちでも、その結果に対して判断する)。断ったら理由を案内し、チェックは正の値に戻る。
    /// </summary>
    /// <param name="quietIfPresent">同じフォルダーの対象が既にあれば、断らずに何もしない (既知フォルダーのチェック)。</param>
    private async Task AddSourcePathAsync(string path, bool quietIfPresent, Action? settled = null)
    {
        SettingsProblemKind? refused = null;
        var added = false;
        var ok = await ApplyAsync(s =>
        {
            if (quietIfPresent && (s.Sources ?? []).Any(x => x is not null && SettingsPageRules.SamePath(x.Path, path)))
            {
                return null;
            }

            if (!SettingsEditor.CanAddPath(s, path, out var reason))
            {
                refused = reason ?? SettingsProblemKind.InvalidSourcePath;
                return null;
            }

            added = true;
            return s with { Sources = [.. s.Sources ?? [], SettingsEditor.NewSource(path, s)] };
        }, SourcesMessage, settled);

        if (refused is { } kind)
        {
            SourcesMessage.Show(StatusLevel.Warning, Strings.Get(SettingsPageRules.AddRefusalKey(kind)));
        }
        else if (ok && added)
        {
            _services.Log.Info(Module, $"対象を加えました: {path}");
        }
    }

    internal async Task RemoveSourceAsync(SourceItemViewModel item)
    {
        SourcesMessage.Clear();
        var path = item.Path;
        if (await ApplyAsync(s =>
            {
                var list = (s.Sources ?? []).ToList();
                var i = IndexOf(list, item);
                if (i < 0)
                {
                    return null;
                }

                list.RemoveAt(i);
                return s with { Sources = list };
            }, SourcesMessage))
        {
            _services.Log.Info(Module, $"対象から外しました (保存先の複製は残します): {path}");
        }
    }

    /// <param name="settled">保存が終わったとき (画面を合わせ直す直前) に呼ぶ (トグルの要求を消す)。</param>
    internal Task SetSourceEnabledAsync(SourceItemViewModel item, bool enabled, Action? settled = null)
        => UpdateSourceAsync(item, x => x.Enabled == enabled ? null : x with { Enabled = enabled }, settled);

    /// <param name="settled">保存が終わったとき (画面を合わせ直す直前) に呼ぶ (入力欄を合わせ直す印を立てる)。</param>
    internal async Task SetExcludeNamesAsync(SourceItemViewModel item, string? text, Action? settled = null)
    {
        var names = SettingsPageRules.ParseExcludeNames(text, out var invalid);
        if (invalid.Count > 0)
        {
            SourcesMessage.Show(StatusLevel.Warning,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Sources_ExcludeNamesInvalid"), string.Join(", ", invalid)));
        }

        await UpdateSourceAsync(item, x => (x.ExcludeDirNames ?? []).SequenceEqual(names, StringComparer.Ordinal)
            ? null
            : x with { ExcludeDirNames = names }, settled);
    }

    internal async Task AddExcludePathAsync(SourceItemViewModel item)
    {
        SourcesMessage.Clear();
        var path = await PickFolderAsync(SourcesMessage);
        if (path is null)
        {
            return;
        }

        if (!SettingsPageRules.IsStrictlyInside(item.Path, path))
        {
            SourcesMessage.Show(StatusLevel.Warning,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Sources_ExcludeOutside"), item.Path));
            return;
        }

        if ((item.Source.ExcludePaths ?? []).Any(p => SettingsPageRules.SamePath(p, path)))
        {
            SourcesMessage.Show(StatusLevel.Normal, Strings.Get("Sources_ExcludeDuplicate"));
            return;
        }

        await UpdateSourceAsync(item, x => (x.ExcludePaths ?? []).Any(p => SettingsPageRules.SamePath(p, path))
            ? null
            : x with { ExcludePaths = [.. x.ExcludePaths ?? [], path] });
    }

    internal Task RemoveExcludePathAsync(SourceItemViewModel item, string path)
        => UpdateSourceAsync(item, x =>
        {
            var list = (x.ExcludePaths ?? []).ToList();
            return list.Remove(path) ? x with { ExcludePaths = list } : null;
        });

    private Task<bool> UpdateSourceAsync(SourceItemViewModel item, Func<SourceSettings, SourceSettings?> change, Action? settled = null)
        => ApplyAsync(s =>
        {
            var list = (s.Sources ?? []).ToList();
            var i = IndexOf(list, item);
            if (i < 0 || change(list[i]) is not { } updated)
            {
                return null;
            }

            list[i] = updated;
            return s with { Sources = list };
        }, SourcesMessage, settled);

    /// <summary>行が写している対象の位置。同じ参照を優先し、無ければ同じ id (先に別の変更が保存されて参照が変わった場合)。</summary>
    private static int IndexOf(IReadOnlyList<SourceSettings> sources, SourceItemViewModel item)
    {
        for (var i = 0; i < sources.Count; i++)
        {
            if (ReferenceEquals(sources[i], item.Source))
            {
                return i;
            }
        }

        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is not null && sources[i].Id == item.Id)
            {
                return i;
            }
        }

        return -1;
    }

    private async Task LoadKnownFoldersAsync()
    {
        IReadOnlyList<KnownFolder> folders;
        try
        {
            folders = await Task.Run(() => TNDBackup.Core.Sources.KnownFolders.Resolve());
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"既知のフォルダーを読めませんでした: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        foreach (var folder in folders)
        {
            KnownFolders.Add(new KnownFolderItemViewModel(this, folder, LabelFor(folder.Kind)));
        }
    }

    private static string LabelFor(KnownFolderKind kind) => kind switch
    {
        KnownFolderKind.Documents => Strings.Get("KnownFolder_Documents"),
        KnownFolderKind.Desktop => Strings.Get("KnownFolder_Desktop"),
        KnownFolderKind.Pictures => Strings.Get("KnownFolder_Pictures"),
        KnownFolderKind.Videos => Strings.Get("KnownFolder_Videos"),
        KnownFolderKind.Music => Strings.Get("KnownFolder_Music"),
        KnownFolderKind.Downloads => Strings.Get("KnownFolder_Downloads"),
        KnownFolderKind.Contacts => Strings.Get("KnownFolder_Contacts"),
        KnownFolderKind.Favorites => Strings.Get("KnownFolder_Favorites"),
    };

    // ---- 保持・通知・配色 ----

    private void RequestInt(string name, double value, int min, int max, Func<BackupSettings, int> read,
                            Func<BackupSettings, int, BackupSettings> write)
    {
        if (double.IsNaN(value))
        {
            _ = ApplyAsync(_ => null, GeneralMessage); // 空欄にはできない。正の値に戻す
            return;
        }

        var v = (int)Math.Clamp(Math.Round(value), min, max);
        if (v != value && v == Shown(name, (double)read(Current)))
        {
            _ = ApplyAsync(_ => null, GeneralMessage); // 範囲の外を書かれたが、丸めると今の値。入力欄を正の値に戻す
            return;
        }

        Request(name, (double)v, (double)read(Current),
            settled => ApplyAsync(s => read(s) == v ? null : write(s, v), GeneralMessage, settled));
    }

    private async Task SetThemeAsync(string theme, Action settled)
    {
        if (await ApplyAsync(s => s.Theme == theme ? null : s with { Theme = theme }, GeneralMessage, settled))
        {
            _services.Theme.Apply(Current.Theme);
        }
    }

    private static NotificationSettings NotificationsOf(BackupSettings s) => s.Notifications ?? BackupSettings.Default.Notifications;

    private static ScheduleSettings ScheduleOf(BackupSettings s) => s.Schedule ?? BackupSettings.Default.Schedule;

    // ---- 予約 ----

    /// <summary>予約に登録する内容 (今の設定の時刻とログオン時。時刻は Clamp と同じ規則で読む)。</summary>
    private TaskDefinition ExpectedDefinition()
        => SettingsPageRules.BuildTaskDefinition(Environment.ProcessPath ?? string.Empty, SettingsStore.Clamp(Current).Schedule);

    /// <summary>
    /// 予約の状態を読み直す (SchedulePanel の Loaded と、操作の失敗のあと)。Unavailable の生の理由は画面に出さない
    /// (ログには Core の Query が書く。ここでは重ねて書かない)。
    /// </summary>
    public async Task<ScheduledTaskStatus?> RefreshScheduleAsync()
        => await RunSchedulerAsync(Strings.Get("Schedule_Checking"), _scheduler.Query);

    /// <summary>「毎日の予約を登録する」。読み戻しが一致したとき (Register が返ったとき) だけ「登録しました」と出す。</summary>
    public Task RegisterAsync() => Track(RegisterCoreAsync(automatic: false));

    private async Task RegisterCoreAsync(bool automatic)
    {
        ScheduleMessage.Clear();
        if (!automatic && !CanRun)
        {
            return;
        }

        if (Environment.ProcessPath is not { Length: > 0 } exePath)
        {
            _services.Log.Error(Module, "実行ファイルのパスが分からないため、予約を登録できません。");
            ScheduleMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_OperationFailedGeneric"), _services.Paths.LogDir));
            return;
        }

        var definition = SettingsPageRules.BuildTaskDefinition(exePath, SettingsStore.Clamp(Current).Schedule);
        try
        {
            await RunSchedulerAsync(Strings.Get("Schedule_Registering"), () => _scheduler.Register(definition));
            var time = Formatters.TimeOfDay(definition.DailyAt);
            ScheduleMessage.Show(StatusLevel.Success, automatic
                ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_ReRegistered"), time)
                : string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_Registered"), time));
        }
        catch (TaskSchedulerException ex)
        {
            // 文は Core が決めた利用者向けの 1 行 (登録できなかった / 読み戻しが一致しない)。詳細はログ。
            ScheduleMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_OperationFailed"), ex.Message, _services.Paths.LogDir));
            await RefreshScheduleAsync();
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, "予約を登録できませんでした。", ex);
            ScheduleMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_OperationFailedGeneric"), _services.Paths.LogDir));
            await RefreshScheduleAsync();
        }
    }

    /// <summary>「予約を解除」。読み戻して無いと分かったときだけ「解除しました」と出す。</summary>
    public Task UnregisterAsync() => Track(UnregisterCoreAsync());

    private async Task UnregisterCoreAsync()
    {
        ScheduleMessage.Clear();
        try
        {
            var status = await RunSchedulerAsync(Strings.Get("Schedule_Unregistering"), _scheduler.Unregister);
            if (status.Kind == TaskStatusKind.NotRegistered)
            {
                ScheduleMessage.Show(StatusLevel.Success, Strings.Get("Schedule_Unregistered"));
            }
            else
            {
                ScheduleMessage.Show(StatusLevel.Warning,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_UnregisterUnconfirmed"), _services.Paths.LogDir));
            }
        }
        catch (TaskSchedulerException ex)
        {
            ScheduleMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_OperationFailed"), ex.Message, _services.Paths.LogDir));
            await RefreshScheduleAsync();
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, "予約を解除できませんでした。", ex);
            ScheduleMessage.Show(StatusLevel.Error,
                string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_OperationFailedGeneric"), _services.Paths.LogDir));
            await RefreshScheduleAsync();
        }
    }

    /// <summary>実行時刻・ログオン時を変えたとき: 保存できて、予約が登録済みで内容が今の設定と違えば登録し直す。</summary>
    /// <param name="settled">保存が終わったとき (画面を合わせ直す直前) に呼ぶ (<see cref="Request{T}"/> の要求を消す)。</param>
    private Task SetScheduleAsync(Func<ScheduleSettings, ScheduleSettings?> change, Action? settled = null)
        => Track(SetScheduleCoreAsync(change, settled));

    private async Task SetScheduleCoreAsync(Func<ScheduleSettings, ScheduleSettings?> change, Action? settled)
    {
        // 「変わったか」は保存の順番の中 (gate の中) の Current で比べる (先に積まれた変更の保存待ちに左右されない)。
        var changed = false;
        if (!await ApplyAsync(s =>
            {
                var before = ScheduleOf(s);
                if (change(before) is not { } next || Equals(next, before))
                {
                    return null;
                }

                changed = true;
                return s with { Schedule = next };
            }, ScheduleMessage, settled))
        {
            return;
        }

        if (!changed)
        {
            return; // 変わっていない
        }

        var status = await RefreshScheduleAsync();
        switch (status?.Kind)
        {
            case TaskStatusKind.Registered when SettingsPageRules.DescribeSchedule(status, ExpectedDefinition()) != ScheduleDisplay.Registered:
                await RegisterCoreAsync(automatic: true);
                break;
            case TaskStatusKind.Unavailable:
                ScheduleMessage.Show(StatusLevel.Warning,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Schedule_ReRegisterSkipped"), _services.Paths.LogDir));
                break;
        }
    }

    /// <summary>予約の操作を 1 つずつ、バックグラウンドで行う (COM の呼び出しは同期で時間がかかることがある)。</summary>
    private async Task<ScheduledTaskStatus> RunSchedulerAsync(string busyText, Func<ScheduledTaskStatus> operation)
    {
        await _scheduleGate.WaitAsync();
        try
        {
            SetScheduleBusy(true, busyText);
            var status = await Task.Run(operation);
            _scheduleStatus = status;
            return status;
        }
        finally
        {
            SetScheduleBusy(false, string.Empty);
            _scheduleGate.Release();
        }
    }

    private void SetScheduleBusy(bool busy, string text)
    {
        _isScheduleBusy = busy;
        _scheduleBusyText = text;
        OnPropertyChanged(nameof(IsScheduleBusy));
        OnPropertyChanged(nameof(ScheduleStatusText));
        OnPropertyChanged(nameof(CanRegister));
        OnPropertyChanged(nameof(CanUnregister));
    }

    // ---- 選択と保存の共通部分 ----

    /// <summary>
    /// フォルダーを選ばせる。やめた・選べないフォルダー・選択できなかったときは null (後の 2 つは案内を出す。失敗の理由は UiHost がログに書く)。
    /// 選択の画面を開いている間は <see cref="IsPickingFolder"/> を立て、二度押しで 2 つ目の画面を開かない (null を返す)。
    /// </summary>
    private async Task<string?> PickFolderAsync(InfoMessage area)
    {
        if (_isPickingFolder)
        {
            return null;
        }

        IsPickingFolder = true;
        PickOutcome outcome;
        try
        {
            outcome = await _ui.PickFolderAsync();
        }
        finally
        {
            IsPickingFolder = false;
        }

        switch (outcome.Kind)
        {
            case PickOutcomeKind.Picked:
                return outcome.Path;
            case PickOutcomeKind.Cancelled:
                return null;
            case PickOutcomeKind.NoPath:
                area.Show(StatusLevel.Warning, Strings.Get("Picker_NoPath"));
                return null;
            case PickOutcomeKind.Failed:
                area.Show(StatusLevel.Error, string.Format(CultureInfo.CurrentCulture, Strings.Get("Picker_Failed"), _services.Paths.LogDir));
                return null;
        }

        return null;
    }

    /// <summary>フォルダーの選択の画面を開いている (「フォルダーを追加」と除外の「選ぶ」を押せない)。</summary>
    public bool IsPickingFolder
    {
        get => _isPickingFolder;
        private set
        {
            if (SetProperty(ref _isPickingFolder, value))
            {
                OnPropertyChanged(nameof(CanPickFolder));
            }
        }
    }

    /// <summary>「フォルダーを追加」を押せる (フォルダーの選択の画面を開いていない)。</summary>
    public bool CanPickFolder => !_isPickingFolder;

    /// <summary>
    /// 変更 1 回分。change が null を返したら変更なし (保存しない)。<c>Clamp(next)</c> を保存し、保存できたときだけ
    /// <see cref="Current"/> を next にする。成功・変更なしで true、保存できなければ area に案内を出して false。
    /// どの場合も最後に画面を <see cref="Current"/> の値に合わせ直す (失敗したトグルや入力はここで元に戻る)。
    /// </summary>
    /// <param name="settled">保存が終わったとき (成功・失敗・変更なしのどれでも)、画面を合わせ直す直前に呼ぶ。</param>
    private Task<bool> ApplyAsync(Func<BackupSettings, BackupSettings?> change, InfoMessage area, Action? settled = null)
        => Track(ApplyCoreAsync(change, area, settled));

    private async Task<bool> ApplyCoreAsync(Func<BackupSettings, BackupSettings?> change, InfoMessage area, Action? settled)
    {
        // 呼び出し元のバインディング (TwoWay の書き込み) が終わってから画面を合わせ直すため、いったん戻る。
        await Task.Yield();
        await _saveGate.WaitAsync();
        try
        {
            var previous = Current;
            var next = change(previous);
            if (next is null || next.Equals(previous))
            {
                return true;
            }

            var settingsPath = _services.Paths.SettingsPath;

            // 読み込めなかった設定ファイルを、最初の保存の前に 1 回だけ残す。残せたあとで保存に失敗しても、次の保存で
            // 同じファイルを写し直さない (同じ秒だと overwrite:false で「残せない」と誤って案内するため)。
            if (_preserveBrokenFile && !_brokenCopyDone)
            {
                try
                {
                    _brokenCopyPath = await Task.Run(() => PreserveBrokenSettings(settingsPath));
                    _brokenCopyDone = true;
                }
                catch (BrokenSettingsNotPreservedException ex)
                {
                    _services.Log.Error(Module, "読み込めなかった設定ファイルを残せないため、変更を保存しませんでした。", ex.InnerException);
                    area.Show(StatusLevel.Error,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Settings_BrokenCopyFailed"), _services.Paths.LogDir));
                    _saveFailures++;
                    return false;
                }
            }

            try
            {
                await Task.Run(() => SettingsStore.Save(settingsPath, SettingsStore.Clamp(next)));
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, "設定を保存できませんでした。", ex);
                area.Show(StatusLevel.Error,
                    string.Format(CultureInfo.CurrentCulture, Strings.Get("Settings_SaveFailed"), _services.Paths.LogDir));
                _saveFailures++;
                return false;
            }

            Current = next;
            _services.ReplaceSettings(next);
            if (_preserveBrokenFile)
            {
                _preserveBrokenFile = false;
                if (_brokenCopyPath is { } preservedTo)
                {
                    _services.Log.Info(Module, $"読み込めなかった設定ファイルを残しました: {preservedTo}");
                    NoticeMessage.Show(StatusLevel.Normal,
                        string.Format(CultureInfo.CurrentCulture, Strings.Get("Settings_BrokenPreserved"), preservedTo));
                }
            }

            return true;
        }
        finally
        {
            _saveGate.Release();
            settled?.Invoke();
            Refresh();
        }
    }

    // ---- 保留中の保存・予約の操作 (ウインドウを閉じるとき) ----

    /// <summary>進行中の保存と予約の操作を数える (終わったものは外す)。UI スレッドから使う。</summary>
    private T Track<T>(T task) where T : Task
    {
        if (task.IsCompleted)
        {
            return task;
        }

        _pending.Add(task);
        _ = task.ContinueWith(t => _pending.Remove(t), CancellationToken.None, TaskContinuationOptions.None,
            TaskScheduler.FromCurrentSynchronizationContext());
        return task;
    }

    /// <summary>
    /// ウインドウを閉じようとしたとき。保存・予約の操作が残っていれば、それが終わってから close を呼ぶ (上限 <see cref="CloseWaitLimit"/>。
    /// 超えたらログに Warn を書き、timedOut を呼んでから close を呼ぶ。timedOut を受けた側は以後この待ちを見ない:
    /// 見ると、終わらない操作のために待ちを始め直して永久に閉じないため)。待っている間に保存に失敗したら、閉じずに saveFailed を呼ぶ
    /// (各欄の案内を見せる。もう一度閉じれば、そのときは閉じる)。閉じるのを待たせたら true。
    /// </summary>
    public bool DeferCloseWhilePending(Action close, Action saveFailed, Action timedOut)
    {
        if (_pending.Count == 0)
        {
            return false;
        }

        if (!_isWaitingForClose)
        {
            _isWaitingForClose = true;
            _ = WaitPendingThenCloseAsync(close, saveFailed, timedOut);
        }

        return true;
    }

    private async Task WaitPendingThenCloseAsync(Action close, Action saveFailed, Action timedOutCallback)
    {
        var failuresBefore = _saveFailures;
        _services.Log.Info(Module, $"保存・予約の操作が {_pending.Count} 件残っているため、終わってから閉じます。");
        var deadline = DateTime.UtcNow + CloseWaitLimit;
        var timedOut = false;
        while (_pending.Count > 0)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                timedOut = true;
                break;
            }

            var all = Task.WhenAll(_pending.ToArray());
            if (await Task.WhenAny(all, Task.Delay(remaining)) != all)
            {
                timedOut = true;
                break;
            }

            // 終わった操作の後片付け (_pending から外す継続) を先に回す。
            await Task.Yield();
        }

        _isWaitingForClose = false;
        if (timedOut)
        {
            _services.Log.Warn(Module, $"保存・予約の操作が {CloseWaitLimit.TotalSeconds:0} 秒で終わらないため、待たずに閉じます (残り {_pending.Count} 件)。");
            timedOutCallback();
            close();
            return;
        }

        if (_saveFailures != failuresBefore)
        {
            _services.Log.Warn(Module, "閉じる前の保存に失敗したため、ウインドウを閉じずに残しました。");
            NoticeMessage.Show(StatusLevel.Error, Strings.Get("Settings_CloseSaveFailed"));
            saveFailed();
            return;
        }

        close();
    }

    /// <summary>
    /// 読み込めなかった設定ファイルを同じフォルダーに写して残す (バックグラウンド)。元が「無い」と言われたら残すものが無いので null。
    /// 写せない・写した先を確かめられないときは <see cref="BrokenSettingsNotPreservedException"/> (保存しない)。
    /// </summary>
    private static string? PreserveBrokenSettings(string settingsPath)
    {
        var copy = SettingsPageRules.BrokenSettingsCopyPath(settingsPath, DateTime.Now);
        try
        {
            File.Copy(settingsPath, copy, overwrite: false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e)
        {
            throw new BrokenSettingsNotPreservedException(e);
        }

        try
        {
            File.GetAttributes(copy); // 写した先が在ることを確かめてから「残しました」と言う
        }
        catch (Exception e)
        {
            throw new BrokenSettingsNotPreservedException(e);
        }

        return copy;
    }

    /// <summary>画面を <see cref="Current"/> に合わせ直す (検証、行、チェック、ページの項目)。</summary>
    private void Refresh()
    {
        _problems = SettingsEditor.Validate(Current, _services.Paths.DataRoot);
        SyncSources();
        foreach (var folder in KnownFolders)
        {
            folder.Refresh();
        }

        // ページに直接置く項目はすべて知らせ直す (値が同じなら画面は変わらない。打っている途中の文を持つ入力欄はここに無い)。
        OnPropertyChanged(string.Empty);
    }

    /// <summary>対象の行を Current に合わせる。同じ id の行は使い回す (概算サイズと開いている欄を保つ)。</summary>
    private void SyncSources()
    {
        var pool = Sources.ToList();
        var target = new List<SourceItemViewModel>();
        foreach (var source in (Current.Sources ?? []).Where(x => x is not null))
        {
            var i = pool.FindIndex(x => x.Id == source.Id);
            SourceItemViewModel item;
            if (i >= 0)
            {
                item = pool[i];
                pool.RemoveAt(i);
            }
            else
            {
                item = new SourceItemViewModel(this, source);
            }

            item.Update(source, _problems.Where(p => p.SourceId == source.Id).ToList());
            target.Add(item);
        }

        foreach (var gone in pool)
        {
            gone.CancelEstimate();
            Sources.Remove(gone);
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < Sources.Count && ReferenceEquals(Sources[i], target[i]))
            {
                continue;
            }

            var j = Sources.IndexOf(target[i]);
            if (j >= 0)
            {
                Sources.Move(j, i);
            }
            else
            {
                Sources.Insert(i, target[i]);
            }
        }

        while (Sources.Count > target.Count)
        {
            Sources.RemoveAt(Sources.Count - 1);
        }

        if (_sourcesActivations > 0)
        {
            foreach (var item in Sources)
            {
                item.StartEstimate(_estimateSlots, _services.Log);
            }
        }
    }

    /// <summary>壊れていた設定ファイルを残せなかった (保存を止める)。</summary>
    private sealed class BrokenSettingsNotPreservedException(Exception inner)
        : Exception("読み込めなかった設定ファイルを残せませんでした。", inner);
}
