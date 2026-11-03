using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Restore;
using TNDBackup.Core.Settings;

namespace TNDBackup.Headless;

/// <summary>版の絞り込みの種類。All = すべて、Current = 現在の複製だけ、Day = その日に退避された旧版だけ。</summary>
public enum VersionFilterKind
{
    All,
    Current,
    Day,
}

/// <summary>版の絞り込みの 1 つ (Day のときだけ Day が非 null)。</summary>
public sealed record VersionFilter(VersionFilterKind Kind, DateOnly? Day = null)
{
    public static VersionFilter All { get; } = new(VersionFilterKind.All);

    public static VersionFilter Current { get; } = new(VersionFilterKind.Current);
}

/// <summary>「元の場所に戻す」の進め方。AskUser なら確認のダイアログを出す (Policy は null)。そうでなければ Policy でそのまま実行する。</summary>
public sealed record ToOriginalPlan(bool AskUser, ConflictPolicy? Policy);

/// <summary>resw のキーと、その文の Format の引数 (画面は string.Format(Strings.Get(Key), Args) とする)。</summary>
public sealed record TextPart(string Key, object[] Args);

/// <summary>「元の場所に戻す」の確認のダイアログの見出しと本文 (本文は Parts を空白でつなぐ)。</summary>
public sealed record ConflictPrompt(TextPart Title, IReadOnlyList<TextPart> Parts);

/// <summary>
/// 復元画面の判断のうち、画面 (WinUI) に依存しないもの。画面のプロジェクトはテストから参照できないため、
/// 分岐と文言キーの対応をここに置いて単体テストで固定する (SettingsPageRules / StatusPageRules と同じ方針)。
/// ファイルシステムは見ない。
/// </summary>
public static class RestorePageRules
{
    /// <summary>
    /// 選んだ項目のうち、同じ復元先 (同じ表示名 + 同じ相対パス。大文字小文字は区別しない) を指すものが 2 つ以上あるファイル。
    /// RestoreRunner はこれらをすべて失敗にして何も書かないので、画面は実行の前に止めて「1 つの版だけ」を案内する。
    /// 戻り値は 1 ファイルにつき 1 つ (「表示名\相対パス」、最初に選ばれた項目の綴り)、選んだ順。
    /// </summary>
    public static IReadOnlyList<string> DuplicateTargets(IReadOnlyList<RestoreEntry> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var entry in selection)
        {
            var key = TargetKey(entry);
            if (counts.TryGetValue(key, out var n))
            {
                counts[key] = n + 1;
            }
            else
            {
                counts[key] = 1;
                order.Add(key);
            }
        }
        return order.Where(k => counts[k] > 1).ToList();
    }

    static string TargetKey(RestoreEntry e) => e.DisplayName + "\\" + e.RelativePath;

    /// <summary>
    /// 「元の場所に戻す」の重なり: 選んだ項目の実際の先のパス (表示名から引いた元フォルダー + 相対パス。RestoreRunner と同じく
    /// 元フォルダーを GetFullPath で正規化する) が同じになるもの。入れ子の対象 (C:\Docs と C:\Docs\Sub) では、表示名が違っても
    /// 同じファイルを指すことがあり、RestoreRunner はそれらを全部失敗にする。先のパスを決められない項目 (表示名が設定に無いなど) は
    /// 「表示名\相対パス」で比べる (Runner は失敗にするが、重なりとしては数えない側の規則は DuplicateTargets と同じ)。
    /// 戻り値は 1 ファイルにつき 1 つ (先のパス、決められなければ「表示名\相対パス」)、選んだ順。
    /// </summary>
    public static IReadOnlyList<string> DuplicateOriginalTargets(IReadOnlyList<RestoreEntry> selection, IReadOnlyDictionary<string, string> sourcePaths)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var entry in selection)
        {
            var key = OriginalTarget(entry, sourcePaths) ?? TargetKey(entry);
            if (counts.TryGetValue(key, out var n))
            {
                counts[key] = n + 1;
            }
            else
            {
                counts[key] = 1;
                order.Add(key);
            }
        }
        return order.Where(k => counts[k] > 1).ToList();
    }

    /// <summary>元の場所の先のパス (RestoreRunner.ResolveOriginal と同じ組み立て)。決められなければ null。</summary>
    static string? OriginalTarget(RestoreEntry entry, IReadOnlyDictionary<string, string> sourcePaths)
    {
        if (!sourcePaths.TryGetValue(entry.DisplayName, out var configured)
            || string.IsNullOrEmpty(configured) || !Path.IsPathFullyQualified(configured)
            || string.IsNullOrEmpty(entry.RelativePath))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(configured);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        var trimmed = full.TrimEnd('\\');
        var root = trimmed.Length < (Path.GetPathRoot(full)?.Length ?? 0) ? full : trimmed;
        return (root.EndsWith('\\') ? root : root + "\\") + entry.RelativePath;
    }

    /// <summary>
    /// 取り出し先のフォルダー: baseRoot (RestoreRunner.ExtractRoot) がまだ無ければそれ、在れば baseRoot-2、-3 … のうち最初の無いもの
    /// (同じ秒に 2 回取り出すと、前の取り出しの中へ上書きで重なるため)。exists は「在る」と言われたときだけ true を返すこと
    /// (見に行けないものは在る側に倒す。重ねて書かない)。maxAttempts まで在れば null。
    /// </summary>
    public static string? UniqueExtractRoot(string baseRoot, Func<string, bool> exists, int maxAttempts = 100)
    {
        ArgumentNullException.ThrowIfNull(baseRoot);
        ArgumentNullException.ThrowIfNull(exists);
        if (!exists(baseRoot))
            return baseRoot;
        for (var i = 2; i <= maxAttempts; i++)
        {
            var candidate = baseRoot + "-" + i.ToString(CultureInfo.InvariantCulture);
            if (!exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// 「元の場所に戻す」の表示名 → 元フォルダー。設定の有効・無効を問わずすべての対象 (無効にした対象の複製も戻せるように)。
    /// 表示名は大文字小文字を区別しない (保存先のフォルダー名と同じ)。同じ表示名が重なったら先の 1 つ。
    /// </summary>
    public static IReadOnlyDictionary<string, string> SourcePaths(IReadOnlyList<SourceSettings>? sources)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sources ?? [])
        {
            if (s is null || string.IsNullOrEmpty(s.DisplayName) || string.IsNullOrEmpty(s.Path))
                continue;
            map.TryAdd(s.DisplayName, s.Path);
        }
        return map;
    }

    /// <summary>
    /// 同名のファイルの数から、確認を出すかどうか。1 以上ならダイアログ (上書き / 既にあるものは飛ばす / やめる)。
    /// 0 なら確認なしで実行するが、方針は SkipExisting にする: 数えた後に先へファイルができても、確認なしには上書きしない
    /// (数えたときに無かったものは、どちらの方針でも同じように書かれる)。
    /// </summary>
    public static ToOriginalPlan PlanToOriginal(int conflicts)
        => conflicts > 0 ? new ToOriginalPlan(true, null) : new ToOriginalPlan(false, ConflictPolicy.SkipExisting);

    /// <summary>
    /// 「元の場所に戻す」の確認のダイアログの文 (RestoreRunner.CountConflicts の結果から)。existing = 元の場所に在ると確かめた数、
    /// unverified = 在るかどうかを見に行けなかった数。言い切るのは確かめた数だけ: 見に行けなかったものは「確かめられなかった」と
    /// 別に言い、書く時点でも見に行けなければ「上書き」「既にあるものは飛ばす」のどちらでも失敗になることを添える
    /// (RestoreRunner は見に行けない先を方針によらず失敗にする。上書きを選べば書けるようには読ませない)。
    /// 在ると確かめたものが 0 件なら「同じ名前のファイルがあります」とは言わない。どちらも 0 なら null (確認を出さない)。
    /// </summary>
    public static ConflictPrompt? DescribeConflicts(int existing, int unverified)
    {
        if (existing <= 0 && unverified <= 0)
            return null;
        if (existing <= 0)
            return new ConflictPrompt(
                new TextPart("Restore_Conflict_TitleUnverified", []),
                [new TextPart("Restore_Conflict_MessageUnverifiedOnly", [unverified])]);

        var parts = new List<TextPart> { new("Restore_Conflict_Message", [existing]) };
        if (unverified > 0)
            parts.Add(new TextPart("Restore_Conflict_Unverified", [unverified]));
        return new ConflictPrompt(new TextPart("Restore_Conflict_Title", [existing]), parts);
    }

    /// <summary>
    /// 「別の保存先を開く」で選べる PC 名: 目印の Machines と、保存先の直下のフォルダー名 (_deleted と . 始まりを除く) の和集合。
    /// 大文字小文字を区別せずに重ねを除き (先に現れた綴りを残す。目印が先)、PC 名のフォルダーとして使えない名前は外す。並びは名前順。
    /// </summary>
    public static IReadOnlyList<string> MachineNames(IEnumerable<string?>? markerMachines, IEnumerable<string?>? folderNames)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var name in (markerMachines ?? []).Concat((folderNames ?? []).Where(IsMachineFolderCandidate)))
        {
            if (name is null || !IsValidMachineName(name) || !seen.Add(name))
                continue;
            names.Add(name);
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>
    /// <see cref="MachineNames(IEnumerable{string?}?, IEnumerable{string?}?)"/> の、フォルダーの属性を受け取る形。
    /// 隠し・システム属性のフォルダー (保存先がドライブ直下のときの $RECYCLE.BIN や System Volume Information) は PC 名の候補にしない
    /// (名前順の先頭に来て既定で選ばれてしまうため)。目印の Machines は属性に関係なく残す (和集合の規則は変えない)。
    /// </summary>
    public static IReadOnlyList<string> MachineNamesFromFolders(IEnumerable<string?>? markerMachines, IEnumerable<(string Name, FileAttributes Attributes)>? folders)
        => MachineNames(markerMachines,
            (folders ?? []).Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).Select(f => (string?)f.Name));

    static bool IsMachineFolderCandidate(string? name)
        => name is not null
           && !name.StartsWith('.')
           && !string.Equals(name, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase);

    static bool IsValidMachineName(string name)
    {
        try
        {
            _ = new DestinationLayout(@"C:\", name);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>最初に選んでおく PC 名の位置: この PC の名前があればそれ、無ければ先頭。一覧が空なら -1。</summary>
    public static int DefaultMachineIndex(IReadOnlyList<string> names, string thisMachine)
    {
        ArgumentNullException.ThrowIfNull(names);
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], thisMachine, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return names.Count > 0 ? 0 : -1;
    }

    /// <summary>版の絞り込みの選択肢: すべて、現在、旧版の各日 (新しい順)。</summary>
    public static IReadOnlyList<VersionFilter> VersionFilters(IReadOnlyList<RestoreEntry> all)
    {
        var list = new List<VersionFilter> { VersionFilter.All, VersionFilter.Current };
        list.AddRange(RestoreFilter.Days(all).Select(d => new VersionFilter(VersionFilterKind.Day, d)));
        return list;
    }

    /// <summary>対象の絞り込みの選択肢 (表示名。大文字小文字を区別せずに重ねを除き、名前順)。「すべての対象」は含めない。</summary>
    public static IReadOnlyList<string> DisplayNames(IReadOnlyList<RestoreEntry> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return all.Select(e => e.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 検索・版・対象で絞り込む (RestoreFilter.Apply の上に「現在だけ」を足したもの)。
    /// text: ファイル名か相対パスの部分一致。displayName: null ならすべての対象。
    /// </summary>
    public static IReadOnlyList<RestoreEntry> Filter(IReadOnlyList<RestoreEntry> all, VersionFilter version, string? text, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(version);
        return version.Kind switch
        {
            VersionFilterKind.All => RestoreFilter.Apply(all, new RestoreQuery(text, true, null, displayName)),
            VersionFilterKind.Current => RestoreFilter.Apply(all, new RestoreQuery(text, true, null, displayName)).Where(e => e.IsCurrent).ToList(),
            VersionFilterKind.Day => RestoreFilter.Apply(all, new RestoreQuery(text, false, version.Day, displayName)),
        };
    }

    /// <summary>版の列の文字: 現在の複製は currentLabel、旧版は利用者のロケールの短い日付。</summary>
    public static string VersionText(DateOnly? version, string currentLabel, CultureInfo culture)
        => version is { } day ? day.ToString("d", culture) : currentLabel;

    /// <summary>一覧が空のときの文言のキー。走査した一覧が 0 件 → 複製がない、絞り込みで 0 件 → 一致なし。出すものが在れば null。</summary>
    public static string? EmptyKey(int total, int shown)
        => total == 0 ? "Restore_Empty_NoCopies"
            : shown == 0 ? "Restore_Empty_NoMatch"
            : null;

    /// <summary>
    /// 設定の保存先の確認の結果のうち、一覧を作らないときの文言のキー (Ok なら null で、走査に進む)。
    /// 届かないとき・目印が違う・無いときは「保存先に届きません」を言う (走査すると空に見えて「複製がありません」と誤って言うため)。
    /// </summary>
    public static string? DestinationKey(DestinationStatus status) => status switch
    {
        DestinationStatus.Ok => null,
        DestinationStatus.Unreachable => "Restore_Unreachable",
        DestinationStatus.MarkerMissing => "Restore_MarkerMismatch",
        DestinationStatus.MarkerMismatch => "Restore_MarkerMismatch",
    };

    /// <summary>「別の保存先を開く」で選んだフォルダーを受け付けないときの文言のキー。目印がある (HasMarker) ときだけ null (受け付ける)。</summary>
    public static string? InspectKey(DestinationInspection kind) => kind switch
    {
        DestinationInspection.HasMarker => null,
        DestinationInspection.Unreachable => "Restore_Other_Unreachable",
        DestinationInspection.MarkerCorrupt => "Restore_Other_MarkerCorrupt",
        DestinationInspection.NotAFolder => "Restore_Other_NoMarker",
        DestinationInspection.EmptyFolder => "Restore_Other_NoMarker",
        DestinationInspection.NonEmptyFolder => "Restore_Other_NoMarker",
    };

    /// <summary>復元の結果の重さ: 失敗なし → Success、失敗ありで 1 件以上を復元・飛ばした → Warning、すべて失敗 → Error。</summary>
    public static StatusLevel ResultLevel(RestoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Failures.Count == 0)
            return StatusLevel.Success;
        return result.Restored + result.Skipped > 0 ? StatusLevel.Warning : StatusLevel.Error;
    }

    /// <summary>取り出しのあとにエクスプローラーで取り出し先を開くか (1 件も復元していなければ、取り出し先のフォルダーが無いことがある)。</summary>
    public static bool OpensExtractFolder(RestoreResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Restored > 0;
    }
}
