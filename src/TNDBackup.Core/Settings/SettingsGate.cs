using TNDBackup.Core.Destination;
using TNDBackup.Core.Run;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Settings;

/// <summary>設定の矛盾 1 件と、Runner がログと報告に出す日本語の 1 行。</summary>
public sealed record SettingsGateIssue(SettingsIssue Issue, string Message);

/// <summary>
/// 実行を止める設定の矛盾 (NotRunReason.InvalidSettings) の規則。BackupRunner と設定画面 (SettingsEditor) が共有する唯一の正。
/// 有効な対象だけを見る。見る順: id が無い → id の重複 → 表示名の重複 (複製フォルダー名を大文字小文字を区別せずに比べる) →
/// データの置き場と保存先の重なり。種類ごとに最大 1 件 (文言は最初に見つかった組)。
/// 表示名をフォルダー名に使えない対象・完全なパスでない対象は、ここでは比べない (SourcePipeline がその対象を飛ばす)。
/// 保存先が無い・保存先のパスが完全なパスでないときは重なりを見ない (Runner はその前に NoDestinationConfigured で止める)。
/// </summary>
public static class SettingsGate
{
    public static IReadOnlyList<SettingsIssue> FindIssues(BackupSettings s, string dataRoot)
        => Describe(s, dataRoot).Select(i => i.Issue).ToList();

    /// <summary>FindIssues と同じ判定を、Runner の文言付きで返す (順序も同じ)。</summary>
    public static IReadOnlyList<SettingsGateIssue> Describe(BackupSettings s, string dataRoot)
    {
        var issues = new List<SettingsGateIssue>();
        var sources = (s.Sources ?? []).Where(x => x is not null && x.Enabled).ToList();

        var missing = sources.Where(x => x.Id == Guid.Empty).Select(x => x.DisplayName).ToList();
        if (missing.Count > 0)
            issues.Add(new(SettingsIssue.MissingId, $"id が無い対象があります: {string.Join("、", missing)}"));

        // id が無いもの同士は MissingId で報告済みなので、重複には数えない。
        var sameId = sources.Where(x => x.Id != Guid.Empty).GroupBy(x => x.Id).FirstOrDefault(g => g.Count() > 1);
        if (sameId is not null)
            issues.Add(new(SettingsIssue.DuplicateId, $"設定に同じ Id の対象があります: {sameId.Key} ({string.Join("、", sameId.Select(x => x.DisplayName))})"));

        // 複製フォルダーは <保存先>\<PC名>\<表示名> なので、PC 名フォルダーが同じなら「検証を通った表示名」の比較で足りる。
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in sources)
        {
            string name;
            try
            {
                name = DestinationLayout.ValidateFolderName(x.DisplayName, nameof(x.DisplayName));
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (byName.TryGetValue(name, out var first))
            {
                issues.Add(new(SettingsIssue.DuplicateDisplayName, $"設定に同じ表示名の対象があります: {first} と {x.DisplayName}"));
                break;
            }
            byName.Add(name, x.DisplayName);
        }

        // データの置き場 (ログ・状態) が保存先と重なると、目印の照合の前や複製・整理の最中に保存先へ自分で書き込んでしまう。
        // 置き場が対象の中にあるのは止めない (利用者フォルダーの根を対象にすると既定の置き場 %LOCALAPPDATA% はその中に入る。
        // ログと state.json が複製されるだけで、保存先への書き込みは目印の照合の後という規則は破れない)。
        var dest = s.Destination;
        if (dest is not null && !string.IsNullOrWhiteSpace(dest.Path) && Path.IsPathFullyQualified(dest.Path))
        {
            try
            {
                if (PathRelation.IsSameOrNested(dataRoot, dest.Path))
                    issues.Add(new(SettingsIssue.DataRootOverlap, $"データの置き場が保存先と重なっています: {dataRoot}"));
            }
            catch (ArgumentException)
            {
                issues.Add(new(SettingsIssue.DataRootOverlap, $"データの置き場が完全なパスではありません: {dataRoot}"));
            }
        }
        return issues;
    }
}
