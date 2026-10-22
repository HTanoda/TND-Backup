using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class StagingTests
{
    static ChangeSet Extras(params ChangeItem[] items) => new(items, Array.Empty<ChangeItem>(), 0, 0);

    [Fact]
    public void Stage_MovesExtrasAndOverwrites_KeepingRelativePaths()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "a"));
        File.WriteAllText(Path.Combine(mirror, "a", "x.txt"), "old");
        File.WriteAllText(Path.Combine(mirror, "y.txt"), "old");
        var cs = new ChangeSet(
            new[] { new ChangeItem(Path.Combine(mirror, "a", "x.txt"), @"a\x.txt", 3, ChangeKind.Extra) },
            new[] { new ChangeItem(@"C:\s\y.txt", "y.txt", 3, ChangeKind.Newer) }, 0, 0);
        var r = new Staging(new NullLogger()).Stage(cs, mirror, deleted);
        Assert.Equal(2, r.Moved);
        Assert.Empty(r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(deleted, "a", "x.txt")));
        Assert.False(File.Exists(Path.Combine(mirror, "y.txt")));
    }

    [Fact]
    public void Stage_HandlesPathLongerThan260()
    {
        var root = TestDir.New();
        var deep = Path.Combine(root, "Docs", new string('a', 120), new string('b', 120));
        Directory.CreateDirectory(@"\\?\" + deep);
        var file = Path.Combine(deep, new string('c', 40) + ".txt");
        File.WriteAllText(@"\\?\" + file, "v");
        Assert.True(file.Length > 260);
        var rel = file.Substring(Path.Combine(root, "Docs").Length + 1);
        var r = new Staging(new NullLogger()).Stage(new ChangeSet(new[] { new ChangeItem(file, rel, 1, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0),
                                                    Path.Combine(root, "Docs"), Path.Combine(root, "_deleted", "20261022", "Docs"));
        Assert.Equal(1, r.Moved);
        Assert.True(File.Exists(@"\\?\" + Path.Combine(root, "_deleted", "20261022", "Docs", rel)));
    }

    [Fact]
    public void Stage_MovesTrailingSpaceName_ExactlyAndLeavesTrimmedTwinAlone()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(@"\\?\" + Path.Combine(mirror, "sub "));
        // "sub \report.txt " と、末尾の空白が無い "sub \report.txt" の 2 つ。Win32 の正規化を通すと前者が後者に化ける。
        File.WriteAllText(@"\\?\" + Path.Combine(mirror, "sub ", "report.txt "), "spaced");
        File.WriteAllText(@"\\?\" + Path.Combine(mirror, "sub ", "report.txt"), "plain");

        var r = new Staging(new NullLogger()).Stage(Extras(new ChangeItem(@"X:\ignored", @"sub \report.txt ", 6, ChangeKind.Extra)), mirror, deleted);

        Assert.Equal(1, r.Moved);
        Assert.Empty(r.Failures);
        Assert.Equal("spaced", File.ReadAllText(@"\\?\" + Path.Combine(deleted, "sub ", "report.txt ")));
        Assert.Equal(new[] { "report.txt" }, Directory.GetFiles(@"\\?\" + Path.Combine(mirror, "sub ")).Select(Path.GetFileName));
        Assert.Equal("plain", File.ReadAllText(@"\\?\" + Path.Combine(mirror, "sub ", "report.txt")));
    }

    [Fact]
    public void Stage_MissingMirrorFile_IsFailureWithoutThrowing()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "here.txt"), "v");

        var r = new Staging(new NullLogger()).Stage(
            new ChangeSet(new[] { new ChangeItem(@"X:\a", @"gone\none.txt", 1, ChangeKind.Extra) },
                          new[] { new ChangeItem(@"C:\s\here.txt", "here.txt", 1, ChangeKind.Changed), new ChangeItem(@"C:\s\b.txt", "b.txt", 1, ChangeKind.Older) }, 0, 0),
            mirror, deleted);

        Assert.Equal(1, r.Moved);
        Assert.Equal(new[] { (@"gone\none.txt", "元ファイルなし"), ("b.txt", "元ファイルなし") }, r.Failures);
        Assert.False(Directory.Exists(Path.Combine(deleted, "gone")));   // 無いものに移動先のフォルダーを作らない
    }

    [Theory]
    [InlineData(@"..\outside.txt")]
    [InlineData(@"a\..\..\outside.txt")]
    [InlineData(@".\..\outside.txt")]
    [InlineData(@"C:\outside.txt")]
    [InlineData(@"\outside.txt")]
    [InlineData("")]
    public void Stage_RelativePathEscapingRoots_IsOutOfRange_AndTouchesNothing(string rel)
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(root, "outside.txt"), "keep");

        var r = new Staging(new NullLogger()).Stage(Extras(new ChangeItem(@"X:\a", rel, 1, ChangeKind.Extra)), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Equal(new[] { (rel, "範囲外") }, r.Failures);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(root, "outside.txt")));
    }

    [Theory]
    [InlineData("a/x.txt")]
    [InlineData("a/../../outside.txt")]
    public void Stage_SlashInRelativePath_IsInvalidPath_AndTouchesNothing(string rel)
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "a"));
        File.WriteAllText(Path.Combine(mirror, "a", "x.txt"), "keep");
        File.WriteAllText(Path.Combine(root, "outside.txt"), "keep");

        var r = new Staging(new NullLogger()).Stage(Extras(new ChangeItem(@"X:\a", rel, 1, ChangeKind.Extra)), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Equal(new[] { (rel, "不正なパス") }, r.Failures);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(mirror, "a", "x.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(root, "outside.txt")));
    }

    [Fact]
    public void Stage_OverwritesAlreadyStagedFileOfSameDay()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        Directory.CreateDirectory(deleted);
        File.WriteAllText(Path.Combine(mirror, "y.txt"), "second");
        File.WriteAllText(Path.Combine(deleted, "y.txt"), "first");

        var r = new Staging(new NullLogger()).Stage(
            new ChangeSet(Array.Empty<ChangeItem>(), new[] { new ChangeItem(@"C:\s\y.txt", "y.txt", 6, ChangeKind.Newer) }, 0, 0), mirror, deleted);

        Assert.Equal(1, r.Moved);
        Assert.Equal("second", File.ReadAllText(Path.Combine(deleted, "y.txt")));
    }

    [Fact]
    public void Stage_OverwritesReadOnlyAlreadyStagedFileOfSameDay()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        Directory.CreateDirectory(deleted);
        File.WriteAllText(Path.Combine(mirror, "y.txt"), "second");
        File.SetAttributes(Path.Combine(mirror, "y.txt"), FileAttributes.ReadOnly);   // robocopy は属性を写す
        File.WriteAllText(Path.Combine(deleted, "y.txt"), "first");
        File.SetAttributes(Path.Combine(deleted, "y.txt"), FileAttributes.ReadOnly);  // 1 回目に退避した旧版

        var r = new Staging(new NullLogger()).Stage(
            new ChangeSet(Array.Empty<ChangeItem>(), new[] { new ChangeItem(@"C:\s\y.txt", "y.txt", 6, ChangeKind.Newer) }, 0, 0), mirror, deleted);

        Assert.Equal(1, r.Moved);
        Assert.Empty(r.Failures);
        Assert.Equal("second", File.ReadAllText(Path.Combine(deleted, "y.txt")));
        Assert.False(File.Exists(Path.Combine(mirror, "y.txt")));
    }

    [Fact]
    public void Stage_OtherIOException_IsFailureWithMessage_AndSourceKept()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "x.txt"), "old");
        var staging = new Staging(new NullLogger(), (_, _) => throw new IOException("共有違反", unchecked((int)0x80070020)));

        var r = staging.Stage(Extras(new ChangeItem(@"X:\a", "x.txt", 3, ChangeKind.Extra)), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Equal(new[] { ("x.txt", "共有違反") }, r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(mirror, "x.txt")));
    }

    [Theory]
    [InlineData(false, "移動先を確認できません")]
    [InlineData(true, "移動未完")]   // 退避先に同名が前から在ると、移動先の確認だけでは見分けられない
    public void Stage_MoveThatReturnsWithoutEffect_IsNotCountedAsMoved(bool destinationAlreadyExists, string expectedErrorPrefix)
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "x.txt"), "old");
        if (destinationAlreadyExists)
        {
            Directory.CreateDirectory(deleted);
            File.WriteAllText(Path.Combine(deleted, "x.txt"), "earlier");
        }
        var moveCalls = 0;
        var staging = new Staging(new NullLogger(), (_, _) => moveCalls++);   // 成功を返すが何もしない

        var r = staging.Stage(Extras(new ChangeItem(@"X:\a", "x.txt", 3, ChangeKind.Extra)), mirror, deleted);

        Assert.Equal(1, moveCalls);
        Assert.Equal(0, r.Moved);
        Assert.Single(r.Failures);
        Assert.Equal("x.txt", r.Failures[0].RelativePath);
        Assert.StartsWith(expectedErrorPrefix, r.Failures[0].Error);
    }

    [Fact]
    public void Stage_MirrorFolderThatIsJunction_IsReparsePoint_AndOutsideUntouched()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(mirror);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "f.txt"), "outside");
        File.WriteAllText(Path.Combine(mirror, "ok.txt"), "mirror");
        var link = Path.Combine(mirror, "sub");
        Junction.Create(link, outside);
        try
        {
            var r = new Staging(new NullLogger()).Stage(
                Extras(new ChangeItem(@"X:\a", @"sub\f.txt", 7, ChangeKind.Extra), new ChangeItem(@"X:\b", "ok.txt", 6, ChangeKind.Extra)),
                mirror, deleted);

            Assert.Equal(1, r.Moved);   // 同じ実行の他の項目は退避する
            Assert.Equal(new[] { (@"sub\f.txt", "再解析ポイント") }, r.Failures);
            Assert.Equal("outside", File.ReadAllText(Path.Combine(outside, "f.txt")));
            Assert.False(Directory.Exists(Path.Combine(deleted, "sub")));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void Stage_DeletedFolderThatIsJunction_IsReparsePoint_AndNothingMoves()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(Path.Combine(mirror, "sub"));
        Directory.CreateDirectory(deleted);
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(mirror, "sub", "g.txt"), "mirror");
        var link = Path.Combine(deleted, "sub");
        Junction.Create(link, outside);
        try
        {
            var r = new Staging(new NullLogger()).Stage(Extras(new ChangeItem(@"X:\a", @"sub\g.txt", 6, ChangeKind.Extra)), mirror, deleted);

            Assert.Equal(0, r.Moved);
            Assert.Equal(new[] { (@"sub\g.txt", "再解析ポイント") }, r.Failures);
            Assert.Equal("mirror", File.ReadAllText(Path.Combine(mirror, "sub", "g.txt")));
            Assert.Empty(Directory.GetFileSystemEntries(outside));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void Stage_Cancelled_StopsBeforeNextItem()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "x.txt"), "old");
        File.WriteAllText(Path.Combine(mirror, "y.txt"), "old");
        using var cts = new CancellationTokenSource();
        var moves = 0;
        // 1 件目を移した直後に取り消す。2 件目は移さずに投げること。
        var staging = new Staging(new NullLogger(), (src, dst) => { File.Move(src, dst); moves++; cts.Cancel(); });
        var cs = Extras(new ChangeItem("", "x.txt", 3, ChangeKind.Extra), new ChangeItem("", "y.txt", 3, ChangeKind.Extra));

        Assert.Throws<OperationCanceledException>(() => staging.Stage(cs, mirror, deleted, cts.Token));

        Assert.Equal(1, moves);
        Assert.Equal("old", File.ReadAllText(Path.Combine(deleted, "x.txt")));
        Assert.True(File.Exists(Path.Combine(mirror, "y.txt")));
    }
}
