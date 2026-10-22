using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class StagingTests
{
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

        var r = new Staging(new NullLogger()).Stage(
            new ChangeSet(new[] { new ChangeItem(@"X:\ignored", @"sub \report.txt ", 6, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0),
            mirror, deleted);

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
    }

    [Theory]
    [InlineData(@"..\outside.txt")]
    [InlineData(@"a\..\..\outside.txt")]
    [InlineData(@".\..\outside.txt")]
    [InlineData(@"C:\outside.txt")]
    [InlineData(@"\outside.txt")]
    [InlineData(@"a/../../outside.txt")]
    [InlineData("")]
    public void Stage_RelativePathEscapingRoots_IsOutOfRange_AndTouchesNothing(string rel)
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(root, "outside.txt"), "keep");

        var r = new Staging(new NullLogger()).Stage(
            new ChangeSet(new[] { new ChangeItem(@"X:\a", rel, 1, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Equal(new[] { (rel, "範囲外") }, r.Failures);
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
    public void Stage_CrossVolumeMove_FallsBackToCopyThenDelete()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(Path.Combine(mirror, "a"));
        File.WriteAllText(Path.Combine(mirror, "a", "x.txt"), "old");
        var moveCalls = 0;
        var staging = new Staging(new NullLogger(), (_, _) =>
        {
            moveCalls++;
            throw new IOException("別のディスク ドライブに移動できません。", unchecked((int)0x80070011));
        });

        var r = staging.Stage(new ChangeSet(new[] { new ChangeItem(@"X:\a", @"a\x.txt", 3, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0), mirror, deleted);

        Assert.Equal(1, moveCalls);
        Assert.Equal(1, r.Moved);
        Assert.Empty(r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(deleted, "a", "x.txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(mirror, "a")));
    }

    [Fact]
    public void Stage_OtherIOException_IsFailureWithMessage_AndSourceKept()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "x.txt"), "old");
        var staging = new Staging(new NullLogger(), (_, _) => throw new IOException("共有違反", unchecked((int)0x80070020)));

        var r = staging.Stage(new ChangeSet(new[] { new ChangeItem(@"X:\a", "x.txt", 3, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Equal(new[] { ("x.txt", "共有違反") }, r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(mirror, "x.txt")));
    }

    [Fact]
    public void Stage_MoveThatReturnsWithoutEffect_IsNotCountedAsMoved()
    {
        var root = TestDir.New();
        var mirror = Path.Combine(root, "Docs"); var deleted = Path.Combine(root, "_deleted", "20261022", "Docs");
        Directory.CreateDirectory(mirror);
        File.WriteAllText(Path.Combine(mirror, "x.txt"), "old");
        var staging = new Staging(new NullLogger(), (_, _) => { });   // 成功を返すが何もしない

        var r = staging.Stage(new ChangeSet(new[] { new ChangeItem(@"X:\a", "x.txt", 3, ChangeKind.Extra) }, Array.Empty<ChangeItem>(), 0, 0), mirror, deleted);

        Assert.Equal(0, r.Moved);
        Assert.Single(r.Failures);
        Assert.Equal("x.txt", r.Failures[0].RelativePath);
        Assert.StartsWith("移動先を確認できません", r.Failures[0].Error);
    }
}
