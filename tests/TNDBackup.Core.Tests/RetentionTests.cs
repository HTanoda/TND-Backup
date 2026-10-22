using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class RetentionTests
{
    [Fact]
    public void PurgeDeleted_RemovesOlderThanRetention_ByFolderName()
    {
        var root = TestDir.New();
        foreach (var d in new[] { "20260901", "20260922", "20261022", "notadate" }) Directory.CreateDirectory(Path.Combine(root, d));
        var removed = new Retention(new NullLogger()).PurgeDeleted(root, new DateOnly(2026, 10, 22), 30);
        Assert.Equal(new[] { Path.Combine(root, "20260901") }, removed);   // 09-22 はちょうど 30 日で残す
        Assert.True(Directory.Exists(Path.Combine(root, "notadate")));
    }

    [Fact]
    public void PurgeDeleted_IgnoresNamesThatAreNotExactlyEightDigitDates()
    {
        var root = TestDir.New();
        var names = new[] { "20261301", "2026091", "202609010", "20260901-x", "２０２６０９０１", "20260230" };
        foreach (var d in names) Directory.CreateDirectory(Path.Combine(root, d));
        var removed = new Retention(new NullLogger()).PurgeDeleted(root, new DateOnly(2026, 10, 22), 1);
        Assert.Empty(removed);
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void PurgeDeleted_RemovesFolderContents_IncludingReadOnlyAndLongPaths()
    {
        var root = TestDir.New();
        var day = Path.Combine(root, "20260901");
        var deep = Path.Combine(day, "Docs", new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var longFile = @"\\?\" + Path.Combine(deep, "report.txt ");
        File.WriteAllText(longFile, "v");
        var ro = Path.Combine(day, "Docs", "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);

        var removed = new Retention(new NullLogger()).PurgeDeleted(root, new DateOnly(2026, 10, 22), 30);

        Assert.Equal(new[] { day }, removed);
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public void PurgeDeleted_MissingRoot_ReturnsEmpty()
        => Assert.Empty(new Retention(new NullLogger()).PurgeDeleted(Path.Combine(TestDir.New(), "_deleted"), new DateOnly(2026, 10, 22), 30));

    [Fact]
    public void PurgeLogs_RemovesByDateInFileName_NotByTimestamp()
    {
        var logDir = TestDir.New();
        var rc = Path.Combine(logDir, "robocopy");
        Directory.CreateDirectory(rc);
        var files = new[]
        {
            Path.Combine(logDir, "app-20260901.log"),
            Path.Combine(logDir, "app-20260922.log"),
            Path.Combine(logDir, "app-20261022.log"),
            Path.Combine(logDir, "app-2026090.log"),
            Path.Combine(logDir, "other-20260901.log"),
            Path.Combine(logDir, "20260901-Docs.log"),       // robocopy 形式でも logDir 直下は対象外
            Path.Combine(rc, "20260901-Docs.log"),
            Path.Combine(rc, "20260922-Docs.log"),
            Path.Combine(rc, "20260901.log"),
            Path.Combine(rc, "app-20260901.log"),             // app 形式でも robocopy 配下は対象外
            Path.Combine(rc, "notes.log"),
        };
        foreach (var f in files) File.WriteAllText(f, "x");
        File.SetLastWriteTime(Path.Combine(logDir, "app-20261022.log"), new DateTime(2020, 1, 1));   // 更新時刻が古くても名前の日付で残す

        var removed = new Retention(new NullLogger()).PurgeLogs(logDir, new DateOnly(2026, 10, 22), 30);

        var expectedRemoved = new[] { Path.Combine(logDir, "app-20260901.log"), Path.Combine(rc, "20260901-Docs.log") };
        Assert.Equal(expectedRemoved, removed);
        foreach (var f in files)
            Assert.Equal(!expectedRemoved.Contains(f), File.Exists(f));
    }

    [Fact]
    public void PurgeLogs_MissingDirectories_ReturnsEmpty()
    {
        var logDir = TestDir.New();
        File.WriteAllText(Path.Combine(logDir, "app-20200101.log"), "x");   // robocopy フォルダーが無くても直下は消す
        Assert.Equal(new[] { Path.Combine(logDir, "app-20200101.log") }, new Retention(new NullLogger()).PurgeLogs(logDir, new DateOnly(2026, 10, 22), 30));
        Assert.Empty(new Retention(new NullLogger()).PurgeLogs(Path.Combine(logDir, "nope"), new DateOnly(2026, 10, 22), 30));
    }
}
