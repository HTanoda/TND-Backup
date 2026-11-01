using TNDBackup.Core.Destination;
using TNDBackup.Core.Scheduling;
using TNDBackup.Core.Settings;
using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

/// <summary>設定画面の判断のうち画面に依存しないもの (SettingsPageRules)。画面のプロジェクトはテストから参照できない。</summary>
public class SettingsPageRulesTests
{
    [Theory]
    [InlineData(DestinationInspection.HasMarker, DestinationAction.ConfirmAdopt)]
    [InlineData(DestinationInspection.EmptyFolder, DestinationAction.CreateHere)]
    [InlineData(DestinationInspection.NonEmptyFolder, DestinationAction.ConfirmSubfolder)]
    [InlineData(DestinationInspection.Unreachable, DestinationAction.RefuseUnreachable)]
    [InlineData(DestinationInspection.NotAFolder, DestinationAction.RefuseNotAFolder)]
    [InlineData(DestinationInspection.MarkerCorrupt, DestinationAction.RefuseMarkerCorrupt)]
    public void ForInspection_maps_each_kind(DestinationInspection kind, DestinationAction expected)
        => Assert.Equal(expected, SettingsPageRules.ForInspection(kind));

    [Fact]
    public void ForInspection_only_writes_without_asking_for_an_empty_folder()
    {
        // 確認なしで目印を作る (書き込む) のは空のフォルダーだけ。
        var silentWrites = Enum.GetValues<DestinationInspection>()
            .Where(k => SettingsPageRules.ForInspection(k) == DestinationAction.CreateHere)
            .ToList();
        Assert.Equal([DestinationInspection.EmptyFolder], silentWrites);
    }

    const string DataRoot = @"C:\Users\u\AppData\Local\TND\TNDBackup";

    [Theory]
    [InlineData(@"E:\Backup", DestinationPathCheck.Ok)]
    [InlineData(@"C:\Users\u\AppData\Local\TND\TNDBackup", DestinationPathCheck.OverlapsDataRoot)]
    [InlineData(@"c:\users\u\appdata\local\tnd\tndbackup\", DestinationPathCheck.OverlapsDataRoot)]
    [InlineData(@"C:\Users\u\AppData\Local\TND\TNDBackup\logs", DestinationPathCheck.OverlapsDataRoot)]
    [InlineData(@"C:\Users\u\AppData\Local", DestinationPathCheck.OverlapsDataRoot)]
    [InlineData(@"C:\", DestinationPathCheck.OverlapsDataRoot)]
    [InlineData(@"C:\Users\u\AppData\Local\TND\TNDBackup2", DestinationPathCheck.Ok)]
    [InlineData(@"Backup", DestinationPathCheck.InvalidPath)]
    [InlineData(@"E:", DestinationPathCheck.InvalidPath)]
    [InlineData("", DestinationPathCheck.InvalidPath)]
    [InlineData(null, DestinationPathCheck.InvalidPath)]
    public void CheckDestinationPath_refuses_overlap_with_the_data_root(string? path, DestinationPathCheck expected)
        => Assert.Equal(expected, SettingsPageRules.CheckDestinationPath(DataRoot, path));

    [Fact]
    public void ProblemKey_exists_in_ja_resw_for_every_kind()
    {
        var ja = StringsReswParityTests.JaKeys();
        var missing = Enum.GetValues<SettingsProblemKind>()
            .Select(SettingsPageRules.ProblemKey)
            .Where(k => !ja.Contains(k))
            .ToList();
        Assert.True(missing.Count == 0, "ja に無いキー: " + string.Join(", ", missing));
    }

    [Fact]
    public void ProblemKey_is_distinct_per_kind()
    {
        var keys = Enum.GetValues<SettingsProblemKind>().Select(SettingsPageRules.ProblemKey).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void AddRefusalKey_exists_in_ja_resw_for_every_kind()
    {
        var ja = StringsReswParityTests.JaKeys();
        var missing = Enum.GetValues<SettingsProblemKind>()
            .Select(SettingsPageRules.AddRefusalKey)
            .Where(k => !ja.Contains(k))
            .ToList();
        Assert.True(missing.Count == 0, "ja に無いキー: " + string.Join(", ", missing));
    }

    [Fact]
    public void AddRefusalKey_says_why_for_the_reasons_CanAddPath_returns()
    {
        var s = BackupSettings.Default with
        {
            Sources = [new SourceSettings(Guid.NewGuid(), @"C:\Data", "Data", true, [], [])],
        };

        Assert.False(SettingsEditor.CanAddPath(s, @"c:\data\", out var dup));
        Assert.Equal("Settings_AddRefused_Duplicate", SettingsPageRules.AddRefusalKey(dup!.Value));

        Assert.False(SettingsEditor.CanAddPath(s, "relative", out var invalid));
        Assert.Equal("Settings_AddRefused_InvalidPath", SettingsPageRules.AddRefusalKey(invalid!.Value));
    }

    [Fact]
    public void FirstBlocking_skips_warnings()
    {
        var id = Guid.NewGuid();
        var problems = new List<SettingsProblem>
        {
            new(SettingsProblemKind.NestedSources, id, false),
            new(SettingsProblemKind.NoEnabledSources, null, true),
            new(SettingsProblemKind.NoDestination, null, true),
        };

        Assert.Equal(SettingsProblemKind.NoEnabledSources, SettingsPageRules.FirstBlocking(problems)!.Kind);
        Assert.Null(SettingsPageRules.FirstBlocking([new(SettingsProblemKind.NestedSources, id, false)]));
        Assert.Null(SettingsPageRules.FirstBlocking([]));
    }

    [Fact]
    public void FirstBlocking_is_null_only_when_Validate_finds_nothing_blocking()
    {
        var valid = BackupSettings.Default with
        {
            Destination = new DestinationSettings(@"E:\Backup", Guid.NewGuid()),
            Sources = [new SourceSettings(Guid.NewGuid(), @"C:\Data", "Data", true, [], [])],
        };
        Assert.Null(SettingsPageRules.FirstBlocking(SettingsEditor.Validate(valid, DataRoot)));

        var allDisabled = valid with { Sources = [valid.Sources[0] with { Enabled = false }] };
        Assert.Equal(SettingsProblemKind.NoEnabledSources,
            SettingsPageRules.FirstBlocking(SettingsEditor.Validate(allDisabled, DataRoot))!.Kind);
    }

    [Theory]
    [InlineData(@"C:\Data", @"C:\Data\sub", true)]
    [InlineData(@"C:\Data\", @"c:\data\Sub\deeper", true)]
    [InlineData(@"D:\", @"D:\x", true)]
    [InlineData(@"C:\Data", @"C:\Data", false)]
    [InlineData(@"C:\Data", @"C:\Data\", false)]
    [InlineData(@"C:\Data", @"C:\Data2\sub", false)]
    [InlineData(@"C:\Data\sub", @"C:\Data", false)]
    [InlineData(@"C:\Data", @"sub", false)]
    [InlineData(null, @"C:\Data\sub", false)]
    public void IsStrictlyInside(string? parent, string? child, bool expected)
        => Assert.Equal(expected, SettingsPageRules.IsStrictlyInside(parent, child));

    [Theory]
    [InlineData(@"C:\Users\u\Documents", @"c:\users\u\documents\", true)]
    [InlineData(@"C:\Users\u\Documents", @"C:/Users/u/Documents", true)]
    [InlineData(@"C:\Users\u\Documents", @"C:\Users\u\Documents2", false)]
    [InlineData(@"C:\Users\u\Documents", "Documents", false)]
    public void SamePath(string a, string b, bool expected)
        => Assert.Equal(expected, SettingsPageRules.SamePath(a, b));

    [Fact]
    public void ParseExcludeNames_splits_trims_and_dedupes()
    {
        var names = SettingsPageRules.ParseExcludeNames(" .venv, node_modules、__pycache__;\r\nNode_Modules ,, ", out var invalid);

        Assert.Equal([".venv", "node_modules", "__pycache__"], names);
        Assert.Empty(invalid);
    }

    [Fact]
    public void ParseExcludeNames_rejects_paths_wildcards_and_dot_names()
    {
        var names = SettingsPageRules.ParseExcludeNames(@"ok, a\b, c/d, *.tmp, .., ., x:y", out var invalid);

        Assert.Equal(["ok"], names);
        Assert.Equal([@"a\b", "c/d", "*.tmp", "..", ".", "x:y"], invalid);
    }

    [Fact]
    public void ParseExcludeNames_of_empty_text_is_empty()
    {
        Assert.Empty(SettingsPageRules.ParseExcludeNames(null, out var i1));
        Assert.Empty(i1);
        Assert.Empty(SettingsPageRules.ParseExcludeNames("  ", out var i2));
        Assert.Empty(i2);
    }

    [Fact]
    public void FormatExcludeNames_round_trips_through_Parse()
    {
        IReadOnlyList<string> names = [".venv", "node_modules", "大きい動画"];
        var text = SettingsPageRules.FormatExcludeNames(names);

        Assert.Equal(".venv, node_modules, 大きい動画", text);
        Assert.Equal(names, SettingsPageRules.ParseExcludeNames(text, out _));
    }

    [Fact]
    public void BuildTaskDefinition_uses_minutes_of_DailyAt_and_run_argument()
    {
        var d = SettingsPageRules.BuildTaskDefinition(@"C:\App\TNDBackup.exe", new ScheduleSettings("03:05", false, 20));

        Assert.Equal(new TaskDefinition(@"C:\App\TNDBackup.exe", "--run", new TimeOnly(3, 5), false), d);
        Assert.Equal(0, d.DailyAt.Second);
    }

    [Fact]
    public void BuildTaskDefinition_falls_back_to_the_default_time_like_Clamp()
    {
        var d = SettingsPageRules.BuildTaskDefinition(@"C:\App\TNDBackup.exe", new ScheduleSettings("25:99", true, 20));

        Assert.Equal(new TimeOnly(12, 0), d.DailyAt);
        Assert.Equal(SettingsStore.Clamp(BackupSettings.Default with { Schedule = new ScheduleSettings("25:99", true, 20) }).Schedule.DailyAt,
            d.DailyAt.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void DescribeSchedule_compares_the_read_back_definition_with_the_settings()
    {
        var expected = new TaskDefinition(@"C:\App\TNDBackup.exe", "--run", new TimeOnly(3, 5), true);
        var next = DateTimeOffset.Now;

        Assert.Equal(ScheduleDisplay.Registered, SettingsPageRules.DescribeSchedule(
            new ScheduledTaskStatus(TaskStatusKind.Registered, expected, next, null), expected));
        Assert.Equal(ScheduleDisplay.RegisteredDiffers, SettingsPageRules.DescribeSchedule(
            new ScheduledTaskStatus(TaskStatusKind.Registered, expected with { DailyAt = new TimeOnly(4, 0) }, next, null), expected));
        Assert.Equal(ScheduleDisplay.RegisteredDiffers, SettingsPageRules.DescribeSchedule(
            new ScheduledTaskStatus(TaskStatusKind.Registered, null, next, null), expected));
        Assert.Equal(ScheduleDisplay.NotRegistered, SettingsPageRules.DescribeSchedule(
            new ScheduledTaskStatus(TaskStatusKind.NotRegistered, null, null, null), expected));
        Assert.Equal(ScheduleDisplay.Unavailable, SettingsPageRules.DescribeSchedule(
            new ScheduledTaskStatus(TaskStatusKind.Unavailable, null, null, "access denied"), expected));
    }

    [Fact]
    public void ScheduleDiffersKey_points_at_the_register_button_only_when_it_can_be_pressed()
    {
        Assert.Equal("Schedule_Status_Differs", SettingsPageRules.ScheduleDiffersKey(canRegister: true));
        Assert.Equal("Schedule_Status_DiffersBlocked", SettingsPageRules.ScheduleDiffersKey(canRegister: false));

        var ja = System.Xml.Linq.XDocument.Load(StringsReswParityTests.ReswPath("ja"));
        string Value(string key) => ja.Root!.Elements("data").Single(e => e.Attribute("name")!.Value == key).Element("value")!.Value;
        Assert.Contains("毎日の予約を登録する", Value("Schedule_Status_Differs"));
        Assert.DoesNotContain("登録する」", Value("Schedule_Status_DiffersBlocked"));
    }

    [Fact]
    public void BrokenSettingsCopyPath_is_next_to_settings_and_uses_the_invariant_calendar()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var japanese = new System.Globalization.CultureInfo("ja-JP");
            japanese.DateTimeFormat.Calendar = new System.Globalization.JapaneseCalendar();
            System.Globalization.CultureInfo.CurrentCulture = japanese;

            var path = SettingsPageRules.BrokenSettingsCopyPath(@"C:\d\settings.json", new DateTime(2026, 11, 1, 9, 8, 7));

            Assert.Equal(@"C:\d\settings-broken-20261101-090807.json", path);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }
}
