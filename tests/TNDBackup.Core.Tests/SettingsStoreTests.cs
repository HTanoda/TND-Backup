using TNDBackup.Core.Settings;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class SettingsStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsDefault()
    {
        var s = SettingsStore.Load(Path.Combine(TestDir.New(), "settings.json"));
        Assert.Equal(1, s.SchemaVersion);
        Assert.Equal(30, s.RetentionDays);
        Assert.Equal("12:00", s.Schedule.DailyAt);
        Assert.Equal(20, s.Schedule.MinHoursBetweenRuns);
        Assert.Equal(0.5, s.BigChangeGuard.Ratio);
        Assert.Equal(100, s.BigChangeGuard.MinFiles);
        Assert.Equal(3, s.Notifications.OnDestinationMissingDays);
        Assert.Null(s.Destination);
        Assert.Empty(s.Sources);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips_AndLeavesNoTmp()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        var s = BackupSettings.Default with { RetentionDays = 45,
            Destination = new DestinationSettings(@"E:\TND Backup", Guid.NewGuid()) };
        SettingsStore.Save(path, s);
        Assert.Equal(s, SettingsStore.Load(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        Assert.Contains("\"retentionDays\": 45", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAtomic_FailedReplace_LeavesNoTmp()
    {
        // 差し替え先にフォルダーを置いて File.Move を失敗させる。一時ファイルは片付けられていること。
        var dir = TestDir.New();
        var path = Path.Combine(dir, "settings.json");
        Directory.CreateDirectory(path);
        Assert.ThrowsAny<Exception>(() => JsonFile.WriteAtomic(path, BackupSettings.Default));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void WriteAtomic_DoesNotTouchAnotherWritersTmp()
    {
        // 共有先で別の PC が書いている途中の一時ファイル (旧来の固定名) を壊さない。
        var dir = TestDir.New();
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path + ".tmp", "other writer");
        JsonFile.WriteAtomic(path, BackupSettings.Default);
        Assert.Equal("other writer", File.ReadAllText(path + ".tmp"));
        Assert.Single(Directory.GetFiles(dir, "*.tmp"));
    }

    [Theory]
    [InlineData(0, 1)] [InlineData(366, 365)] [InlineData(30, 30)]
    public void Clamp_RetentionDays(int given, int expected)
        => Assert.Equal(expected, SettingsStore.Clamp(BackupSettings.Default with { RetentionDays = given }).RetentionDays);

    [Fact]
    public void Clamp_Ratio_And_MinHours()
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with {
            BigChangeGuard = new(1.5, -1), Schedule = BackupSettings.Default.Schedule with { MinHoursBetweenRuns = 200 } });
        Assert.Equal(1.0, c.BigChangeGuard.Ratio);
        Assert.Equal(0, c.BigChangeGuard.MinFiles);
        Assert.Equal(168, c.Schedule.MinHoursBetweenRuns);
    }

    [Fact]
    public void Load_CorruptJson_ThrowsSettingsLoadException()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ not json");
        var ex = Assert.Throws<SettingsLoadException>(() => SettingsStore.Load(path));
        Assert.NotNull(ex.InnerException);
    }

    [Theory]
    [InlineData("24:00")] [InlineData("9:5")] [InlineData("abc")] [InlineData("")]
    public void Clamp_InvalidDailyAt_ResetsTo1200(string given)
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with {
            Schedule = BackupSettings.Default.Schedule with { DailyAt = given } });
        Assert.Equal("12:00", c.Schedule.DailyAt);
    }

    [Fact]
    public void Clamp_ValidDailyAt_IsKept()
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with {
            Schedule = BackupSettings.Default.Schedule with { DailyAt = "23:59" } });
        Assert.Equal("23:59", c.Schedule.DailyAt);
    }

    [Fact]
    public void Clamp_EmptyLanguageAndTheme_FallBack()
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with { Language = "", Theme = "" });
        Assert.Equal("ja", c.Language);
        Assert.Equal("system", c.Theme);
    }

    [Fact]
    public void Clamp_DropsSourcesWithoutPathOrName_AndKeepsValidOnes()
    {
        var good = new SourceSettings(Guid.NewGuid(), @"C:\Data", "Data", true, [], []);
        var noPath = good with { Id = Guid.NewGuid(), Path = "" };
        var noName = good with { Id = Guid.NewGuid(), DisplayName = "" };
        var c = SettingsStore.Clamp(BackupSettings.Default with { Sources = [good, noPath, noName] });
        Assert.Equal([good], c.Sources);
    }

    [Fact]
    public void Clamp_LogRetentionAndNotificationDays()
    {
        var c = SettingsStore.Clamp(BackupSettings.Default with {
            LogRetentionDays = 0,
            Notifications = new(true, 0) });
        Assert.Equal(1, c.LogRetentionDays);
        Assert.Equal(1, c.Notifications.OnDestinationMissingDays);

        // 上限は画面と同じ 30 日。
        var high = SettingsStore.Clamp(BackupSettings.Default with { Notifications = new(true, 31) });
        Assert.Equal(30, high.Notifications.OnDestinationMissingDays);
    }

    [Fact]
    public void Load_AppliesClamp()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ \"schemaVersion\": 1, \"retentionDays\": 9999 }");
        Assert.Equal(365, SettingsStore.Load(path).RetentionDays);
    }

    [Fact]
    public void Load_OnlySchemaVersion_EqualsDefault()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ \"schemaVersion\": 1 }");
        Assert.Equal(BackupSettings.Default, SettingsStore.Load(path));
    }

    [Fact]
    public void Load_PartialSchedule_KeepsOtherDefaults()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ \"schedule\": { \"dailyAt\": \"09:30\" } }");
        var s = SettingsStore.Load(path);
        Assert.Equal("09:30", s.Schedule.DailyAt);
        Assert.True(s.Schedule.RunAtLogon);
        Assert.Equal(20, s.Schedule.MinHoursBetweenRuns);
        Assert.Equal(BackupSettings.Default with { Schedule = s.Schedule }, s);
    }

    [Fact]
    public void Load_PartialSource_DefaultsEnabledTrueAndEmptyLists()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        var id = Guid.NewGuid();
        File.WriteAllText(path, "{ \"sources\": [ { \"id\": \"" + id + "\", \"path\": \"C:\\\\Data\", \"displayName\": \"Data\" } ] }");
        var src = Assert.Single(SettingsStore.Load(path).Sources);
        Assert.True(src.Enabled);
        Assert.Empty(src.ExcludeDirNames);
        Assert.Empty(src.ExcludePaths);
    }

    [Fact]
    public void Clamp_SchemaVersionZero_BecomesOne()
        => Assert.Equal(1, SettingsStore.Clamp(BackupSettings.Default with { SchemaVersion = 0 }).SchemaVersion);

    [Fact]
    public void Load_IsTolerantOfKeyCaseCommentsAndTrailingComma()
    {
        var path = Path.Combine(TestDir.New(), "settings.json");
        File.WriteAllText(path, "{ // comment\n \"RetentionDays\": 45, }");
        Assert.Equal(45, SettingsStore.Load(path).RetentionDays);
    }
}
