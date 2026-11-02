using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 対象 1 件の行。値の正は <see cref="SettingsViewModel.Current"/> の <see cref="SourceSettings"/> で、この行は写しを持つだけ。
/// 画面からの変更 (有効のトグル・除外) は持ち主に頼んで保存してもらい、保存できたかどうかにかかわらず
/// <see cref="Update"/> で正の値に戻される (保存に失敗したらトグルも元に戻る)。
/// 概算サイズはバックグラウンドで数え、行が消えたとき・画面が閉じたときに取り消す。UI スレッドから使う。
/// </summary>
public sealed class SourceItemViewModel : ObservableObject
{
    private const string Module = "settings";

    /// <summary>概算サイズの時間予算 (設計書 §6.1。数え切れなければ「X 以上」)。</summary>
    private static readonly TimeSpan EstimateBudget = TimeSpan.FromSeconds(60);

    private readonly SettingsViewModel _owner;
    private SourceSettings _source;

    private string _sizeText = string.Empty;
    private string _blockingText = string.Empty;
    private string _warningText = string.Empty;

    // 画面から変更を頼んだ印。保存が失敗して値が変わらなくても、Update でトグル・入力欄を正の値に戻すために使う。
    private bool _enabledRequested;
    private bool _namesRequested;

    // 有効のトグルで最後に要求した値 (保存待ち) と、その要求の番号。
    private bool? _pendingEnabled;
    private int _enabledTicket;

    // 除外するフォルダー名の要求の番号 (最後の要求の保存が終わったときだけ、入力欄を正の値に合わせ直す印を立てる)。
    private int _namesTicket;

    // 概算サイズ。_estimatedKey は数え終わった条件 (パスと除外名)。条件が変わったら数え直す。
    private CancellationTokenSource? _estimateCts;
    private string? _runningKey;
    private string? _estimatedKey;

    internal SourceItemViewModel(SettingsViewModel owner, SourceSettings source)
    {
        _owner = owner;
        _source = source;
        SyncExcludePaths();
    }

    public Guid Id => _source.Id;

    /// <summary>今この行が写している設定 (Current の中の同じ参照)。</summary>
    internal SourceSettings Source => _source;

    /// <summary>保存先の中のフォルダー名にもなる表示名 (画面では編集しない)。</summary>
    public string DisplayName => _source.DisplayName;

    public string Path => _source.Path;

    /// <summary>
    /// 有効のトグル。書くと持ち主が保存し、その結果で <see cref="Update"/> が戻す。重ねの判断は保存済みの値ではなく、
    /// 最後に要求した値と比べる (速い二度押しの後の操作を失わず、バインディングの書き戻しは積まない。SettingsViewModel.Request と同じ)。
    /// </summary>
    public bool IsEnabled
    {
        get => _pendingEnabled ?? _source.Enabled;
        set
        {
            if (value == (_pendingEnabled ?? _source.Enabled))
            {
                return; // 書き戻し、または最後に要求した値と同じ
            }

            var ticket = ++_enabledTicket;
            _pendingEnabled = value;
            _enabledRequested = true;
            _ = _owner.SetSourceEnabledAsync(this, value, settled: () =>
            {
                if (ticket == _enabledTicket)
                {
                    // 最後の要求が終わった: 保存待ちの値を外し、直後の Update (同じ finally の Refresh) で必ず知らせる。
                    // 途中の要求の Update が印を下ろしたあとで最後の保存が失敗すると、Current の参照は変わらないので、
                    // 印を立て直さないとトグルが要求した値のまま残る (保存済みの値と食い違う)。
                    _pendingEnabled = null;
                    _enabledRequested = true;
                }
            });
        }
    }

    /// <summary>除外するフォルダー名 (カンマ区切りの文)。入力欄を離れたときに書かれる。</summary>
    public string ExcludeNamesText
    {
        get => SettingsPageRules.FormatExcludeNames(_source.ExcludeDirNames);
        set
        {
            var ticket = ++_namesTicket;
            _namesRequested = true;
            _ = _owner.SetExcludeNamesAsync(this, value, settled: () =>
            {
                if (ticket == _namesTicket)
                {
                    // 有効のトグルと同じ: 最後の要求の保存が失敗しても、入力欄を保存済みの値に戻す。
                    _namesRequested = true;
                }
            });
        }
    }

    /// <summary>除外するフォルダー (この対象の中のパス)。</summary>
    public ObservableCollection<ExcludePathItemViewModel> ExcludePaths { get; } = [];

    /// <summary>除外の欄の見出し (件数つき)。</summary>
    public string ExcludeHeader
    {
        get
        {
            var count = (_source.ExcludeDirNames?.Count ?? 0) + (_source.ExcludePaths?.Count ?? 0);
            return count == 0
                ? Strings.Get("Sources_ExcludeHeaderNone")
                : string.Format(CultureInfo.CurrentCulture, Strings.Get("Sources_ExcludeHeader"), count);
        }
    }

    /// <summary>概算サイズ (計算中は「計算中」、数え切れなければ「X 以上」、数えられなければその旨)。</summary>
    public string SizeText
    {
        get => _sizeText;
        private set => SetProperty(ref _sizeText, value);
    }

    /// <summary>この対象で実行を止める問題 (無ければ空)。</summary>
    public string BlockingText
    {
        get => _blockingText;
        private set
        {
            if (SetProperty(ref _blockingText, value))
            {
                OnPropertyChanged(nameof(HasBlocking));
            }
        }
    }

    public bool HasBlocking => _blockingText.Length > 0;

    /// <summary>この対象の警告 (入れ子など。実行は止めない。無ければ空)。</summary>
    public string WarningText
    {
        get => _warningText;
        private set
        {
            if (SetProperty(ref _warningText, value))
            {
                OnPropertyChanged(nameof(HasWarning));
            }
        }
    }

    public bool HasWarning => _warningText.Length > 0;

    /// <summary>「対象から外す」(x:Bind のイベント)。複製は保存先に残る。</summary>
    public void Remove() => _ = _owner.RemoveSourceAsync(this);

    /// <summary>「除外するフォルダーを選ぶ」(x:Bind のイベント)。</summary>
    public void AddExcludePath() => _ = _owner.AddExcludePathAsync(this);

    internal void RemoveExcludePath(string path) => _ = _owner.RemoveExcludePathAsync(this, path);

    /// <summary>
    /// 持ち主が Current を確定させたあとに呼ぶ。値が変わったところ (と画面から変更を頼んだところ) だけを知らせる
    /// (別の行の入力欄で打っている途中の文を上書きしないため、行全体を一度に知らせない)。
    /// </summary>
    internal void Update(SourceSettings source, IReadOnlyList<SettingsProblem> problems)
    {
        var changed = !ReferenceEquals(_source, source);
        _source = source;

        if (changed || _enabledRequested)
        {
            _enabledRequested = false;
            OnPropertyChanged(nameof(IsEnabled));
        }

        if (changed || _namesRequested)
        {
            _namesRequested = false;
            OnPropertyChanged(nameof(ExcludeNamesText));
        }

        if (changed)
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(Path));
            OnPropertyChanged(nameof(ExcludeHeader));
            SyncExcludePaths();
        }

        BlockingText = string.Join(Environment.NewLine, problems.Where(p => p.Blocking).Select(p => SettingsViewModel.ProblemText(p.Kind)));
        WarningText = string.Join(Environment.NewLine, problems.Where(p => !p.Blocking).Select(p => SettingsViewModel.ProblemText(p.Kind)));
    }

    /// <summary>
    /// 概算サイズを数え始める。同じ条件で数え終わっている・数えている最中なら何もしない。
    /// 同時に数える数は持ち主の枠 (<paramref name="slots"/>) で絞る (ディスクを取り合わないため)。
    /// </summary>
    internal void StartEstimate(SemaphoreSlim slots, ILogger log)
    {
        var path = _source.Path;
        var names = (_source.ExcludeDirNames ?? []).ToList();
        var key = path + "|" + string.Join("|", names);
        if (key == _estimatedKey || key == _runningKey)
        {
            return;
        }

        _estimateCts?.Cancel();
        var cts = new CancellationTokenSource();
        _estimateCts = cts;
        _runningKey = key;
        _estimatedKey = null;
        SizeText = Strings.Get("Size_Calculating");
        _ = EstimateAsync(path, names, key, cts, slots, log);
    }

    /// <summary>数えている最中なら取り消す (数え終わった値はそのまま残す)。</summary>
    internal void CancelEstimate()
    {
        if (_estimateCts is null)
        {
            return;
        }

        _estimateCts.Cancel();
        _estimateCts = null;
        _runningKey = null;
        if (_estimatedKey is null)
        {
            SizeText = string.Empty;
        }
    }

    private async Task EstimateAsync(string path, IReadOnlyList<string> names, string key, CancellationTokenSource cts, SemaphoreSlim slots, ILogger log)
    {
        try
        {
            await slots.WaitAsync(cts.Token);
            FolderSizeEstimate estimate;
            try
            {
                estimate = await Task.Run(() => FolderSizeEstimator.Estimate(path, names, EstimateBudget, cts.Token), cts.Token);
            }
            finally
            {
                slots.Release();
            }

            if (!ReferenceEquals(_estimateCts, cts))
            {
                return; // 条件が変わって数え直しているか、取り消された
            }

            _estimateCts = null;
            _runningKey = null;
            _estimatedKey = key;
            SizeText = Formatters.SizeEstimate(estimate);
        }
        catch (OperationCanceledException)
        {
            // 行が消えた・画面が閉じた・条件が変わった。表示は取り消した側が決める。
        }
        catch (Exception ex)
        {
            log.Warn(Module, $"サイズを数えられませんでした: {path}: {ex.GetType().Name}: {ex.Message}");
            if (ReferenceEquals(_estimateCts, cts))
            {
                _estimateCts = null;
                _runningKey = null;
                _estimatedKey = key; // 同じ条件では数え直さない (画面を開き直せば変わらず失敗する)
                SizeText = Strings.Get("Size_Failed");
            }
        }
        finally
        {
            // この数え上げの CTS はここで捨てる (取り消した側は Cancel するだけで Dispose しない)。
            if (ReferenceEquals(_estimateCts, cts))
            {
                _estimateCts = null;
                _runningKey = null;
            }

            cts.Dispose();
        }
    }

    private void SyncExcludePaths()
    {
        ExcludePaths.Clear();
        foreach (var p in _source.ExcludePaths ?? [])
        {
            ExcludePaths.Add(new ExcludePathItemViewModel(this, p));
        }
    }
}

/// <summary>除外するフォルダー 1 件 (対象の行の中)。</summary>
public sealed class ExcludePathItemViewModel(SourceItemViewModel row, string path)
{
    public string Path { get; } = path;

    /// <summary>「除外をやめる」(x:Bind のイベント)。</summary>
    public void Remove() => row.RemoveExcludePath(Path);
}

/// <summary>既知フォルダー (ドキュメントなど) のチェック 1 件。チェック = 対象に加える、外す = 対象から外す。</summary>
public sealed class KnownFolderItemViewModel : ObservableObject
{
    private readonly SettingsViewModel _owner;

    internal KnownFolderItemViewModel(SettingsViewModel owner, KnownFolder folder, string label)
    {
        _owner = owner;
        Kind = folder.Kind;
        Path = folder.Path;
        Label = label;
    }

    public KnownFolderKind Kind { get; }

    public string Label { get; }

    public string Path { get; }

    /// <summary>
    /// 同じパスの対象があればチェック済み。書くと持ち主が追加・削除して保存し、<see cref="Refresh"/> で正の値に戻す。
    /// 重ねの判断は最後に要求した値と比べる (速い二度押しの後の操作を失わず、書き戻しは積まない)。
    /// </summary>
    public bool? IsChecked
    {
        get => _pending ?? _owner.HasSourceAt(Path);
        set
        {
            var include = value == true;
            if (include == (_pending ?? _owner.HasSourceAt(Path)))
            {
                return; // 書き戻し、または最後に要求した値と同じ
            }

            var ticket = ++_ticket;
            _pending = include;
            _ = _owner.SetKnownFolderAsync(this, include, settled: () =>
            {
                if (ticket == _ticket)
                {
                    _pending = null;
                }
            });
        }
    }

    // 最後に要求したチェック (保存待ち) と、その要求の番号。
    private bool? _pending;
    private int _ticket;

    internal void Refresh() => OnPropertyChanged(nameof(IsChecked));
}
