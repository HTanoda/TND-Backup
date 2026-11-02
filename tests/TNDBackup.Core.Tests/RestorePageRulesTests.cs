using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Restore;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Tests.Fakes;
using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

/// <summary>復元画面の判断のうち画面に依存しないもの (RestorePageRules)。</summary>
public class RestorePageRulesTests
{
    static readonly DateOnly Day1 = new(2026, 10, 20);
    static readonly DateOnly Day2 = new(2026, 10, 25);
    static readonly DateTimeOffset Modified = new(2026, 10, 1, 9, 0, 0, TimeSpan.FromHours(9));

    static RestoreEntry E(DateOnly? version, string display, string rel)
        => new(version, display, rel, 10, Modified, @"E:\B\PC\" + display + "\\" + rel);

    // ---- 同じ復元先の重なり ----

    [Fact]
    public void DuplicateTargets_finds_the_current_copy_and_an_old_version_of_the_same_file()
    {
        var selection = new[]
        {
            E(null, "Docs", @"a\report.txt"),
            E(Day1, "Docs", @"a\report.txt"),
            E(Day1, "Docs", @"a\other.txt"),
        };

        Assert.Equal([@"Docs\a\report.txt"], RestorePageRules.DuplicateTargets(selection));
    }

    [Fact]
    public void DuplicateTargets_ignores_case_like_the_runner_and_counts_each_file_once()
    {
        var selection = new[]
        {
            E(Day1, "Docs", @"A\Report.txt"),
            E(Day2, "docs", @"a\report.TXT"),
            E(null, "DOCS", @"a\report.txt"),
            E(Day1, "Pics", "x.png"),
            E(Day2, "Pics", "x.png"),
        };

        var dups = RestorePageRules.DuplicateTargets(selection);

        // 利用者が直しに行くのはファイルの数 (2 つ)。項目の数 (5) ではない。
        Assert.Equal(2, dups.Count);
        Assert.Equal(@"Docs\A\Report.txt", dups[0]);
        Assert.Equal(@"Pics\x.png", dups[1]);
    }

    [Fact]
    public void DuplicateTargets_is_empty_for_the_same_relative_path_under_different_display_names()
    {
        var selection = new[] { E(null, "Docs", "a.txt"), E(null, "Pics", "a.txt"), E(Day1, "Docs", "b.txt") };

        Assert.Empty(RestorePageRules.DuplicateTargets(selection));
    }

    // ---- 元の場所 ----

    [Fact]
    public void SourcePaths_includes_disabled_sources_and_ignores_case()
    {
        var sources = new[]
        {
            new SourceSettings(Guid.NewGuid(), @"C:\Users\a\Documents", "Docs", Enabled: true, [], []),
            new SourceSettings(Guid.NewGuid(), @"D:\Photos", "Photos", Enabled: false, [], []),
            new SourceSettings(Guid.NewGuid(), @"D:\Dup", "docs", Enabled: true, [], []),
        };

        var map = RestorePageRules.SourcePaths(sources);

        Assert.Equal(2, map.Count);
        Assert.Equal(@"C:\Users\a\Documents", map["DOCS"]);
        Assert.Equal(@"D:\Photos", map["Photos"]);
        Assert.Empty(RestorePageRules.SourcePaths(null));
    }

    [Fact]
    public void PlanToOriginal_asks_when_there_are_conflicts_and_never_overwrites_without_asking()
    {
        Assert.Equal(new ToOriginalPlan(true, null), RestorePageRules.PlanToOriginal(1));
        Assert.Equal(new ToOriginalPlan(true, null), RestorePageRules.PlanToOriginal(30));

        var none = RestorePageRules.PlanToOriginal(0);
        Assert.False(none.AskUser);
        Assert.Equal(ConflictPolicy.SkipExisting, none.Policy);
    }

    // ---- 同名の確認の文 (在ると確かめた数と、確かめられなかった数を言い分ける) ----

    static string JaValue(string key)
        => System.Xml.Linq.XDocument.Load(StringsReswParityTests.ReswPath("ja")).Root!.Elements("data")
            .Single(e => e.Attribute("name")!.Value == key).Element("value")!.Value;

    static string Format(TextPart part)
    {
        var text = JaValue(part.Key);
        var placeholders = System.Text.RegularExpressions.Regex.Matches(text, @"\{(\d+)\}")
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1).DefaultIfEmpty(0).Max();
        Assert.True(part.Args.Length == placeholders, $"{part.Key}: 引数 {part.Args.Length} 個、文の {{n}} {placeholders} 個");
        return string.Format(CultureInfo.InvariantCulture, text, part.Args);
    }

    [Fact]
    public void DescribeConflicts_says_only_the_count_it_confirmed_when_everything_was_checked()
    {
        var prompt = RestorePageRules.DescribeConflicts(existing: 2, unverified: 0);
        Assert.NotNull(prompt);
        Assert.Equal("Restore_Conflict_Title", prompt!.Title.Key);
        Assert.Contains("2", Format(prompt.Title));
        var part = Assert.Single(prompt.Parts);
        Assert.Equal("Restore_Conflict_Message", part.Key);
        Assert.Contains("2", Format(part));
    }

    [Fact]
    public void DescribeConflicts_adds_the_unverified_count_and_that_skipping_fails_them()
    {
        var prompt = RestorePageRules.DescribeConflicts(existing: 2, unverified: 1);
        Assert.NotNull(prompt);
        Assert.Equal(["Restore_Conflict_Message", "Restore_Conflict_Unverified"], prompt!.Parts.Select(p => p.Key).ToArray());
        Assert.Contains("2", Format(prompt.Parts[0]));
        var unverified = Format(prompt.Parts[1]);
        Assert.Contains("1", unverified);
        Assert.Contains("確かめられませんでした", unverified);
        // Core は見に行けない先を方針によらず失敗にする (EntryState.Unreadable)。「飛ばす場合も」と書くと、上書きなら書けるように読める。
        Assert.Contains("どちらを選んでも", unverified);
        Assert.Contains("書く時点で確かめられなければ", unverified);
        Assert.DoesNotContain("場合も", unverified);
    }

    [Fact]
    public void DescribeConflicts_with_only_unverified_files_does_not_claim_any_same_name_file_exists()
    {
        var prompt = RestorePageRules.DescribeConflicts(existing: 0, unverified: 3);
        Assert.NotNull(prompt);
        Assert.Equal("Restore_Conflict_TitleUnverified", prompt!.Title.Key);
        Format(prompt.Title);
        var part = Assert.Single(prompt.Parts);
        Assert.Equal("Restore_Conflict_MessageUnverifiedOnly", part.Key);
        var text = Format(part);
        Assert.Contains("3", text);
        Assert.Contains("確かめられませんでした", text);
        Assert.DoesNotContain("件あります", text); // 在ると確かめていない数を「あります」と言わない
        // 上書きを選べば書けるように読ませない (書く時点で見に行けなければ、どちらの方針でも失敗)。
        Assert.Contains("どちらを選んでも", text);
        Assert.Contains("書く時点で確かめられなければ", text);
        Assert.DoesNotContain("場合も", text);

        Assert.Null(RestorePageRules.DescribeConflicts(0, 0));
    }

    // ---- 元の場所の重なり (入れ子の対象) ----

    [Fact]
    public async Task DuplicateOriginalTargets_finds_nested_sources_pointing_at_the_same_file_like_the_runner()
    {
        // Docs = <src>、Sub = <src>\Sub。Docs\Sub\x.txt と Sub\x.txt は表示名が違うが同じファイルを指す。
        var root = TestDir.New();
        var docs = Path.Combine(root, "src");
        var sub = Path.Combine(docs, "Sub");
        Directory.CreateDirectory(sub);
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Docs"] = docs, ["Sub"] = sub };
        var selection = new[] { E(null, "Docs", @"Sub\x.txt"), E(Day1, "Sub", "x.txt"), E(null, "Docs", "y.txt") };

        Assert.Empty(RestorePageRules.DuplicateTargets(selection)); // 表示名\相対パスでは見逃す
        Assert.Equal([Path.Combine(sub, "x.txt")], RestorePageRules.DuplicateOriginalTargets(selection, sources));

        // Runner も同じ 2 件を「同じ復元先」で失敗にする (画面の事前チェックと Runner の判定が一致する)。
        var r = await new RestoreRunner(new NullLogger()).RestoreAsync(selection, RestoreMode.ToOriginal, null, sources,
            ConflictPolicy.SkipExisting, null, CancellationToken.None);
        Assert.Equal(2, r.Failures.Count(f => f.Error == RestoreRunner.DuplicateTarget));
    }

    [Fact]
    public void DuplicateOriginalTargets_falls_back_to_display_name_when_the_target_is_unknown()
    {
        var selection = new[] { E(null, "Gone", "a.txt"), E(Day1, "gone", "A.TXT") };
        Assert.Equal([@"Gone\a.txt"], RestorePageRules.DuplicateOriginalTargets(selection, new Dictionary<string, string>()));
    }

    // ---- 取り出し先 ----

    [Fact]
    public void UniqueExtractRoot_adds_a_number_when_the_folder_already_exists()
    {
        const string Base = @"C:\Users\u\Desktop\復元\20261101-120000";
        Assert.Equal(Base, RestorePageRules.UniqueExtractRoot(Base, _ => false));

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Base, Base + "-2" };
        Assert.Equal(Base + "-3", RestorePageRules.UniqueExtractRoot(Base, existing.Contains));

        Assert.Null(RestorePageRules.UniqueExtractRoot(Base, _ => true, maxAttempts: 5));
    }

    // ---- PC 名 ----

    [Fact]
    public void MachineNames_unions_marker_and_folders_without_deleted_dot_or_invalid_names()
    {
        var names = RestorePageRules.MachineNames(
            ["PC-B", "pc-a"],
            ["PC-A", "_deleted", "_DELETED", ".tndbackup", "PC-C", "trailing.", "PC-B"]);

        Assert.Equal(["pc-a", "PC-B", "PC-C"], names);
    }

    [Fact]
    public void MachineNamesFromFolders_leaves_out_hidden_and_system_folders_but_keeps_marker_names()
    {
        // 保存先がドライブ直下: 名前順で先頭に来る $RECYCLE.BIN が既定で選ばれないこと。目印にある名前は属性によらず残す。
        var names = RestorePageRules.MachineNamesFromFolders(
            ["PC-B"],
            [
                ("$RECYCLE.BIN", FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System),
                ("System Volume Information", FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System),
                ("HiddenOnly", FileAttributes.Directory | FileAttributes.Hidden),
                ("PC-B", FileAttributes.Directory | FileAttributes.Hidden),
                ("PC-A", FileAttributes.Directory),
            ]);

        Assert.Equal(["PC-A", "PC-B"], names);
        Assert.Equal(0, RestorePageRules.DefaultMachineIndex(names, "OTHER"));
    }

    [Fact]
    public void MachineNames_handles_missing_marker_machines()
    {
        Assert.Equal(["PC-A"], RestorePageRules.MachineNames(null, ["PC-A"]));
        Assert.Empty(RestorePageRules.MachineNames(null, null));
    }

    [Fact]
    public void DefaultMachineIndex_prefers_this_machine()
    {
        IReadOnlyList<string> names = ["PC-A", "PC-B"];
        Assert.Equal(1, RestorePageRules.DefaultMachineIndex(names, "pc-b"));
        Assert.Equal(0, RestorePageRules.DefaultMachineIndex(names, "PC-Z"));
        Assert.Equal(-1, RestorePageRules.DefaultMachineIndex([], "PC-A"));
    }

    // ---- 絞り込み ----

    static readonly RestoreEntry[] All =
    [
        E(null, "Docs", @"a\report.txt"),
        E(Day1, "Docs", @"a\report.txt"),
        E(Day2, "Docs", @"a\report.txt"),
        E(Day1, "Pics", "photo.png"),
        E(null, "Pics", "photo.png"),
    ];

    [Fact]
    public void VersionFilters_lists_all_current_then_days_newest_first()
    {
        var filters = RestorePageRules.VersionFilters(All);

        Assert.Equal(
            [VersionFilter.All, VersionFilter.Current, new VersionFilter(VersionFilterKind.Day, Day2), new VersionFilter(VersionFilterKind.Day, Day1)],
            filters);
        Assert.Equal([VersionFilter.All, VersionFilter.Current], RestorePageRules.VersionFilters([]));
    }

    [Fact]
    public void Filter_current_shows_only_current_copies()
    {
        var shown = RestorePageRules.Filter(All, VersionFilter.Current, null, null);

        Assert.Equal(2, shown.Count);
        Assert.All(shown, e => Assert.True(e.IsCurrent));
    }

    [Fact]
    public void Filter_day_shows_only_that_day_and_no_current_copies()
    {
        var shown = RestorePageRules.Filter(All, new VersionFilter(VersionFilterKind.Day, Day1), null, null);

        Assert.Equal(2, shown.Count);
        Assert.All(shown, e => Assert.Equal(Day1, e.Version));
    }

    [Fact]
    public void Filter_all_combines_text_and_display_name()
    {
        Assert.Equal(5, RestorePageRules.Filter(All, VersionFilter.All, null, null).Count);
        Assert.Equal(3, RestorePageRules.Filter(All, VersionFilter.All, "REPORT", null).Count);
        Assert.Equal(2, RestorePageRules.Filter(All, VersionFilter.All, null, "pics").Count);
        Assert.Empty(RestorePageRules.Filter(All, VersionFilter.All, "report", "Pics"));
        Assert.Single(RestorePageRules.Filter(All, VersionFilter.Current, "photo", "Pics"));
    }

    [Fact]
    public void DisplayNames_are_distinct_and_sorted()
    {
        var list = new[] { E(null, "Pics", "a"), E(null, "docs", "b"), E(Day1, "Docs", "c") };
        Assert.Equal(["docs", "Pics"], RestorePageRules.DisplayNames(list));
    }

    [Fact]
    public void VersionText_uses_the_label_for_current_and_the_culture_short_date_for_days()
    {
        Assert.Equal("現在", RestorePageRules.VersionText(null, "現在", CultureInfo.GetCultureInfo("ja-JP")));
        Assert.Equal("2026/10/20", RestorePageRules.VersionText(Day1, "現在", CultureInfo.GetCultureInfo("ja-JP")));
        Assert.Equal("10/20/2026", RestorePageRules.VersionText(Day1, "現在", CultureInfo.GetCultureInfo("en-US")));
    }

    // ---- 空の一覧と案内 ----

    [Fact]
    public void EmptyKey_tells_no_copies_from_no_match()
    {
        Assert.Equal("Restore_Empty_NoCopies", RestorePageRules.EmptyKey(0, 0));
        Assert.Equal("Restore_Empty_NoMatch", RestorePageRules.EmptyKey(5, 0));
        Assert.Null(RestorePageRules.EmptyKey(5, 2));
    }

    [Fact]
    public void DestinationKey_never_scans_an_unverified_destination()
    {
        Assert.Null(RestorePageRules.DestinationKey(DestinationStatus.Ok));
        Assert.Equal("Restore_Unreachable", RestorePageRules.DestinationKey(DestinationStatus.Unreachable));
        Assert.Equal("Restore_MarkerMismatch", RestorePageRules.DestinationKey(DestinationStatus.MarkerMismatch));
        Assert.Equal("Restore_MarkerMismatch", RestorePageRules.DestinationKey(DestinationStatus.MarkerMissing));
    }

    [Fact]
    public void InspectKey_accepts_only_a_folder_with_a_marker()
    {
        foreach (var kind in Enum.GetValues<DestinationInspection>())
        {
            var key = RestorePageRules.InspectKey(kind);
            if (kind == DestinationInspection.HasMarker)
                Assert.Null(key);
            else
                Assert.NotNull(key);
        }
        Assert.Equal("Restore_Other_Unreachable", RestorePageRules.InspectKey(DestinationInspection.Unreachable));
        Assert.Equal("Restore_Other_MarkerCorrupt", RestorePageRules.InspectKey(DestinationInspection.MarkerCorrupt));
        Assert.Equal("Restore_Other_NoMarker", RestorePageRules.InspectKey(DestinationInspection.EmptyFolder));
    }

    [Fact]
    public void Rule_keys_exist_in_ja_resw()
    {
        var keys = new List<string?> { RestorePageRules.EmptyKey(0, 0), RestorePageRules.EmptyKey(1, 0) };
        foreach (var (existing, unverified) in new[] { (2, 0), (2, 1), (0, 3) })
        {
            var prompt = RestorePageRules.DescribeConflicts(existing, unverified)!;
            keys.Add(prompt.Title.Key);
            keys.AddRange(prompt.Parts.Select(p => p.Key));
        }
        keys.AddRange(Enum.GetValues<DestinationStatus>().Select(RestorePageRules.DestinationKey));
        keys.AddRange(Enum.GetValues<DestinationInspection>().Select(RestorePageRules.InspectKey));

        var ja = StringsReswParityTests.JaKeys();
        foreach (var key in keys.Where(k => k is not null).Distinct())
            Assert.Contains(key!, ja);
    }

    // ---- 結果 ----

    [Fact]
    public void ResultLevel_and_explorer_follow_the_counts()
    {
        var entry = E(null, "Docs", "a.txt");
        var ok = new RestoreResult(2, 0, []);
        var partial = new RestoreResult(1, 0, [(entry, "x")]);
        var skippedOnly = new RestoreResult(0, 1, [(entry, "x")]);
        var none = new RestoreResult(0, 0, [(entry, "x")]);

        Assert.Equal(StatusLevel.Success, RestorePageRules.ResultLevel(ok));
        Assert.Equal(StatusLevel.Warning, RestorePageRules.ResultLevel(partial));
        Assert.Equal(StatusLevel.Warning, RestorePageRules.ResultLevel(skippedOnly));
        Assert.Equal(StatusLevel.Error, RestorePageRules.ResultLevel(none));

        Assert.True(RestorePageRules.OpensExtractFolder(ok));
        Assert.False(RestorePageRules.OpensExtractFolder(none));
    }
}
