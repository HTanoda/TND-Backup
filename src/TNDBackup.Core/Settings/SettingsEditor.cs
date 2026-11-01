using TNDBackup.Core.Destination;
using TNDBackup.Core.Run;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Settings;

public enum SettingsProblemKind
{
    /// <summary>保存先が無い (または保存先のパスが空・完全なパスでない。Runner はどちらも NoDestinationConfigured で止める)。</summary>
    NoDestination,

    /// <summary>有効な対象が 1 つも無い。</summary>
    NoEnabledSources,

    /// <summary>対象のパスが空か、完全なパスでない。</summary>
    InvalidSourcePath,

    /// <summary>表示名が保存先の中のフォルダー名に使えない (DestinationLayout.ValidateFolderName が通らない)。</summary>
    InvalidDisplayName,

    /// <summary>大文字小文字と末尾の区切りを無視して、同じパスの対象が前にある。</summary>
    DuplicatePath,

    /// <summary>別の対象と入れ子になっている (警告。同じファイルが 2 回複製される)。</summary>
    NestedSources,

    /// <summary>保存先と入れ子になっている (警告。Runner はその対象を飛ばす)。</summary>
    SourceNestedWithDestination,

    MissingId,
    DuplicateId,
    DuplicateDisplayName,
    DataRootOverlap,
}

/// <param name="SourceId">問題のある対象 (設定全体の問題と SettingsGate 由来の問題は null)。</param>
/// <param name="Blocking">true のものが 1 つでもあれば、画面の「今すぐバックアップ」「予約を登録」を無効にする。</param>
public sealed record SettingsProblem(SettingsProblemKind Kind, Guid? SourceId, bool Blocking);

/// <summary>
/// 設定画面の入力検証と、対象の追加の手伝い。純粋関数 (ファイルシステムを見ない)。
/// SettingsStore.Clamp は不正な対象を黙って落とすので、Validate は Clamp を通す前の設定に対して呼ぶ。
/// 実行を止める矛盾 (id・表示名の重複・データの置き場) の規則は SettingsGate にだけあり、ここではその結果を写す。
/// </summary>
public static class SettingsEditor
{
    /// <summary>
    /// 見る順: 保存先 → 有効な対象の数 → 対象ごと (パス・表示名・同じパス。無効の対象も含む) →
    /// 入れ子の警告 (有効の対象だけ) → SettingsGate の結果。
    /// </summary>
    public static IReadOnlyList<SettingsProblem> Validate(BackupSettings s, string dataRoot)
    {
        var problems = new List<SettingsProblem>();
        var sources = (s.Sources ?? []).Where(x => x is not null).ToList();

        var dest = s.Destination;
        var destOk = dest is not null && IsFullPath(dest.Path);
        if (!destOk)
            problems.Add(new(SettingsProblemKind.NoDestination, null, true));

        if (!sources.Any(x => x.Enabled))
            problems.Add(new(SettingsProblemKind.NoEnabledSources, null, true));

        // 対象ごと: パスの形と表示名。同じパスは後に出てきた方に付ける。
        // 同じ中身の record が 2 つあっても別の対象として数えるため、参照で区別する。
        var comparable = new HashSet<SourceSettings>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in sources)
        {
            if (TryPathKey(x.Path) is { } key)
            {
                if (seen.Add(key))
                    comparable.Add(x);
                else
                    problems.Add(new(SettingsProblemKind.DuplicatePath, x.Id, true));
            }
            else
            {
                problems.Add(new(SettingsProblemKind.InvalidSourcePath, x.Id, true));
            }

            if (!IsValidFolderName(x.DisplayName))
                problems.Add(new(SettingsProblemKind.InvalidDisplayName, x.Id, true));
        }

        // 入れ子の警告は実行に効く有効の対象だけ。同じパス・不正なパスの対象は上で報告済みなので比べない。
        var enabled = sources.Where(x => x.Enabled && comparable.Contains(x)).ToList();
        for (var j = 0; j < enabled.Count; j++)
        {
            for (var i = 0; i < j; i++)
            {
                if (IsSameOrNested(enabled[i].Path, enabled[j].Path))
                {
                    problems.Add(new(SettingsProblemKind.NestedSources, enabled[j].Id, false));
                    break;
                }
            }
        }
        if (destOk)
        {
            foreach (var x in enabled)
            {
                if (IsSameOrNested(x.Path, dest!.Path))
                    problems.Add(new(SettingsProblemKind.SourceNestedWithDestination, x.Id, false));
            }
        }

        foreach (var issue in SettingsGate.FindIssues(s, dataRoot))
            problems.Add(new(ToKind(issue), null, true));
        return problems;
    }

    /// <summary>
    /// 追加してよいパスか。完全なパスでない → InvalidSourcePath、既存 (無効の対象を含む) と同じパス → DuplicatePath。
    /// 入れ子は追加を許す (Validate が警告する)。
    /// </summary>
    public static bool CanAddPath(BackupSettings s, string path, out SettingsProblemKind? reason)
    {
        if (TryPathKey(path) is not { } key)
        {
            reason = SettingsProblemKind.InvalidSourcePath;
            return false;
        }
        foreach (var x in s.Sources ?? [])
        {
            if (x is not null && TryPathKey(x.Path) is { } existing && string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
            {
                reason = SettingsProblemKind.DuplicatePath;
                return false;
            }
        }
        reason = null;
        return true;
    }

    /// <summary>新しい対象: 新しい id、既存 (無効の対象を含む) と重ならない表示名、有効、除外は空。</summary>
    public static SourceSettings NewSource(string path, BackupSettings s)
    {
        var existing = (s.Sources ?? [])
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.DisplayName))
            .Select(x => x.DisplayName);
        // MakeUnique はリスト全体を一意にする。既存の後ろに候補を足し、最後の 1 件 (候補を一意にしたもの) を取る。
        var name = DisplayNames.MakeUnique(existing.Append(DisplayNameFor(path)))[^1];
        return new SourceSettings(Guid.NewGuid(), path, name, true, [], []);
    }

    /// <summary>
    /// パスから表示名を作る: 末尾の区切りを除いた最後の要素を DisplayNames.Normalize に通す。
    /// ドライブの根 (D:\) は "Drive D"。UNC の共有の根 (\\nas\share\) は最後の要素が共有名なのでそのまま共有名になる。
    /// </summary>
    public static string DisplayNameFor(string path)
    {
        var trimmed = (path ?? string.Empty).Replace('/', '\\').TrimEnd('\\');
        var leaf = trimmed[(trimmed.LastIndexOf('\\') + 1)..];
        if (leaf.Length == 2 && char.IsAsciiLetter(leaf[0]) && leaf[1] == ':')
            return $"Drive {char.ToUpperInvariant(leaf[0])}";
        return DisplayNames.Normalize(leaf);
    }

    static SettingsProblemKind ToKind(SettingsIssue issue) => issue switch
    {
        SettingsIssue.MissingId => SettingsProblemKind.MissingId,
        SettingsIssue.DuplicateId => SettingsProblemKind.DuplicateId,
        SettingsIssue.DuplicateDisplayName => SettingsProblemKind.DuplicateDisplayName,
        SettingsIssue.DataRootOverlap => SettingsProblemKind.DataRootOverlap,
        SettingsIssue.None => throw new ArgumentOutOfRangeException(nameof(issue), issue, "SettingsGate は None を返さない。"),
    };

    static bool IsFullPath(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    /// <summary>同じパスかを比べる鍵 (GetFullPath で正規化し、末尾の区切りを除く。比較は大文字小文字を区別しない)。使えないパスは null。</summary>
    static string? TryPathKey(string? path)
    {
        if (!IsFullPath(path))
            return null;
        try
        {
            // D:\ は D: になるが、比較の鍵にしか使わないので構わない (GetFullPath が / を \ に揃える)。
            return Path.GetFullPath(path!).TrimEnd('\\');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    static bool IsValidFolderName(string? name)
    {
        try
        {
            DestinationLayout.ValidateFolderName(name!, nameof(name));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>PathRelation.IsSameOrNested。比べられない表記 (ドライブの直後に区切りが無い拡張パスなど) は入れ子でないとする。</summary>
    static bool IsSameOrNested(string a, string b)
    {
        try
        {
            return PathRelation.IsSameOrNested(a, b);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
