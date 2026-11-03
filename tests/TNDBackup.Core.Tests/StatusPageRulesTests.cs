using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Notifications;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;
using TNDBackup.Core.Tests.Fakes;
using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

/// <summary>状態画面の判断のうち画面に依存しないもの (StatusPageRules と HeadlessRun.ShouldRecord)。</summary>
public class StatusPageRulesTests
{
    const string Machine = "PC-A";
    static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.FromHours(9));

    static SourceReport Src(string name, SkipReason skip = SkipReason.None, int exitCode = 1, Guid? id = null)
        => new(id ?? Guid.NewGuid(), name, skip, exitCode, null, 0, 0, null);

    static RunReport Report(RunOutcome outcome, params SourceReport[] sources)
        => new(outcome, NotRunReason.None, Now, Now, sources, 100, false);

    static RunReport NotRun(NotRunReason reason)
        => new(RunOutcome.NotRun, reason, Now, Now, Array.Empty<SourceReport>(), -1, false);

    // ---- 保存先の設定 ----

    [Fact]
    public void ClassifyDestination_tells_not_set_from_invalid_like_the_runner()
    {
        var s = BackupSettings.Default;
        Assert.Equal(DestinationConfig.NotSet, StatusPageRules.ClassifyDestination(s, Machine));
        Assert.Equal(DestinationConfig.Invalid,
            StatusPageRules.ClassifyDestination(s with { Destination = new DestinationSettings("", Guid.NewGuid()) }, Machine));
        Assert.Equal(DestinationConfig.Invalid,
            StatusPageRules.ClassifyDestination(s with { Destination = new DestinationSettings("Backup", Guid.NewGuid()) }, Machine));
        Assert.Equal(DestinationConfig.Invalid,
            StatusPageRules.ClassifyDestination(s with { Destination = new DestinationSettings(@"E:\Backup", Guid.NewGuid()) }, @"a\b"));
        Assert.Equal(DestinationConfig.Ok,
            StatusPageRules.ClassifyDestination(s with { Destination = new DestinationSettings(@"E:\Backup", Guid.NewGuid()) }, Machine));
    }

    [Fact]
    public void DestinationConfigKey_is_distinct_and_in_ja_resw_for_unusable_settings()
    {
        var ja = StringsReswParityTests.JaKeys();
        var notSet = StatusPageRules.DestinationConfigKey(DestinationConfig.NotSet);
        var invalid = StatusPageRules.DestinationConfigKey(DestinationConfig.Invalid);
        Assert.NotNull(notSet);
        Assert.NotNull(invalid);
        Assert.NotEqual(notSet, invalid);
        Assert.Contains(notSet!, ja);
        Assert.Contains(invalid!, ja);
        Assert.Null(StatusPageRules.DestinationConfigKey(DestinationConfig.Ok));
    }

    // ---- 最終成功 ----

    [Theory]
    [InlineData(0, "Status_Ago_Minutes", 0, false)]
    [InlineData(59, "Status_Ago_Minutes", 59, false)]
    [InlineData(60, "Status_Ago_Hours", 1, false)]
    [InlineData(24 * 60 - 1, "Status_Ago_Hours", 23, false)]
    [InlineData(24 * 60, "Status_Ago_Days", 1, false)]
    [InlineData(48 * 60, "Status_Ago_Days", 2, false)]
    [InlineData(48 * 60 + 1, "Status_Ago_Days", 2, true)]
    [InlineData(10 * 24 * 60, "Status_Ago_Days", 10, true)]
    [InlineData(-30, "Status_Ago_Minutes", 0, false)]
    public void DescribeLastSuccess_uses_minutes_hours_days_and_turns_stale_after_48_hours(
        int minutesAgo, string key, long value, bool stale)
    {
        var t = StatusPageRules.DescribeLastSuccess(Now.AddMinutes(-minutesAgo), Now);
        Assert.Equal(new RelativeTime(key, value, stale), t);
    }

    [Fact]
    public void DescribeLastSuccess_never_is_not_stale()
    {
        Assert.Equal(new RelativeTime("Status_LastSuccess_Never", 0, false), StatusPageRules.DescribeLastSuccess(null, Now));
        Assert.Equal("Status_SourceLastSuccess_Never", StatusPageRules.DescribeSourceLastSuccess(null, Now).Key);
    }

    [Fact]
    public void Every_key_the_rules_return_exists_in_ja_resw()
    {
        var ja = StringsReswParityTests.JaKeys();
        var keys = new List<string>
        {
            StatusPageRules.DescribeLastSuccess(null, Now).Key,
            StatusPageRules.DescribeSourceLastSuccess(null, Now).Key,
        };
        foreach (var minutes in new[] { 1, 90, 3000 })
            keys.Add(StatusPageRules.DescribeLastSuccess(Now.AddMinutes(-minutes), Now).Key);
        foreach (var status in Enum.GetValues<DestinationStatus>())
            keys.Add(StatusPageRules.DescribeDestination(status, null, Now).Key);
        keys.AddRange(StatusPageRules.DescribeCleanup(1, 1, 1).Select(l => l.Key));
        keys.AddRange(Enum.GetValues<DestinationConfig>().Select(StatusPageRules.DestinationConfigKey).OfType<string>());
        keys.Add(StatusPageRules.GuardHintKey(Report(RunOutcome.Success)));
        keys.Add(StatusPageRules.GuardHintKey(Report(RunOutcome.Success) with { DryRun = true }));
        keys.AddRange(RemnantCases().Select(c => c.Key).OfType<string>());
        keys.Add(SettingsPageRules.ScheduleDiffersKey(true));
        keys.Add(SettingsPageRules.ScheduleDiffersKey(false));

        var missing = keys.Where(k => !ja.Contains(k)).ToList();
        Assert.True(missing.Count == 0, "ja に無いキー: " + string.Join(", ", missing));
    }

    /// <summary>
    /// 除外の残りの欄のすべての場合: <see cref="RemnantScanState"/> の全値 × (見つかった数, 確かめられなかった対象の数) の代表の組。
    /// 手書きの一覧にしない (状態やキーを足したときに、ここへの足し忘れで FormatArgs の腕の抜けを見逃さないため)。
    /// 件数は 4 と 2 (文に入ったことを見分けるため、ほかの数字と重ならない値)。
    /// </summary>
    static IEnumerable<StatusPageRules.RemnantSummary> RemnantCases() =>
        from state in Enum.GetValues<RemnantScanState>()
        from counts in new[] { (Found: 0, Unchecked: 0), (Found: 4, Unchecked: 0), (Found: 0, Unchecked: 2), (Found: 4, Unchecked: 2) }
        select StatusPageRules.DescribeRemnants(state, counts.Found, counts.Unchecked);

    [Fact]
    public void RemnantCases_cover_every_key_DescribeRemnants_returns()
    {
        // 列挙が狭まっていないこと (文を出す 6 つのキーと、何も出さない null)。
        var keys = RemnantCases().Select(c => c.Key).Distinct().ToHashSet();
        Assert.Equal(7, keys.Count);
        Assert.Contains(null, keys);
    }

    /// <summary>ja の文の {n} の数 (いちばん大きい番号 + 1)。</summary>
    static int PlaceholderCount(string text)
        => System.Text.RegularExpressions.Regex.Matches(text, @"\{(\d+)\}")
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1)
            .DefaultIfEmpty(0).Max();

    [Fact]
    public void FormatArgs_fill_every_placeholder_of_the_ja_text_with_the_counts_and_the_log_dir()
    {
        const string log = @"C:\LOGDIR";
        foreach (var summary in RemnantCases())
        {
            if (summary.Key is null)
            {
                // 何も出さない (まだ調べていない)。引数も無い。
                Assert.Empty(summary.FormatArgs(log));
                continue;
            }

            var text = JaValue(summary.Key);
            var args = summary.FormatArgs(log);
            Assert.True(args.Length == PlaceholderCount(text), $"{summary.Key}: 引数 {args.Length} 個、文の {{n}} {PlaceholderCount(text)} 個");
            var formatted = string.Format(CultureInfo.InvariantCulture, text, args);
            if (summary.Count > 0)
                Assert.Contains("4", formatted);
            if (summary.Unchecked > 0)
                Assert.Contains("2", formatted);
            if (text.Contains("ログ", StringComparison.Ordinal))
                Assert.Contains(log, formatted);
        }

        foreach (var line in StatusPageRules.DescribeCleanup(3, 5, 7))
        {
            var text = JaValue(line.Key);
            var args = line.FormatArgs(log);
            Assert.True(args.Length == PlaceholderCount(text), $"{line.Key}: 引数 {args.Length} 個、文の {{n}} {PlaceholderCount(text)} 個");
            var formatted = string.Format(CultureInfo.InvariantCulture, text, args);
            Assert.Contains(line.Count.ToString(CultureInfo.InvariantCulture), formatted);
            if (text.Contains("ログ", StringComparison.Ordinal))
                Assert.Contains(log, formatted);
        }
    }

    // ---- 保存先の状態 ----

    [Fact]
    public void DescribeDestination_maps_each_status_to_a_level()
    {
        Assert.Equal(StatusLevel.Normal, StatusPageRules.DescribeDestination(DestinationStatus.Ok, null, Now).Level);
        Assert.Equal(StatusLevel.Warning, StatusPageRules.DescribeDestination(DestinationStatus.Unreachable, null, Now).Level);
        Assert.Equal(StatusLevel.Error, StatusPageRules.DescribeDestination(DestinationStatus.MarkerMissing, null, Now).Level);
        Assert.Equal(StatusLevel.Error, StatusPageRules.DescribeDestination(DestinationStatus.MarkerMismatch, null, Now).Level);
        var keys = Enum.GetValues<DestinationStatus>().Select(s => StatusPageRules.DescribeDestination(s, null, Now).Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    // 日付の切り出しは LocalDateTime を使うので、テストの時刻もこの PC の現地時刻で作る。
    static DateTimeOffset LocalNoon(int month, int day)
    {
        var local = new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    [Fact]
    public void MissingDays_counts_calendar_days_including_today()
    {
        var now = LocalNoon(11, 1);
        Assert.Equal(1, StatusPageRules.MissingDays(null, now));
        Assert.Equal(1, StatusPageRules.MissingDays(LocalNoon(11, 1).AddHours(-11), now));
        Assert.Equal(2, StatusPageRules.MissingDays(LocalNoon(10, 31), now));
        Assert.Equal(8, StatusPageRules.MissingDays(LocalNoon(10, 25), now));
        Assert.Equal(1, StatusPageRules.MissingDays(LocalNoon(11, 3), now)); // 時計が戻った
        Assert.Equal(5, StatusPageRules.DescribeDestination(DestinationStatus.Unreachable, LocalNoon(10, 28), now).Days);
    }

    [Theory]
    [InlineData(10, 31)]
    [InlineData(10, 25)]
    [InlineData(9, 30)]
    public void MissingDays_agrees_with_the_notification_rule(int month, int day)
    {
        // 画面の「見つかりません (N 日)」と通知の日数が食い違わないこと (同じ数え方を 2 か所に持っているため固定する)。
        var now = LocalNoon(11, 1);
        var since = LocalNoon(month, day);
        var settings = BackupSettings.Default with { Notifications = new NotificationSettings(true, 1) };
        var state = new RunState(null, now, RunOutcome.NotRun, since, 1, [], null);
        var alerts = NotificationPolicy.Decide(settings, NotRun(NotRunReason.DestinationUnreachable), state,
            DateOnly.FromDateTime(now.LocalDateTime));
        var alert = Assert.Single(alerts, a => a.Kind == AlertKind.DestinationMissing);

        Assert.Equal(alert.Days, StatusPageRules.MissingDays(since, now));
    }

    [Fact]
    public void FreeSpaceText_reads_negative_as_unknown_not_zero()
    {
        Assert.Equal("不明", StatusPageRules.FreeSpaceText(DestinationCheck.UnknownFreeBytes, "不明"));
        Assert.Equal("0.0 MB", StatusPageRules.FreeSpaceText(0, "不明"));
        Assert.Equal("2.0 GB", StatusPageRules.FreeSpaceText(2L * 1024 * 1024 * 1024, "不明"));
    }

    // ---- 退避の日数 ----

    [Theory]
    [InlineData("20261101", true)]
    [InlineData("20260229", false)]
    [InlineData("20261301", false)]
    [InlineData("2026110", false)]
    [InlineData("202611011", false)]
    [InlineData("notes", false)]
    [InlineData(null, false)]
    public void IsDayFolderName_accepts_only_real_yyyyMMdd_dates(string? name, bool expected)
        => Assert.Equal(expected, StatusPageRules.IsDayFolderName(name));

    [Fact]
    public void IsDayFolderName_reads_the_western_calendar_on_a_japanese_era_culture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            var ja = new CultureInfo("ja-JP");
            ja.DateTimeFormat.Calendar = new JapaneseCalendar();
            CultureInfo.CurrentCulture = ja;
            Assert.True(StatusPageRules.IsDayFolderName("20261101"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void CountDayFolders_counts_only_day_folders_directly_under_deleted()
    {
        var deleted = Path.Combine(TestDir.New(), "_deleted");
        for (var d = 1; d <= 12; d++)
            Directory.CreateDirectory(Path.Combine(deleted, $"202610{d:00}"));
        Directory.CreateDirectory(Path.Combine(deleted, "notes"));
        Directory.CreateDirectory(Path.Combine(deleted, "20261001", "20261002")); // 入れ子は数えない
        File.WriteAllText(Path.Combine(deleted, "20261031"), "file");           // ファイルは数えない

        Assert.Equal(12, StatusPageRules.CountDayFolders(deleted));
    }

    [Fact]
    public void CountDayFolders_missing_deleted_is_zero()
        => Assert.Equal(0, StatusPageRules.CountDayFolders(Path.Combine(TestDir.New(), "nothing", "_deleted")));

    [Fact]
    public void CountDayFolders_unreachable_is_unknown_not_zero()
    {
        Assert.Null(StatusPageRules.CountDayFolders(@"X:\d\_deleted", _ => throw new UnauthorizedAccessException()));
        Assert.Null(StatusPageRules.CountDayFolders(@"X:\d\_deleted", _ => throw new IOException("network")));
        Assert.Equal(0, StatusPageRules.CountDayFolders(@"X:\d\_deleted", _ => throw new DirectoryNotFoundException()));
        Assert.Null(StatusPageRules.CountDayFolders(@"X:\d\_deleted", _ => Throwing()));
    }

    static IEnumerable<string?> Throwing()
    {
        yield return "20261101";
        throw new IOException("切断"); // 列挙の途中で切れた
    }

    // ---- 削除の前の振り分け ----

    const string Root = @"C:\Dest\PC-A";

    [Theory]
    [InlineData(@"C:\Dest\PC-A\Old", true)]
    [InlineData(@"c:\dest\pc-a\Docs\a\node_modules", true)]
    [InlineData(@"C:\Dest\PC-A\Docs\_deleted", false)]
    [InlineData(@"C:\Dest\PC-A\Docs\_DELETED.", false)]
    [InlineData(@"C:\Dest\PC-A\Docs\x\_deleted \y", false)]
    [InlineData(@"C:\Dest\PC-A\.tndbackup", false)]
    [InlineData(@"C:\Dest\PC-A\_deleted\20261101", false)]
    [InlineData(@"C:\Dest\PC-A", false)]
    [InlineData(@"C:\Dest\PC-A\", false)]
    [InlineData(@"C:\Dest\PC-AB\Old", false)]
    [InlineData(@"C:\Dest\Other\Old", false)]
    [InlineData(@"C:\Dest\PC-A\Docs\\x", false)]
    public void PartitionForDelete_keeps_out_what_Delete_refuses(string path, bool deletable)
    {
        var (ok, refused) = StatusPageRules.PartitionForDelete(Root, [path]);
        Assert.Equal(deletable ? [path] : Array.Empty<string>(), ok);
        Assert.Equal(deletable ? Array.Empty<string>() : [path], refused);
    }

    [Theory]
    [InlineData(@"C:\Dest\x\..\PC-A\Old", true)]   // そのままの綴りの配下
    [InlineData(@"C:\Dest\PC-A\Old", true)]        // 正規化した綴りの配下 (Delete も受け付ける)
    [InlineData(@"C:\Dest\PC-A\a|b", false)]       // 名前に使えない文字
    [InlineData(@"\\?\C:\Dest\PC-A\Old", false)]  // \\?\ 表記
    public void PartitionForDelete_also_accepts_the_normalized_machine_root_like_Delete(string path, bool deletable)
    {
        var (ok, refused) = StatusPageRules.PartitionForDelete(@"C:\Dest\x\..\PC-A", [path]);
        Assert.Equal(deletable ? [path] : Array.Empty<string>(), ok);
        Assert.Equal(deletable ? Array.Empty<string>() : [path], refused);
    }

    [Fact]
    public void PartitionForDelete_agrees_with_Delete_when_the_destination_path_is_not_normalized()
    {
        var parent = TestDir.New();
        var dest = Path.Combine(parent, "x", "..", "dest");
        var layout = new DestinationLayout(dest, Machine);
        var normalizedRoot = Path.Combine(parent, "dest", Machine);
        var candidates = new[]
        {
            Path.Combine(layout.MachineRoot, "Old"),
            Path.Combine(normalizedRoot, "Old2"),
            Path.Combine(normalizedRoot, "_deleted", "20261101"),
        };

        var (ok, refused) = StatusPageRules.PartitionForDelete(layout.MachineRoot, candidates);
        Assert.Equal(2, ok.Count);
        var cleanup = new MirrorCleanup(new NullLogger());
        var settings = new DestinationSettings(dest, Guid.NewGuid());
        foreach (var path in ok)
            Assert.Throws<MarkerVerificationException>(() => cleanup.Delete(settings, Machine, [path]));
        foreach (var path in refused)
            Assert.Throws<ArgumentException>(() => cleanup.Delete(settings, Machine, [path]));
    }

    [Fact]
    public void Cleanup_skipped_text_speaks_of_places_that_cannot_be_deleted()
    {
        Assert.Contains("削除できない場所", JaValue("Status_Cleanup_Skipped"));
    }

    static string JaValue(string key)
        => System.Xml.Linq.XDocument.Load(StringsReswParityTests.ReswPath("ja")).Root!.Elements("data")
            .Single(e => e.Attribute("name")!.Value == key).Element("value")!.Value;

    // ---- 整理の候補の世代 ----

    static BackupSettings CleanupSettings() => BackupSettings.Default with
    {
        Destination = new DestinationSettings(@"E:\Backup", Guid.NewGuid()),
        Sources =
        [
            new SourceSettings(Guid.NewGuid(), @"C:\Docs", "Docs", true, ["node_modules"], [@"C:\Docs\tmp"]),
            new SourceSettings(Guid.NewGuid(), @"C:\Pics", "Pics", true, [], []),
        ],
    };

    [Fact]
    public void CleanupGeneration_is_stable_for_the_same_settings_and_ignores_source_order_and_unrelated_items()
    {
        var s = CleanupSettings();
        var g = StatusPageRules.CleanupGeneration(s);

        Assert.Equal(g, StatusPageRules.CleanupGeneration(s with { Sources = s.Sources.Reverse().ToList() }));
        Assert.Equal(g, StatusPageRules.CleanupGeneration(s with { Theme = "dark", RetentionDays = 7 }));
        Assert.Equal(g, StatusPageRules.CleanupGeneration(s with { Theme = "light" }));
    }

    [Fact]
    public void CleanupGeneration_changes_with_destination_sources_and_exclusions()
    {
        var s = CleanupSettings();
        var g = StatusPageRules.CleanupGeneration(s);
        var docs = s.Sources[0];

        string[] changed =
        [
            StatusPageRules.CleanupGeneration(s with { Destination = new DestinationSettings(@"F:\Backup", Guid.NewGuid()) }),
            StatusPageRules.CleanupGeneration(s with { Sources = [s.Sources[0]] }),
            StatusPageRules.CleanupGeneration(s with { Sources = [docs with { DisplayName = "Docs2" }, s.Sources[1]] }),
            StatusPageRules.CleanupGeneration(s with { Sources = [docs with { Path = @"C:\Docs2" }, s.Sources[1]] }),
            StatusPageRules.CleanupGeneration(s with { Sources = [docs with { ExcludeDirNames = [] }, s.Sources[1]] }),
            StatusPageRules.CleanupGeneration(s with { Sources = [docs with { ExcludePaths = [] }, s.Sources[1]] }),
        ];

        Assert.All(changed, c => Assert.NotEqual(g, c));
        Assert.Equal(changed.Length, changed.Distinct().Count());
    }

    [Fact]
    public void CleanupAffecting_ignores_saves_of_theme_retention_and_notifications()
    {
        var s = CleanupSettings();
        Assert.False(StatusPageRules.CleanupAffecting(s, s with { Theme = "dark" }));
        Assert.False(StatusPageRules.CleanupAffecting(s, s with { RetentionDays = 7 }));
        Assert.False(StatusPageRules.CleanupAffecting(s,
            s with { Notifications = BackupSettings.Default.Notifications with { OnFailure = false, OnDestinationMissingDays = 9 } }));
        Assert.False(StatusPageRules.CleanupAffecting(s, s with { Sources = s.Sources.Reverse().ToList() }));
        Assert.False(StatusPageRules.CleanupAffecting(s, s with { Sources = [s.Sources[0] with { Enabled = false }, s.Sources[1]] }));
    }

    [Fact]
    public void CleanupAffecting_is_true_when_destination_sources_or_exclusions_change()
    {
        var s = CleanupSettings();
        var docs = s.Sources[0];
        Assert.True(StatusPageRules.CleanupAffecting(s, s with { Destination = new DestinationSettings(@"F:\Backup", Guid.NewGuid()) }));
        Assert.True(StatusPageRules.CleanupAffecting(s, s with { Sources = [s.Sources[0]] }));
        Assert.True(StatusPageRules.CleanupAffecting(s, s with { Sources = [docs with { ExcludeDirNames = ["bin"] }, s.Sources[1]] }));
        Assert.True(StatusPageRules.CleanupAffecting(s, s with { Sources = [docs with { ExcludePaths = [] }, s.Sources[1]] }));
        Assert.True(StatusPageRules.CleanupAffecting(s, s with { Sources = [docs with { DisplayName = "Docs2" }, s.Sources[1]] }));
    }

    // ---- 除外の残りの欄 ----

    [Fact]
    public void DescribeRemnants_says_none_only_when_every_source_was_checked()
    {
        Assert.Equal(new StatusPageRules.RemnantSummary(null, 0, 0), StatusPageRules.DescribeRemnants(RemnantScanState.NotScanned, 0, 0));
        Assert.Equal("Status_Remnants_ScanFailed", StatusPageRules.DescribeRemnants(RemnantScanState.Failed, 0, 0).Key);
        Assert.Equal("Status_Remnants_Stale", StatusPageRules.DescribeRemnants(RemnantScanState.Stale, 3, 0).Key);
        Assert.Equal(new StatusPageRules.RemnantSummary("Status_Remnants_None", 0, 0), StatusPageRules.DescribeRemnants(RemnantScanState.Done, 0, 0));
        Assert.Equal(new StatusPageRules.RemnantSummary("Status_Remnants_Count", 2, 0), StatusPageRules.DescribeRemnants(RemnantScanState.Done, 2, 0));
        Assert.Equal(new StatusPageRules.RemnantSummary("Status_Remnants_PartialNone", 0, 1), StatusPageRules.DescribeRemnants(RemnantScanState.Done, 0, 1));
        Assert.Equal(new StatusPageRules.RemnantSummary("Status_Remnants_PartialCount", 2, 1), StatusPageRules.DescribeRemnants(RemnantScanState.Done, 2, 1));
    }

    [Fact]
    public void CountRemnantScan_counts_unchecked_per_source_not_per_folder_and_keeps_found_paths()
    {
        var tally = StatusPageRules.CountRemnantScan(
        [
            new RemnantScan([@"M\A\x", @"M\A\y"], 0), // すべて確かめた: 2 個
            new RemnantScan([@"M\B\z"], 3),           // 3 つのフォルダーを確かめられなかった: 対象 1 件 (3 件ではない)。見つかった 1 個は数える
            null,                                     // 対象そのものを調べられなかった: 対象 1 件
            new RemnantScan([], 0),                   // すべて確かめて、残りは無い
        ]);

        Assert.Equal([@"M\A\x", @"M\A\y", @"M\B\z"], tally.Paths);
        Assert.Equal(3, tally.Found);
        Assert.Equal(2, tally.UncheckedSources);

        var none = StatusPageRules.CountRemnantScan([]);
        Assert.Empty(none.Paths);
        Assert.Equal(0, none.UncheckedSources);
    }

    [Fact]
    public void Remnant_texts_exist_and_the_failed_and_partial_ones_do_not_say_none_were_found()
    {
        var ja = StringsReswParityTests.JaKeys();
        foreach (var key in new[] { "Status_Remnants_ScanFailed", "Status_Remnants_Stale", "Status_Remnants_None", "Status_Remnants_Count",
                     "Status_Remnants_PartialNone", "Status_Remnants_PartialCount" })
            Assert.Contains(key, ja);

        Assert.DoesNotContain("見つかりませんでした", JaValue("Status_Remnants_ScanFailed"));
        Assert.Contains("確かめられませんでした", JaValue("Status_Remnants_PartialNone"));
        Assert.Contains("確かめられませんでした", JaValue("Status_Remnants_PartialCount"));

        // 数は「確かめきれなかった対象」の数 (対象の一部のフォルダーだけを一覧できなかった場合も 1 件と数える)。
        // 一部だけ確かめた対象にも当たる言い方にする (「確かめられた対象には…」と対象単位で言い切らない)。
        Assert.Contains("一部または全部", JaValue("Status_Remnants_PartialNone"));
        Assert.Contains("一部または全部", JaValue("Status_Remnants_PartialCount"));
        Assert.DoesNotContain("確かめられた対象には", JaValue("Status_Remnants_PartialNone"));
    }

    // ---- ウインドウの大きさ ----

    [Fact]
    public void FitWindowSize_caps_the_scaled_size_at_the_work_area()
    {
        // 1366x768 の 150%: 作業領域 1366x728。既定 1040x720 → 1560x1080 は収まらない。
        Assert.Equal((1366, 728), StatusPageRules.FitWindowSize(1040, 720, 1.5, 1366, 728));
        Assert.Equal((1350, 728), StatusPageRules.FitWindowSize(900, 600, 1.5, 1366, 728));
        // 収まるときはそのまま。作業領域が分からないときも。
        Assert.Equal((1300, 900), StatusPageRules.FitWindowSize(1040, 720, 1.25, 2560, 1400));
        Assert.Equal((1300, 900), StatusPageRules.FitWindowSize(1040, 720, 1.25, 0, 0));
    }

    [Fact]
    public void CenterInWorkArea_never_goes_above_or_left_of_the_work_area()
    {
        Assert.Equal((130, 40), StatusPageRules.CenterInWorkArea(0, 0, 1300, 900, 1040, 820));
        Assert.Equal((1920, 0), StatusPageRules.CenterInWorkArea(1920, 0, 1366, 728, 1560, 1080));
        Assert.Equal((-1366, 20), StatusPageRules.CenterInWorkArea(-1366, 20, 1366, 728, 1366, 728));
    }

    [Fact]
    public void PartitionForDelete_agrees_with_MirrorCleanup_Delete_validation()
    {
        // Deletable はすべて Delete のパスの検証を通り (目印の照合まで進む)、Protected はすべて検証で断られる (ArgumentException)。
        // 目印を作らない保存先なので、どちらの場合も何も消えない。
        var dest = Path.Combine(TestDir.New(), "dest");
        var layout = new DestinationLayout(dest, Machine);
        var root = layout.MachineRoot;
        var candidates = new[]
        {
            Path.Combine(root, "Old"),
            Path.Combine(root, "Docs", "node_modules"),
            Path.Combine(root, "Docs", "_deleted"),
            Path.Combine(root, "Docs", "_deleted."),
            Path.Combine(root, ".tndbackup"),
            Path.Combine(root, "_deleted", "20261101"),
            root,
            Path.Combine(dest, "PC-B", "Old"),
        };
        var (ok, refused) = StatusPageRules.PartitionForDelete(root, candidates);
        Assert.Equal(2, ok.Count);
        var cleanup = new MirrorCleanup(new NullLogger());
        var settings = new DestinationSettings(dest, Guid.NewGuid());

        foreach (var path in ok)
            Assert.Throws<MarkerVerificationException>(() => cleanup.Delete(settings, Machine, [path]));
        foreach (var path in refused)
            Assert.Throws<ArgumentException>(() => cleanup.Delete(settings, Machine, [path]));
    }

    // ---- 整理の結果 ----

    [Fact]
    public void DescribeCleanup_always_says_how_many_were_deleted_and_adds_failures_and_skips()
    {
        Assert.Equal([new CleanupLine("Status_Cleanup_Deleted", 3)], StatusPageRules.DescribeCleanup(3, 0, 0));
        Assert.Equal([new CleanupLine("Status_Cleanup_Deleted", 1), new CleanupLine("Status_Cleanup_Failures", 2)],
            StatusPageRules.DescribeCleanup(1, 2, 0));
        Assert.Equal([new CleanupLine("Status_Cleanup_Deleted", 0), new CleanupLine("Status_Cleanup_Skipped", 1)],
            StatusPageRules.DescribeCleanup(0, 0, 1));
        Assert.Equal(3, StatusPageRules.DescribeCleanup(1, 1, 1).Count);
    }

    [Fact]
    public void Cleanup_failure_text_does_not_claim_only_could_not_delete()
    {
        // Failures には「消えたことを確認できなかった」も入るので、文はその両方を言う。
        var ja = System.Xml.Linq.XDocument.Load(StringsReswParityTests.ReswPath("ja"));
        var text = ja.Root!.Elements("data").Single(e => e.Attribute("name")!.Value == "Status_Cleanup_Failures").Element("value")!.Value;
        Assert.Contains("確認できませんでした", text);
        Assert.Contains("{1}", text);
    }

    [Theory]
    [InlineData(0, 0, StatusLevel.Success)]
    [InlineData(1, 0, StatusLevel.Warning)]
    [InlineData(0, 1, StatusLevel.Warning)]
    public void CleanupLevel_warns_on_failures_or_skips(int failures, int skipped, StatusLevel expected)
        => Assert.Equal(expected, StatusPageRules.CleanupLevel(failures, skipped));

    // ---- 実行の結果 ----

    [Fact]
    public void ShouldRecord_skips_dry_runs_and_another_run_in_progress()
    {
        Assert.True(HeadlessRun.ShouldRecord(Report(RunOutcome.Success)));
        Assert.True(HeadlessRun.ShouldRecord(Report(RunOutcome.Failed)));
        Assert.True(HeadlessRun.ShouldRecord(NotRun(NotRunReason.DestinationUnreachable)));
        Assert.False(HeadlessRun.ShouldRecord(Report(RunOutcome.Success) with { DryRun = true }));
        Assert.False(HeadlessRun.ShouldRecord(NotRun(NotRunReason.AnotherRunInProgress)));
    }

    [Fact]
    public void OffersGuardOverride_only_when_a_source_was_guard_blocked()
    {
        Assert.False(StatusPageRules.OffersGuardOverride(null));
        Assert.False(StatusPageRules.OffersGuardOverride(Report(RunOutcome.SuccessWithWarnings, Src("Docs", SkipReason.SourceMissing))));
        Assert.True(StatusPageRules.OffersGuardOverride(Report(RunOutcome.SuccessWithWarnings,
            Src("Docs", exitCode: 0), Src("Pictures", SkipReason.GuardBlocked))));
    }

    [Fact]
    public void OffersGuardOverride_never_for_a_dry_run_report()
    {
        // お試しの結果から「このまま実行」(歯止めを外した本番) を出さない (設計書 §6.3: 前回の本番の報告に歯止めがあるときだけ)。
        var guarded = Report(RunOutcome.SuccessWithWarnings, Src("Docs", exitCode: 0), Src("Pictures", SkipReason.GuardBlocked));

        Assert.False(StatusPageRules.OffersGuardOverride(guarded with { DryRun = true }));
        Assert.True(StatusPageRules.OffersGuardOverride(guarded));
        Assert.False(StatusPageRules.OffersGuardOverride(Report(RunOutcome.Success, Src("Docs", exitCode: 0))));
    }

    [Fact]
    public void GuardHintKey_does_not_point_a_dry_run_at_the_override_button()
    {
        var guarded = Report(RunOutcome.SuccessWithWarnings, Src("Pictures", SkipReason.GuardBlocked));

        Assert.Equal("Status_GuardHint", StatusPageRules.GuardHintKey(guarded));
        Assert.Equal("Status_GuardHint_DryRun", StatusPageRules.GuardHintKey(guarded with { DryRun = true }));

        var ja = System.Xml.Linq.XDocument.Load(StringsReswParityTests.ReswPath("ja"));
        string Value(string key) => ja.Root!.Elements("data").Single(e => e.Attribute("name")!.Value == key).Element("value")!.Value;
        Assert.Contains("このまま実行", Value("Status_GuardHint"));
        Assert.DoesNotContain("このまま実行", Value("Status_GuardHint_DryRun"));
        Assert.Contains("今すぐバックアップ", Value("Status_GuardHint_DryRun"));
    }

    [Theory]
    [InlineData(RunOutcome.Success, StatusLevel.Success)]
    [InlineData(RunOutcome.SuccessWithWarnings, StatusLevel.Warning)]
    [InlineData(RunOutcome.Failed, StatusLevel.Error)]
    [InlineData(RunOutcome.NotRun, StatusLevel.Warning)]
    public void ResultLevel_maps_each_outcome(RunOutcome outcome, StatusLevel expected)
        => Assert.Equal(expected, StatusPageRules.ResultLevel(Report(outcome)));

    // ---- 対象ごとの前回集計 ----

    [Fact]
    public void SourceSummaries_take_names_from_the_report_and_counts_from_state()
    {
        var docsId = Guid.NewGuid();
        var picsId = Guid.NewGuid();
        var report = Report(RunOutcome.SuccessWithWarnings,
            Src("Documents", SkipReason.SourceUnreachable, id: docsId), Src("Pictures", exitCode: 0, id: picsId));
        var lastPics = Now.AddHours(-1);
        var states = new[]
        {
            new SourceState(picsId, lastPics, 0, SkipReason.None),
            new SourceState(docsId, null, 3, SkipReason.SourceUnreachable),
            new SourceState(Guid.NewGuid(), null, 9, SkipReason.SourceMissing), // 報告に無い (無効にした) 対象は出さない
        };

        // 設定の表示名が報告と違っても (改名の後など)、報告に行があれば報告の名前と並びを使う。
        var settingsSources = new[] { new SourceSettings(docsId, @"C:\d", "Renamed"), new SourceSettings(picsId, @"C:\p", "Pictures") };

        var rows = StatusPageRules.SourceSummaries(report, states, settingsSources);

        Assert.Equal(["Documents", "Pictures"], rows.Select(r => r.DisplayName));
        Assert.Equal(3, rows[0].ConsecutiveSkips);
        Assert.True(rows[0].ShowStreak);
        Assert.Equal(lastPics, rows[1].LastSuccess);
        Assert.False(rows[1].ShowStreak);
    }

    [Fact]
    public void SourceSummaries_fall_back_to_enabled_settings_sources_when_the_report_has_no_rows()
    {
        // 間引き・保存先が見つからないなどで実行しなかった回の報告には対象の行が無い。それまでの記録を隠さない。
        var docsId = Guid.NewGuid();
        var picsId = Guid.NewGuid();
        var lastDocs = Now.AddDays(-3);
        var states = new[] { new SourceState(docsId, lastDocs, 2, SkipReason.SourceMissing) };
        var settingsSources = new[]
        {
            new SourceSettings(docsId, @"C:\d", "Documents"),
            new SourceSettings(Guid.NewGuid(), @"C:\off", "Off", Enabled: false),
            new SourceSettings(picsId, @"C:\p", "Pictures"),
        };

        foreach (var report in new RunReport?[] { NotRun(NotRunReason.Throttled), null })
        {
            var rows = StatusPageRules.SourceSummaries(report, states, settingsSources);

            Assert.Equal(["Documents", "Pictures"], rows.Select(r => r.DisplayName));
            Assert.Equal(lastDocs, rows[0].LastSuccess);
            Assert.True(rows[0].ShowStreak);
            Assert.Null(rows[1].LastSuccess);
        }
    }

    [Fact]
    public void SourceSummaries_without_state_or_report()
    {
        Assert.Empty(StatusPageRules.SourceSummaries(null, [], null));
        Assert.Empty(StatusPageRules.SourceSummaries(NotRun(NotRunReason.Throttled), [], []));
        var row = Assert.Single(StatusPageRules.SourceSummaries(Report(RunOutcome.Success, Src("Docs", exitCode: 0)), [], null));
        Assert.Null(row.LastSuccess);
        Assert.Equal(0, row.ConsecutiveSkips);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void SourceSummary_streak_starts_at_two(int skips, bool shown)
        => Assert.Equal(shown, new SourceSummary(Guid.NewGuid(), "Docs", null, skips).ShowStreak);
}
