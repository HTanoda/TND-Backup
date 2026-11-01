using TNDBackup.Core.Restore;

namespace TNDBackup.Core.Tests;

public class RestoreFilterTests
{
    private static readonly DateOnly D20 = new(2026, 10, 20);
    private static readonly DateOnly D21 = new(2026, 10, 21);

    private static RestoreEntry E(DateOnly? version, string displayName, string relativePath)
        => new(version, displayName, relativePath, 1, DateTimeOffset.UnixEpoch, @"X:\dest\PC-A\" + displayName + @"\" + relativePath);

    private static readonly IReadOnlyList<RestoreEntry> All =
    [
        E(null, "Documents", @"Reports\Q3.xlsx"),
        E(null, "Pictures", @"trip\beach.jpg"),
        E(D20, "Documents", @"Reports\Q3.xlsx"),
        E(D20, "Pictures", @"trip\beach.jpg"),
        E(D21, "Documents", @"memo.txt"),
    ];

    [Fact]
    public void Apply_Text_IsCaseInsensitive_OnNameAndPath()
    {
        // ファイル名で一致 (大文字小文字を区別しない)。
        var byName = RestoreFilter.Apply(All, new RestoreQuery("q3.XLSX", true, null, null));
        Assert.Equal(2, byName.Count);
        Assert.All(byName, e => Assert.Equal("Q3.xlsx", e.FileName));

        // 相対パスのフォルダー部分で一致。
        var byPath = RestoreFilter.Apply(All, new RestoreQuery("TRIP", true, null, null));
        Assert.Equal(2, byPath.Count);
        Assert.All(byPath, e => Assert.Equal(@"trip\beach.jpg", e.RelativePath));

        // 区切りを含む部分一致。
        Assert.Equal(2, RestoreFilter.Apply(All, new RestoreQuery(@"reports\q", true, null, null)).Count);

        // 一致なし。
        Assert.Empty(RestoreFilter.Apply(All, new RestoreQuery("zzz", true, null, null)));

        // 空・空白だけは絞り込まない。
        Assert.Equal(All.Count, RestoreFilter.Apply(All, new RestoreQuery(null, true, null, null)).Count);
        Assert.Equal(All.Count, RestoreFilter.Apply(All, new RestoreQuery("  ", true, null, null)).Count);

        // 表示名で絞る (大文字小文字を区別しない)。
        var docs = RestoreFilter.Apply(All, new RestoreQuery(null, true, null, "documents"));
        Assert.Equal(3, docs.Count);
        Assert.All(docs, e => Assert.Equal("Documents", e.DisplayName));
    }

    [Fact]
    public void Apply_Day_FiltersDeletedOnly_IncludeCurrentKeepsCurrent()
    {
        // Day は旧版だけに効き、現在の複製は IncludeCurrent だけで決まる。
        var day20WithCurrent = RestoreFilter.Apply(All, new RestoreQuery(null, true, D20, null));
        Assert.Equal(4, day20WithCurrent.Count);
        Assert.Equal(2, day20WithCurrent.Count(e => e.IsCurrent));
        Assert.All(day20WithCurrent.Where(e => !e.IsCurrent), e => Assert.Equal(D20, e.Version));

        var day20Only = RestoreFilter.Apply(All, new RestoreQuery(null, false, D20, null));
        Assert.Equal(2, day20Only.Count);
        Assert.All(day20Only, e => Assert.Equal(D20, e.Version));

        // Day が null なら旧版は全日。IncludeCurrent false で現在の複製が消える。
        var allDeleted = RestoreFilter.Apply(All, new RestoreQuery(null, false, null, null));
        Assert.Equal(3, allDeleted.Count);
        Assert.DoesNotContain(allDeleted, e => e.IsCurrent);

        // 組み合わせ: 日付 + 表示名 + 文字。
        var combo = RestoreFilter.Apply(All, new RestoreQuery("q3", true, D20, "Documents"));
        Assert.Equal(2, combo.Count);
        Assert.Contains(combo, e => e.IsCurrent);
        Assert.Contains(combo, e => e.Version == D20);
    }

    [Fact]
    public void Days_Descending_Distinct()
    {
        var days = RestoreFilter.Days(All);

        Assert.Equal(new[] { D21, D20 }, days);
        Assert.Empty(RestoreFilter.Days([E(null, "Documents", "a.txt")]));
    }
}
