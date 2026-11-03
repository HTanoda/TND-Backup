using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Restore;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class RestoreCatalogTests
{
    /// <summary>同期で控える IProgress (Progress&lt;T&gt; は非同期に投げるので使わない)。</summary>
    sealed class RecordingProgress : IProgress<ScanProgress>
    {
        public List<ScanProgress> Reports { get; } = new();
        public void Report(ScanProgress value) => Reports.Add(value);
    }

    private static void Write(string path, string text = "v")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public async Task Scan_ListsCurrentAndDeleted_WithVersionsAndRelativePaths()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var current = Path.Combine(dest, "PC-A", "Documents", "a", "b.txt");
        var old1020 = Path.Combine(dest, "PC-A", "_deleted", "20261020", "Documents", "a", "b.txt");
        var old1021 = Path.Combine(dest, "PC-A", "_deleted", "20261021", "Pictures", "c.jpg");
        Write(current, "12345");
        Write(old1020, "123");
        Write(old1021, "1");
        // 隠し属性の付いたファイルも robocopy が複製したものなので一覧に出す。
        File.SetAttributes(old1021, FileAttributes.Hidden);
        var stamp = new DateTime(2026, 10, 19, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(current, stamp);

        var list = await new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None);

        Assert.Equal(3, list.Count);
        var cur = Assert.Single(list, e => e.IsCurrent);
        Assert.Null(cur.Version);
        Assert.Equal("Documents", cur.DisplayName);
        Assert.Equal(@"a\b.txt", cur.RelativePath);
        Assert.Equal("b.txt", cur.FileName);
        Assert.Equal(5, cur.Bytes);
        Assert.Equal(new DateTimeOffset(stamp), cur.Modified);
        Assert.Equal(current, cur.FullPath);

        var o20 = Assert.Single(list, e => e.Version == new DateOnly(2026, 10, 20));
        Assert.Equal("Documents", o20.DisplayName);
        Assert.Equal(@"a\b.txt", o20.RelativePath);
        Assert.Equal(3, o20.Bytes);
        Assert.Equal(old1020, o20.FullPath);
        Assert.False(o20.IsCurrent);

        var o21 = Assert.Single(list, e => e.Version == new DateOnly(2026, 10, 21));
        Assert.Equal("Pictures", o21.DisplayName);
        Assert.Equal("c.jpg", o21.RelativePath);
        Assert.Equal(old1021, o21.FullPath);
    }

    [Fact]
    public async Task Scan_SkipsUnparsableDayFolder_AndDotFolders_AndJunctions()
    {
        var dest = TestDir.New();
        var outside = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var machine = Path.Combine(dest, "PC-A");
        Write(Path.Combine(machine, "Documents", "keep.txt"));
        Write(Path.Combine(machine, ".tmp", "dot.txt"));                                   // . で始まる名前
        Write(Path.Combine(machine, "_deleted", "2026-10-20", "Documents", "bad.txt"));    // 日付として読めない
        Write(Path.Combine(machine, "_deleted", "20261022", "Documents", "old.txt"));
        Write(Path.Combine(machine, "stray.txt"));                                         // 表示名の外のファイル
        Write(Path.Combine(outside, "target.txt"));                                        // ジャンクションの先
        Write(Path.Combine(outside, "Documents", "inner.txt"));                            // 先が日付フォルダーに見えても入らない

        var links = new[]
        {
            Path.Combine(machine, "Linked"),                                // MachineRoot 直下 (表示名に見える)
            Path.Combine(machine, "Documents", "link"),                     // 複製の中
            Path.Combine(machine, "_deleted", "20261023"),                  // 日付フォルダーそのもの
            Path.Combine(machine, "_deleted", "20261022", "Pictures"),      // 退避の表示名
        };
        var created = new List<string>();
        try
        {
            foreach (var link in links)
            {
                Junction.Create(link, outside);
                created.Add(link);
            }

            var log = new RecordingLogger();
            var list = await new RestoreCatalog(log).ScanAsync(layout, null, CancellationToken.None);

            Assert.Equal(
                new[] { @"Documents|current|keep.txt", @"Documents|20261022|old.txt" }.Order(),
                list.Select(e => $"{e.DisplayName}|{(e.Version is { } v ? v.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) : "current")}|{e.RelativePath}").Order());
            Assert.DoesNotContain(list, e => e.FileName is "target.txt" or "inner.txt" or "dot.txt" or "bad.txt" or "stray.txt");
            var warn = Assert.Single(log.Entries, e => e.Level == "WARN");
            Assert.Equal("restore", warn.Module);
            Assert.Contains("2026-10-20", warn.Message);
        }
        finally
        {
            foreach (var link in created)
                Junction.Remove(link);
        }

        Assert.True(File.Exists(Path.Combine(outside, "target.txt")));
        Assert.True(File.Exists(Path.Combine(outside, "Documents", "inner.txt")));
    }

    /// <summary>
    /// 複製の中のファイルの実リンク (シンボリックリンク) も一覧に出さない (復元するとリンクの先を読む)。
    /// ファイルのシンボリックリンクは作るのに管理者権限が要るので、判定の差し込みで「実リンクと判定されたファイル」を作る。
    /// </summary>
    [Fact]
    public async Task Scan_FileJudgedRealLink_IsNotListed()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var machine = Path.Combine(dest, "PC-A");
        Write(Path.Combine(machine, "Documents", "keep.txt"));
        Write(Path.Combine(machine, "Documents", "sub", "link.txt"));
        Write(Path.Combine(machine, "_deleted", "20261022", "Documents", "link.txt"));
        var judged = new List<string>();
        bool IsRealLink(FileSystemInfo info)
        {
            if (info is FileInfo)
                judged.Add(info.Name);
            return info.Name == "link.txt" || TNDBackup.Core.Sources.FolderSizeEstimator.IsRealLink(info);
        }

        var list = await new RestoreCatalog(new NullLogger(), IsRealLink).ScanAsync(layout, null, CancellationToken.None);

        Assert.Equal(new[] { @"keep.txt" }, list.Select(e => e.RelativePath));
        Assert.Equal(new[] { "keep.txt", "link.txt", "link.txt" }, judged.Order(StringComparer.Ordinal));
    }

    /// <summary>. で始まる名前は MachineRoot 直下と同じく _deleted 直下でも黙って除く (日付として読めないという Warn にしない)。</summary>
    [Fact]
    public async Task Scan_DotFolderUnderDeleted_IsSkippedSilently()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var machine = Path.Combine(dest, "PC-A");
        Write(Path.Combine(machine, "_deleted", ".tmp", "Documents", "dot.txt"));
        Write(Path.Combine(machine, "_deleted", "20261022", "Documents", "old.txt"));
        var log = new RecordingLogger();

        var list = await new RestoreCatalog(log).ScanAsync(layout, null, CancellationToken.None);

        Assert.Equal(new[] { "old.txt" }, list.Select(e => e.RelativePath));
        Assert.DoesNotContain(log.Entries, e => e.Level == "WARN");
    }

    /// <summary>
    /// _deleted を一覧できない (アクセス拒否) ときは、旧版が 0 件に見えるよう握りつぶさず、MachineRoot 直下と同じく例外のまま出す。
    /// </summary>
    [Fact]
    public async Task Scan_DeletedRootUnreadable_Throws()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var deleted = Path.Combine(dest, "PC-A", "_deleted");
        Write(Path.Combine(dest, "PC-A", "Documents", "keep.txt"));
        Write(Path.Combine(deleted, "20261022", "Documents", "old.txt"));
        var info = new DirectoryInfo(deleted);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(deny);
        info.SetAccessControl(acl);
        try
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None));
        }
        finally
        {
            var restore = info.GetAccessControl();
            restore.RemoveAccessRule(deny);
            info.SetAccessControl(restore);
        }
    }

    /// <summary>
    /// PC 名フォルダーそのものがジャンクションなら、その先 (保存先の外) を一覧に混ぜず、空も返さずに IOException
    /// (判定は一覧のほかの箇所と同じ IsRealLink。BackupRunner.CanPurgeDeleted は再解析ポイント属性だけで拒むので、より厳しい)。
    /// </summary>
    [Fact]
    public async Task Scan_MachineRootIsJunction_Throws_AndListsNothingOutside()
    {
        var dest = TestDir.New();
        var outside = TestDir.New();
        Write(Path.Combine(outside, "Documents", "outside.txt"));
        var layout = new DestinationLayout(dest, "PC-A");
        var machine = Path.Combine(dest, "PC-A");
        Junction.Create(machine, outside);
        try
        {
            var e = await Assert.ThrowsAsync<IOException>(
                () => new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None));
            Assert.Contains("再解析ポイント", e.Message);
            Assert.Contains(machine, e.Message);
        }
        finally
        {
            Junction.Remove(machine);
        }
        Assert.True(File.Exists(Path.Combine(outside, "Documents", "outside.txt")));
    }

    /// <summary>
    /// MachineRoot 直下の _deleted がジャンクションなら、黙って飛ばして旧版を 0 件に見せず、MachineRoot と同じく IOException。
    /// 現在の複製は在っても一覧を返さない (旧版の欠けた一覧を「全部」と見せない)。
    /// </summary>
    [Fact]
    public async Task Scan_DeletedRootIsJunction_Throws_AndListsNothingOutside()
    {
        var dest = TestDir.New();
        var outside = TestDir.New();
        Write(Path.Combine(outside, "20261022", "Documents", "outside.txt"));     // 先が退避の形に見えても入らない
        var layout = new DestinationLayout(dest, "PC-A");
        var machine = Path.Combine(dest, "PC-A");
        Write(Path.Combine(machine, "Documents", "keep.txt"));
        var deleted = Path.Combine(machine, "_deleted");
        Junction.Create(deleted, outside);
        try
        {
            var e = await Assert.ThrowsAsync<IOException>(
                () => new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None));
            Assert.Contains("_deleted", e.Message);
            Assert.Contains("再解析ポイント", e.Message);
            Assert.Contains(deleted, e.Message);
        }
        finally
        {
            Junction.Remove(deleted);
        }
        Assert.True(File.Exists(Path.Combine(outside, "20261022", "Documents", "outside.txt")));
    }

    [Fact]
    public async Task Scan_MissingMachineRoot_IsEmpty()
    {
        var dest = TestDir.New();
        Write(Path.Combine(dest, "PC-B", "Documents", "other.txt"));    // 別の PC 名は見ない
        var layout = new DestinationLayout(dest, "PC-A");

        var list = await new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None);

        Assert.Empty(list);

        // 保存先そのものが無いときも空 (DirectoryNotFound)。
        var missing = new DestinationLayout(Path.Combine(dest, "no-such-dest"), "PC-A");
        Assert.Empty(await new RestoreCatalog(new NullLogger()).ScanAsync(missing, null, CancellationToken.None));
    }

    [Fact]
    public async Task Scan_ReportsProgress_Every500()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var docs = Path.Combine(dest, "PC-A", "Documents");
        Directory.CreateDirectory(docs);
        for (var i = 0; i < 1200; i++)
            File.WriteAllBytes(Path.Combine(docs, $"f{i:D4}.txt"), []);
        var progress = new RecordingProgress();

        var list = await new RestoreCatalog(new NullLogger()).ScanAsync(layout, progress, CancellationToken.None);

        Assert.Equal(1200, list.Count);
        Assert.True(progress.Reports.Count >= 2, $"Report の回数: {progress.Reports.Count}");
        Assert.Contains(progress.Reports, r => r.Entries == 500);
        Assert.Contains(progress.Reports, r => r.Entries == 1000);
        Assert.Equal(1200, progress.Reports[^1].Entries);
        Assert.All(progress.Reports, r => Assert.Equal(docs, r.CurrentRoot));
    }

    [Fact]
    public async Task Scan_Cancelled_Throws()
    {
        var dest = TestDir.New();
        Write(Path.Combine(dest, "PC-A", "Documents", "a.txt"));
        var layout = new DestinationLayout(dest, "PC-A");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, cts.Token));
    }

    [Fact]
    public async Task Scan_LongPaths()
    {
        var dest = TestDir.New();
        var layout = new DestinationLayout(dest, "PC-A");
        var deep = Path.Combine(dest, "PC-A", "_deleted", "20261020", "Documents", new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var file = Path.Combine(deep, "report.txt");
        File.WriteAllText(@"\\?\" + file, "v");
        Assert.True(file.Length > 270, $"パスの長さ: {file.Length}");

        var list = await new RestoreCatalog(new NullLogger()).ScanAsync(layout, null, CancellationToken.None);

        var e = Assert.Single(list);
        Assert.Equal(file, e.FullPath);
        Assert.False(e.FullPath.StartsWith(@"\\?\", StringComparison.Ordinal));
        Assert.Equal(Path.Combine(new string('a', 120), new string('b', 120), "report.txt"), e.RelativePath);
        Assert.Equal(new DateOnly(2026, 10, 20), e.Version);
        Assert.Equal(1, e.Bytes);
    }
}
