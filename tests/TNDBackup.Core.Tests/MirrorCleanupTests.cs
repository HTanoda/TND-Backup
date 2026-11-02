using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class MirrorCleanupTests
{
    const string Machine = "PC-A";

    /// <summary>目印のある保存先 (baseDir\dest) と、その PC-A フォルダー。</summary>
    static DestinationLayout NewLayout(out string baseDir)
    {
        baseDir = TestDir.New();
        var dest = Path.Combine(baseDir, "dest");
        Directory.CreateDirectory(dest);
        DestinationMarker.Create(dest, Machine, "0.1.0");
        var layout = new DestinationLayout(dest, Machine);
        Directory.CreateDirectory(layout.MachineRoot);
        return layout;
    }

    /// <summary>layout の保存先の目印を指す settings (照合が一致する)。</summary>
    static DestinationSettings SettingsFor(DestinationLayout layout)
    {
        var dest = Path.GetDirectoryName(layout.MachineRoot)!;
        return new DestinationSettings(dest, DestinationMarker.TryRead(dest)!.Id);
    }

    static List<string> Sorted(IEnumerable<string> paths)
        => paths.Order(StringComparer.OrdinalIgnoreCase).ToList();

    [Fact]
    public void FindOrphans_ReturnsFullPaths_ExcludingDeletedAndKnown()
    {
        var layout = NewLayout(out _);
        foreach (var d in new[] { "Docs", "Old", "Pictures", "_deleted" })
            Directory.CreateDirectory(Path.Combine(layout.MachineRoot, d));

        var orphans = new MirrorCleanup(new NullLogger()).FindOrphans(layout, ["docs", "Pictures"]);

        Assert.Equal(new[] { Path.Combine(layout.MachineRoot, "Old") }, orphans);
    }

    [Fact]
    public void FindExcludedRemnants_MapsExcludePaths_AndFindsNamesAtAnyDepth_WithoutDescending()
    {
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "node_modules", "pkg"));                      // 1 階層目の名前一致
        Directory.CreateDirectory(Path.Combine(mirror, "a", "b", "NODE_MODULES", "node_modules"));   // 深い名前一致 (中には入らない)
        var hidden = Path.Combine(mirror, ".hidden");
        Directory.CreateDirectory(Path.Combine(hidden, "node_modules"));                             // 隠しフォルダーの中も見る
        File.SetAttributes(hidden, FileAttributes.Directory | FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Combine(mirror, "keep"));
        File.WriteAllText(Path.Combine(mirror, "keep", "file.txt"), "v");
        Directory.CreateDirectory(Path.Combine(mirror, "excluded", "sub"));                          // 除外パス src\excluded の写し
        Directory.CreateDirectory(Path.Combine(mirror, "Old Stuff"));                                // 非正規形の除外パスの写し
        Directory.CreateDirectory(Path.Combine(mirror, "x", "keep"));                                // src\ ではなく srcx\ の写し先 (前方一致の罠)
        var outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "node_modules"));
        var link = Path.Combine(mirror, "link");
        Junction.Create(link, outside);                                                              // ジャンクションの先には入らない
        try
        {
            var excludePaths = new[]
            {
                Path.Combine(src, "excluded"),
                Path.Combine(src, "y") + @"\..\Old Stuff",
                Path.Combine(src, "missing"),
                Path.Combine(baseDir, "srcx", "keep"),
                Path.Combine(baseDir, "elsewhere"),
                src,                                                                                 // 元の根そのもの (ミラー全体) は返さない
            };

            var scan = new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, mirror, ["node_modules"], excludePaths);
            var found = scan.Paths;

            Assert.Equal(0, scan.Unverified);
            var expected = new[]
            {
                Path.Combine(hidden, "node_modules"),
                Path.Combine(mirror, "a", "b", "NODE_MODULES"),
                Path.Combine(mirror, "excluded"),
                Path.Combine(mirror, "node_modules"),
                Path.Combine(mirror, "Old Stuff"),
            };
            Assert.Equal(Sorted(expected), Sorted(found));
            Assert.All(found, p => Assert.False(p.StartsWith(@"\\?\", StringComparison.Ordinal)));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void FindExcludedRemnants_NestedMatches_ReturnOnlyOutermost()
    {
        // 外側を消せば内側も消える。内側も返すと、外側を消した後の内側が「消せなかった / 既に無い」に数えられる
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "a", "node_modules"));

        var found = new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, mirror, ["node_modules"], [Path.Combine(src, "a")]).Paths;

        Assert.Equal(new[] { Path.Combine(mirror, "a") }, found);
    }

    [Fact]
    public void FindExcludedRemnants_DeletedAndMarkerNames_AreNotReturned_AndWarned()
    {
        // _deleted / .tndbackup を含むパスは Delete が検証で拒む (一覧全体が ArgumentException になる) ので、候補に出さない
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "sub", ".TNDBACKUP"));    // 名前で一致
        Directory.CreateDirectory(Path.Combine(mirror, "x", "_deleted", "y"));   // 除外パスの写し (途中に _deleted)
        Directory.CreateDirectory(Path.Combine(mirror, "node_modules"));
        var log = new RecordingLogger();

        var found = new MirrorCleanup(log).FindExcludedRemnants(src, mirror, [".tndbackup", "node_modules"], [Path.Combine(src, "x", "_deleted", "y")]).Paths;

        Assert.Equal(new[] { Path.Combine(mirror, "node_modules") }, found);
        var warns = log.Entries.Where(e => e.Level == "WARN").Select(e => e.Message).ToList();
        Assert.Equal(2, warns.Count);
        Assert.Contains(warns, m => m.EndsWith(Path.Combine(mirror, "sub", ".TNDBACKUP")));
        Assert.Contains(warns, m => m.EndsWith(Path.Combine(mirror, "x", "_deleted", "y")));
    }

    [Fact]
    public void FindExcludedRemnants_MissingMirror_ReturnsEmpty()
    {
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");

        var found = new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, layout.MirrorPath("Docs"), ["node_modules"], [Path.Combine(src, "a")]);

        Assert.Empty(found.Paths);
        Assert.Equal(0, found.Unverified);   // まだ複製していない: 残りは無い (確かめた)
    }

    /// <summary>ListDirectory を拒否した ACL を path に付けて action を実行し、必ず外す。</summary>
    static void WithListDenied(string path, Action action)
    {
        var info = new DirectoryInfo(path);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(deny);
        info.SetAccessControl(acl);
        try
        {
            action();
        }
        finally
        {
            var restore = info.GetAccessControl();
            restore.RemoveAccessRule(deny);
            info.SetAccessControl(restore);
        }
    }

    /// <summary>
    /// 複製の中のサブフォルダーを一覧できないときは、その中を「残りは無い」と読まず Unverified に数える
    /// (見つかった分は返す)。
    /// </summary>
    [Fact]
    public void FindExcludedRemnants_UnlistableSubfolder_IsCountedAsUnverified()
    {
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "node_modules"));
        var locked = Path.Combine(mirror, "locked");
        Directory.CreateDirectory(Path.Combine(locked, "node_modules"));
        RemnantScan? scan = null;

        WithListDenied(locked, () =>
            scan = new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, mirror, ["node_modules"], []));

        Assert.Equal(new[] { Path.Combine(mirror, "node_modules") }, scan!.Paths);
        Assert.Equal(1, scan.Unverified);
    }

    /// <summary>複製のフォルダーそのものを一覧できないときは、空 (= 残りは無い) を返さず元の例外を投げる。</summary>
    [Fact]
    public void FindExcludedRemnants_UnlistableMirror_Throws()
    {
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "node_modules"));
        Exception? thrown = null;

        WithListDenied(mirror, () =>
            thrown = Record.Exception(() => new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, mirror, ["node_modules"], [])));

        Assert.IsType<UnauthorizedAccessException>(thrown);
    }

    /// <summary>複製のフォルダーが再解析ポイントなら探さない。「残りは無い」ではないので Unverified = 1。</summary>
    [Fact]
    public void FindExcludedRemnants_MirrorIsJunction_IsNotSearched_AndCountedAsUnverified()
    {
        var layout = NewLayout(out var baseDir);
        var src = Path.Combine(baseDir, "src");
        var outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "node_modules"));
        var mirror = layout.MirrorPath("Docs");
        Junction.Create(mirror, outside);
        try
        {
            var scan = new MirrorCleanup(new NullLogger()).FindExcludedRemnants(src, mirror, ["node_modules"], []);

            Assert.Empty(scan.Paths);
            Assert.Equal(1, scan.Unverified);
        }
        finally
        {
            Junction.Remove(mirror);
        }
    }

    [Fact]
    public void Delete_OutsideMachineRoot_Throws_AndDeletesNothing()
    {
        var layout = NewLayout(out var baseDir);
        var a = Path.Combine(layout.MachineRoot, "Old");
        var b = Path.Combine(layout.MachineRoot, "Docs", "node_modules");
        var outside = Path.Combine(baseDir, "dest", "PC-AB", "Docs");   // PC-A の前方一致だが別のフォルダー
        foreach (var d in new[] { a, b, outside }) Directory.CreateDirectory(d);

        Assert.Throws<ArgumentException>(() => new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [a, b, outside]));
        Assert.Throws<ArgumentException>(() => new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [a, layout.MachineRoot]));
        Assert.Throws<ArgumentException>(() => new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [a, Path.Combine(layout.MachineRoot, "Docs", "..", "..", "PC-AB")]));

        Assert.True(Directory.Exists(a));
        Assert.True(Directory.Exists(b));
        Assert.True(Directory.Exists(outside));
    }

    [Fact]
    public void Delete_DeletedDir_Throws()
    {
        var layout = NewLayout(out _);
        var day = layout.DeletedDayPath(new DateOnly(2026, 10, 1));
        Directory.CreateDirectory(day);
        var marker = Path.Combine(layout.MachineRoot, "Docs", ".tndbackup");
        Directory.CreateDirectory(marker);
        var cleanup = new MirrorCleanup(new NullLogger());

        Assert.Throws<ArgumentException>(() => cleanup.Delete(SettingsFor(layout), Machine, [layout.DeletedRoot]));
        Assert.Throws<ArgumentException>(() => cleanup.Delete(SettingsFor(layout), Machine, [day]));
        Assert.Throws<ArgumentException>(() => cleanup.Delete(SettingsFor(layout), Machine, [Path.Combine(layout.MachineRoot, "_DELETED")]));
        Assert.Throws<ArgumentException>(() => cleanup.Delete(SettingsFor(layout), Machine, [marker]));

        Assert.True(Directory.Exists(day));
        Assert.True(Directory.Exists(marker));
    }

    [Fact]
    public void Delete_RemovesReadOnlyFiles_AndLongPaths()
    {
        var layout = NewLayout(out _);
        var mirror = layout.MirrorPath("Docs");
        var deep = Path.Combine(mirror, new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var longFile = Path.Combine(deep, "report.txt ");
        Assert.True(longFile.Length > 270);
        File.WriteAllText(@"\\?\" + longFile, "v");
        var ro = Path.Combine(mirror, "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var log = new RecordingLogger();

        var result = new MirrorCleanup(log).Delete(SettingsFor(layout), Machine, [mirror]);

        Assert.Equal(1, result.Deleted);
        Assert.Empty(result.Failures);
        Assert.False(Directory.Exists(mirror));
        Assert.True(Directory.Exists(layout.MachineRoot));
        Assert.Contains(log.Entries, e => e.Level == "INFO" && e.Module == "cleanup");
    }

    [Fact]
    public void Delete_DoesNotFollowJunction()
    {
        var layout = NewLayout(out var baseDir);
        var outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "plain.txt"), "v");
        var outsideRo = Path.Combine(outside, "ro.txt");
        File.WriteAllText(outsideRo, "v");
        File.SetAttributes(outsideRo, FileAttributes.ReadOnly);
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(mirror);
        var ro = Path.Combine(mirror, "ro.txt");
        File.WriteAllText(ro, "v");
        File.SetAttributes(ro, FileAttributes.ReadOnly);   // 1 回目の削除を失敗させ、読み取り専用を外す再試行を通す
        Junction.Create(Path.Combine(mirror, "link"), outside);
        var outside2 = Path.Combine(baseDir, "outside2");
        Directory.CreateDirectory(outside2);
        File.WriteAllText(Path.Combine(outside2, "f.txt"), "v");
        var orphanLink = Path.Combine(layout.MachineRoot, "Old");
        Junction.Create(orphanLink, outside2);              // 消す対象そのものがジャンクション: リンクだけを消す

        var result = new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [mirror, orphanLink]);

        Assert.Equal(2, result.Deleted);
        Assert.Empty(result.Failures);
        Assert.False(Directory.Exists(mirror));
        Assert.False(Path.Exists(orphanLink));
        Assert.Equal("v", File.ReadAllText(Path.Combine(outside, "plain.txt")));
        Assert.Equal("v", File.ReadAllText(outsideRo));
        Assert.True((File.GetAttributes(outsideRo) & FileAttributes.ReadOnly) != 0);   // リンク先の属性も変えない
        Assert.Equal("v", File.ReadAllText(Path.Combine(outside2, "f.txt")));
    }

    [Fact]
    public void Delete_PathThroughJunction_IsFailure_AndTargetSurvives()
    {
        // MachineRoot の下に見えても、途中のジャンクションをたどった先は保存先の外
        var layout = NewLayout(out var baseDir);
        var outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(Path.Combine(outside, "sub"));
        File.WriteAllText(Path.Combine(outside, "sub", "f.txt"), "v");
        var mirror = layout.MirrorPath("Docs");
        Directory.CreateDirectory(mirror);
        var link = Path.Combine(mirror, "link");
        Junction.Create(link, outside);
        try
        {
            var result = new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [Path.Combine(link, "sub")]);

            Assert.Equal(0, result.Deleted);
            var failure = Assert.Single(result.Failures);
            Assert.Equal(Path.Combine(link, "sub"), failure.Path);
            Assert.Equal("v", File.ReadAllText(Path.Combine(outside, "sub", "f.txt")));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void Delete_TrailingDotName_DeletesThatFolder_NotItsTrimmedSibling()
    {
        // 正規化 (GetFullPath) は末尾のドットを落とすので、そのまま使うと隣の "Old" を消してしまう
        var layout = NewLayout(out _);
        var dotted = Path.Combine(layout.MachineRoot, "Old.");
        Directory.CreateDirectory(@"\\?\" + dotted);
        var sibling = Path.Combine(layout.MachineRoot, "Old");
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(sibling, "f.txt"), "v");

        var result = new MirrorCleanup(new NullLogger()).Delete(SettingsFor(layout), Machine, [dotted]);

        Assert.Equal(1, result.Deleted);
        Assert.False(Path.Exists(@"\\?\" + dotted));
        Assert.Equal("v", File.ReadAllText(Path.Combine(sibling, "f.txt")));
    }

    [Fact]
    public void Delete_MarkerIdMismatch_Throws_AndDeletesNothing()
    {
        // 一覧を見ている間にドライブが差し替えられた: 同じ形のパスだが、目印は別の保存先のもの
        var layout = NewLayout(out _);
        var a = Path.Combine(layout.MachineRoot, "Old");
        var b = Path.Combine(layout.MachineRoot, "Docs", "node_modules");
        foreach (var d in new[] { a, b }) Directory.CreateDirectory(d);
        var settings = SettingsFor(layout) with { MarkerId = Guid.NewGuid() };

        var e = Assert.Throws<MarkerVerificationException>(() => new MirrorCleanup(new NullLogger()).Delete(settings, Machine, [a, b]));

        Assert.Equal(MarkerVerification.Mismatch, e.Result);
        Assert.True(Directory.Exists(a));
        Assert.True(Directory.Exists(b));
    }

    [Fact]
    public void Delete_NoMarker_Throws_AndDeletesNothing()
    {
        var baseDir = TestDir.New();
        var dest = Path.Combine(baseDir, "dest");
        var layout = new DestinationLayout(dest, Machine);
        var a = Path.Combine(layout.MachineRoot, "Old");
        var b = Path.Combine(layout.MachineRoot, "Docs", "node_modules");
        foreach (var d in new[] { a, b }) Directory.CreateDirectory(d);   // 目印は作らない

        var e = Assert.Throws<MarkerVerificationException>(
            () => new MirrorCleanup(new NullLogger()).Delete(new DestinationSettings(dest, Guid.NewGuid()), Machine, [a, b]));

        Assert.Equal(MarkerVerification.Missing, e.Result);
        Assert.True(Directory.Exists(a));
        Assert.True(Directory.Exists(b));
    }

    [Fact]
    public void Delete_InvalidPath_IsRejectedBeforeMarkerCheck()
    {
        // パスの検証が先 (目印が一致しなくても、渡し方の誤りは ArgumentException で知らせる)
        var layout = NewLayout(out _);
        var settings = SettingsFor(layout) with { MarkerId = Guid.NewGuid() };

        Assert.Throws<ArgumentException>(() => new MirrorCleanup(new NullLogger()).Delete(settings, Machine, [layout.DeletedRoot]));
    }

    [Fact]
    public void Delete_MarkerChangesMidway_StopsBeforeNextItem_AndReportsTheRest()
    {
        // 1 件目を消した後にドライブが差し替えられた: 2 件目の直前の照合で止め、2 件目と残りは消さない
        var layout = NewLayout(out _);
        var a = Path.Combine(layout.MachineRoot, "Old");
        var b = Path.Combine(layout.MachineRoot, "Older");
        var c = Path.Combine(layout.MachineRoot, "Docs", "node_modules");
        foreach (var d in new[] { a, b, c }) Directory.CreateDirectory(d);
        var answers = new Queue<MarkerVerification>([MarkerVerification.Ok, MarkerVerification.Mismatch]);
        var calls = 0;
        MarkerVerification Verify()
        {
            calls++;
            return answers.Count > 0 ? answers.Dequeue() : MarkerVerification.Mismatch;
        }
        var log = new RecordingLogger();

        var result = new MirrorCleanup(log).Delete(SettingsFor(layout), Machine, [a, b, c], CancellationToken.None, Verify);

        Assert.Equal(2, calls);
        Assert.Equal(1, result.Deleted);
        Assert.False(Directory.Exists(a));
        Assert.Equal(new[] { b, c }, result.Failures.Select(f => f.Path));
        Assert.All(result.Failures, f => Assert.Equal("保存先の目印が一致しないため中止しました", f.Error));
        Assert.True(Directory.Exists(b));
        Assert.True(Directory.Exists(c));
        // 最後のまとめは「消せなかった」と「消えたか確かめられなかった」を言い分ける
        Assert.Contains(log.Entries, e => e.Level == "INFO"
            && e.Message == "対象から外れた複製の整理: 1 件を削除、2 件は削除できなかったか、消えたことを確認できませんでした");
    }
}
