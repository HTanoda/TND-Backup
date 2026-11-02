using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class RetentionTests
{
    static readonly DateOnly Today = new(2026, 10, 22);

    static string NewDeletedRoot()
    {
        var root = Path.Combine(TestDir.New(), "_deleted");
        Directory.CreateDirectory(root);
        return root;
    }

    static string NewLogDir()
    {
        var logDir = Path.Combine(TestDir.New(), "logs");
        Directory.CreateDirectory(logDir);
        return logDir;
    }

    [Fact]
    public void PurgeDeleted_RemovesOlderThanRetention_ByFolderName()
    {
        var root = NewDeletedRoot();
        foreach (var d in new[] { "20260901", "20260922", "20261022", "notadate" }) Directory.CreateDirectory(Path.Combine(root, d));
        var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 30);
        Assert.Equal(new[] { Path.Combine(root, "20260901") }, removed);   // 09-22 はちょうど 30 日で残す
        Assert.True(Directory.Exists(Path.Combine(root, "notadate")));
    }

    [Fact]
    public void PurgeDeleted_IgnoresNamesThatAreNotExactlyEightDigitDates()
    {
        var root = NewDeletedRoot();
        var names = new[] { "20261301", "2026091", "202609010", "20260901-x", "２０２６０９０１", "20260230" };
        foreach (var d in names) Directory.CreateDirectory(Path.Combine(root, d));
        var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 1);
        Assert.Empty(removed);
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void PurgeDeleted_RemovesFolderContents_IncludingReadOnlyAndLongPaths()
    {
        var root = NewDeletedRoot();
        var day = Path.Combine(root, "20260901");
        var deep = Path.Combine(day, "Docs", new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var longFile = @"\\?\" + Path.Combine(deep, "report.txt ");
        File.WriteAllText(longFile, "v");
        var ro = Path.Combine(day, "Docs", "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);

        var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 30);

        Assert.Equal(new[] { day }, removed);
        Assert.Empty(Directory.GetDirectories(root));
    }

    /// <summary>
    /// 保存先のパスが非正規形 (/ 区切り、.. を含む、末尾のドット) でも、検証と同じ正規化後のパスで整理する
    /// (\\?\ を付けたパスは Win32 の正規化を受けないので、生の文字列のままだと「無い」と読んで黙って何も消さない)。
    /// </summary>
    [Theory]
    [InlineData("dotdot")]
    [InlineData("slash")]
    [InlineData("trailingdot")]
    public void PurgeDeleted_NonCanonicalRoot_StillRemovesExpiredFolders(string form)
    {
        var root = NewDeletedRoot();
        var parent = Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(Path.Combine(root, "20260901", "Docs"));
        Directory.CreateDirectory(Path.Combine(root, "20261022"));
        var given = form switch
        {
            "dotdot" => Path.Combine(parent, "x") + @"\..\_deleted",
            "slash" => root.Replace('\\', '/'),
            _ => root + ".",
        };

        var removed = new Retention(new NullLogger()).PurgeDeleted(given, Today, 30);

        Assert.Equal(new[] { Path.Combine(root, "20260901") }, removed);
        Assert.False(Directory.Exists(Path.Combine(root, "20260901")));
        Assert.True(Directory.Exists(Path.Combine(root, "20261022")));
    }

    [Fact]
    public void PurgeLogs_NonCanonicalRoot_StillRemovesExpiredFiles()
    {
        var logDir = NewLogDir();
        var rc = Path.Combine(logDir, "robocopy");
        Directory.CreateDirectory(rc);
        File.WriteAllText(Path.Combine(logDir, "app-20200101.log"), "x");
        File.WriteAllText(Path.Combine(rc, "20200101-000000-Docs-list.log"), "x");

        var removed = new Retention(new NullLogger()).PurgeLogs(logDir.Replace('\\', '/'), Today, 30);

        Assert.Equal(new[] { Path.Combine(logDir, "app-20200101.log"), Path.Combine(rc, "20200101-000000-Docs-list.log") }, removed);
        Assert.False(File.Exists(Path.Combine(logDir, "app-20200101.log")));
        Assert.False(File.Exists(Path.Combine(rc, "20200101-000000-Docs-list.log")));
    }

    [Fact]
    public void PurgeDeleted_MissingRoot_ReturnsEmpty()
        => Assert.Empty(new Retention(new NullLogger()).PurgeDeleted(Path.Combine(TestDir.New(), "_deleted"), Today, 30));

    [Fact]
    public void PurgeDeleted_MissingRoot_WarnsInsteadOfStayingSilent()
    {
        var log = new ListLogger();
        var root = Path.Combine(TestDir.New(), "_deleted");

        Assert.Empty(new Retention(log).PurgeDeleted(root, Today, 30));

        var warn = Assert.Single(log.Entries, e => e.Level == "Warn");
        Assert.Contains(root, warn.Message);
    }

    sealed class ListLogger : ILogger
    {
        public List<(string Level, string Module, string Message)> Entries { get; } = new();
        public void Info(string module, string message) => Entries.Add(("Info", module, message));
        public void Warn(string module, string message) => Entries.Add(("Warn", module, message));
        public void Error(string module, string message, Exception? ex = null) => Entries.Add(("Error", module, message));
    }

    [Fact]
    public void PurgeDeleted_RejectsRelativeRoot()
        => Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeDeleted("_deleted", Today, 30));

    [Fact]
    public void PurgeDeleted_RejectsDriveRoot()
        => Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeDeleted(Path.GetPathRoot(TestDir.New())!, Today, 30));

    [Fact]
    public void PurgeDeleted_RejectsRootNotNamedDeleted_AndDeletesNothing()
    {
        var root = TestDir.New();   // 利用者のフォルダーを取り違えて渡した想定
        Directory.CreateDirectory(Path.Combine(root, "20200101"));
        File.WriteAllText(Path.Combine(root, "20200101", "photo.jpg"), "v");

        Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeDeleted(root, Today, 30));

        Assert.True(File.Exists(Path.Combine(root, "20200101", "photo.jpg")));
    }

    [Fact]
    public void PurgeDeleted_DoesNotFollowJunctionInsideDayFolder()
    {
        var root = NewDeletedRoot();
        var outside = Path.Combine(Path.GetDirectoryName(root)!, "outside");
        Directory.CreateDirectory(outside);
        var outsideRo = Path.Combine(outside, "ro.txt");
        File.WriteAllText(outsideRo, "v");
        File.SetAttributes(outsideRo, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(outside, "plain.txt"), "v");
        var day = Path.Combine(root, "20260901");
        Directory.CreateDirectory(day);
        var ro = Path.Combine(day, "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);   // 1 回目の削除を失敗させ、読み取り専用を外す再試行を通す
        Junction.Create(Path.Combine(day, "link"), outside);

        var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 30);

        Assert.Equal(new[] { day }, removed);
        Assert.Equal("v", File.ReadAllText(Path.Combine(outside, "plain.txt")));
        Assert.Equal("v", File.ReadAllText(outsideRo));
        Assert.True((File.GetAttributes(outsideRo) & FileAttributes.ReadOnly) != 0);   // リンク先の属性も変えない
    }

    [Fact]
    public void ClearReadOnly_DoesNotEnterJunction()
    {
        // PurgeDeleted 経由では 1 回目の Directory.Delete がジャンクション自体を先に消すので、再試行の時点では残っていない。
        // 再試行の中身 (ClearReadOnly) を直接呼んで、ジャンクションが残っている場面を作る。
        var root = TestDir.New();
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "deep"));
        var outsideRo = Path.Combine(outside, "deep", "ro.txt");
        File.WriteAllText(outsideRo, "v");
        File.SetAttributes(outsideRo, FileAttributes.ReadOnly);
        var day = Path.Combine(root, "20260901");
        Directory.CreateDirectory(day);
        var ro = Path.Combine(day, "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var link = Path.Combine(day, "link");
        Junction.Create(link, outside);
        try
        {
            Retention.ClearReadOnly(@"\\?\" + day);

            Assert.Equal((FileAttributes)0, File.GetAttributes(ro) & FileAttributes.ReadOnly);
            Assert.True((File.GetAttributes(outsideRo) & FileAttributes.ReadOnly) != 0);
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void PurgeDeleted_DayFolderThatIsJunction_IsSkipped()
    {
        var root = NewDeletedRoot();
        var outside = Path.Combine(Path.GetDirectoryName(root)!, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "f.txt"), "v");
        var link = Path.Combine(root, "20260801");
        Junction.Create(link, outside);
        try
        {
            var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 30);

            Assert.Empty(removed);
            Assert.Equal("v", File.ReadAllText(Path.Combine(outside, "f.txt")));
            Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void PurgeLogs_RemovesByDateInFileName_NotByTimestamp()
    {
        var logDir = NewLogDir();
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

        var removed = new Retention(new NullLogger()).PurgeLogs(logDir, Today, 30);

        var expectedRemoved = new[] { Path.Combine(logDir, "app-20260901.log"), Path.Combine(rc, "20260901-Docs.log") };
        Assert.Equal(expectedRemoved, removed);
        foreach (var f in files)
            Assert.Equal(!expectedRemoved.Contains(f), File.Exists(f));
    }

    [Fact]
    public void PurgeLogs_MissingDirectories_ReturnsEmpty()
    {
        var logDir = NewLogDir();
        File.WriteAllText(Path.Combine(logDir, "app-20200101.log"), "x");   // robocopy フォルダーが無くても直下は消す
        Assert.Equal(new[] { Path.Combine(logDir, "app-20200101.log") }, new Retention(new NullLogger()).PurgeLogs(logDir, Today, 30));
        Assert.Empty(new Retention(new NullLogger()).PurgeLogs(Path.Combine(TestDir.New(), "logs"), Today, 30));
    }

    [Fact]
    public void PurgeLogs_RejectsRelativeRoot()
        => Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeLogs("logs", Today, 30));

    [Fact]
    public void PurgeLogs_RejectsDriveRoot()
        => Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeLogs(Path.GetPathRoot(TestDir.New())!, Today, 30));

    [Fact]
    public void PurgeLogs_RejectsRootNotNamedLogs_AndDeletesNothing()
    {
        var dir = TestDir.New();
        File.WriteAllText(Path.Combine(dir, "app-20200101.log"), "x");

        Assert.Throws<ArgumentException>(() => new Retention(new NullLogger()).PurgeLogs(dir, Today, 30));

        Assert.True(File.Exists(Path.Combine(dir, "app-20200101.log")));
    }

    [Fact]
    public void PurgeDeleted_Cancelled_StopsBeforeNextFolder()
    {
        var root = NewDeletedRoot();
        foreach (var d in new[] { "20200101", "20200102" }) Directory.CreateDirectory(Path.Combine(root, d, "Docs"));
        using var cts = new CancellationTokenSource();
        var hooked = new List<string>();
        // 1 つ目の削除の直前に取り消す (1 つ目は消え、2 つ目の削除の前で止まること)
        var retention = new Retention(new NullLogger(), p => { hooked.Add(p); cts.Cancel(); });

        Assert.Throws<OperationCanceledException>(() => retention.PurgeDeleted(root, Today, 30, cts.Token));

        Assert.Equal(new[] { Path.Combine(root, "20200101") }, hooked);
        Assert.False(Directory.Exists(Path.Combine(root, "20200101")));
        Assert.True(Directory.Exists(Path.Combine(root, "20200102")));
    }

    /// <summary>
    /// 2 件目からは各日付フォルダーの削除の直前に目印を照合し、一致しなければその件と残りを消さずに止める。
    /// 1 件目の前は照合しない (呼び出し側の CanPurgeDeleted がその直前に確かめている)。
    /// </summary>
    [Theory]
    [InlineData(new[] { "Mismatch" }, 1)]
    [InlineData(new[] { "Ok", "Mismatch" }, 2)]
    [InlineData(new[] { "Missing" }, 1)]
    public void PurgeDeleted_MarkerChangesMidway_StopsBeforeTheNextFolder(string[] results, int expectedRemoved)
    {
        var root = NewDeletedRoot();
        var days = new[] { "20200101", "20200102", "20200103" };
        foreach (var d in days) Directory.CreateDirectory(Path.Combine(root, d, "Docs"));
        var log = new ListLogger();
        var calls = 0;
        MarkerVerification Verify() => Enum.Parse<MarkerVerification>(results[calls++]);

        var removed = new Retention(log).PurgeDeleted(root, Today, 30, default, Verify);

        Assert.Equal(results.Length, calls);
        Assert.Equal(days.Take(expectedRemoved).Select(d => Path.Combine(root, d)), removed);
        foreach (var (d, i) in days.Select((d, i) => (d, i)))
            Assert.Equal(i >= expectedRemoved, Directory.Exists(Path.Combine(root, d)));
        Assert.Contains(log.Entries, e => e.Level == "Warn" && e.Message.Contains("保存先の目印が途中で一致しなくなりました"));
    }

    [Fact]
    public void PurgeDeleted_MarkerUnreadableMidway_StopsBeforeTheNextFolder()
    {
        var root = NewDeletedRoot();
        var days = new[] { "20200101", "20200102", "20200103" };
        foreach (var d in days) Directory.CreateDirectory(Path.Combine(root, d, "Docs"));
        var log = new ListLogger();
        var calls = 0;
        MarkerVerification Verify()
        {
            calls++;
            throw new IOException("切断");
        }

        var removed = new Retention(log).PurgeDeleted(root, Today, 30, default, Verify);

        Assert.Equal(1, calls);
        Assert.Equal(new[] { Path.Combine(root, "20200101") }, removed);
        Assert.False(Directory.Exists(Path.Combine(root, "20200101")));
        Assert.True(Directory.Exists(Path.Combine(root, "20200102")));
        Assert.True(Directory.Exists(Path.Combine(root, "20200103")));
        Assert.Contains(log.Entries, e => e.Level == "Warn" && e.Message.Contains("保存先の目印を途中で確かめられませんでした"));
    }

    [Fact]
    public void PurgeDeleted_MarkerStaysOk_RemovesAllExpired_AndChecksBeforeEachButTheFirst()
    {
        var root = NewDeletedRoot();
        foreach (var d in new[] { "20200101", "20200102", "20200103" }) Directory.CreateDirectory(Path.Combine(root, d));
        var calls = 0;

        var removed = new Retention(new NullLogger()).PurgeDeleted(root, Today, 30, default, () => { calls++; return MarkerVerification.Ok; });

        Assert.Equal(3, removed.Count);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void PurgeLogs_Cancelled_StopsBeforeNextFile()
    {
        var dir = NewLogDir();
        foreach (var f in new[] { "app-20200101.log", "app-20200102.log" }) File.WriteAllText(Path.Combine(dir, f), "x");
        using var cts = new CancellationTokenSource();
        var hooked = new List<string>();
        var retention = new Retention(new NullLogger(), p => { hooked.Add(p); cts.Cancel(); });

        Assert.Throws<OperationCanceledException>(() => retention.PurgeLogs(dir, Today, 30, cts.Token));

        Assert.Equal(new[] { Path.Combine(dir, "app-20200101.log") }, hooked);
        Assert.False(File.Exists(Path.Combine(dir, "app-20200101.log")));
        Assert.True(File.Exists(Path.Combine(dir, "app-20200102.log")));
    }
}
