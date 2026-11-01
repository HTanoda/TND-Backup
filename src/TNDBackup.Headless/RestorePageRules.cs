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
