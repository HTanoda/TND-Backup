using TNDBackup.Core.Destination;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DestinationLayoutTests
{
    [Fact]
    public void Paths_FollowSpecLayout()
    {
        var l = new DestinationLayout(@"E:\TND Backup", "PC-A");
        Assert.Equal(@"E:\TND Backup\PC-A", l.MachineRoot);
        Assert.Equal(@"E:\TND Backup\PC-A\Documents", l.MirrorPath("Documents"));
        Assert.Equal(@"E:\TND Backup\PC-A\_deleted\20261022", l.DeletedDayPath(new DateOnly(2026, 10, 22)));
    }

    [Fact]
    public void OrphanMirrors_ListsUnknownFoldersOnly()
    {
        var root = TestDir.New();
        var l = new DestinationLayout(root, "PC-A");
        foreach (var d in new[] { "Documents", "Old", "_deleted" }) Directory.CreateDirectory(Path.Combine(l.MachineRoot, d));
        Assert.Equal(new[] { "Old" }, l.OrphanMirrors(new[] { "Documents" }));
    }

    [Fact]
    public void DeletedRoot_IsUnderMachineRoot()
        => Assert.Equal(@"\\nas\share\TND Backup\PC-A\_deleted", new DestinationLayout(@"\\nas\share\TND Backup", "PC-A").DeletedRoot);

    [Fact]
    public void OrphanMirrors_IgnoresCase_DotFolders_AndFiles()
    {
        var root = TestDir.New();
        var l = new DestinationLayout(root, "PC-A");
        foreach (var d in new[] { "documents", ".hidden", "Pictures", "Zeta" }) Directory.CreateDirectory(Path.Combine(l.MachineRoot, d));
        File.WriteAllText(Path.Combine(l.MachineRoot, "note.txt"), "x");
        Assert.Equal(new[] { "Pictures", "Zeta" }, l.OrphanMirrors(new[] { "Documents" }));
    }

    [Fact]
    public void OrphanMirrors_NoMachineRoot_Empty()
        => Assert.Empty(new DestinationLayout(TestDir.New(), "PC-A").OrphanMirrors(new[] { "Documents" }));

    // 保存先の外・_deleted・目印のフォルダーを指しうる名前。
    public static TheoryData<string> UnsafeNames => new()
    {
        @"C:\Users",
        @"\\nas\share",
        "..",
        ".",
        ".tndbackup",
        "_deleted",
        "_DELETED",
        @"a\b",
        "a/b",
        "",
        "   ",
        "a:b",
        "a*b",
        "a?b",
        "a\tb",
        "name.",
        "name ",
    };

    [Theory]
    [MemberData(nameof(UnsafeNames))]
    public void MirrorPath_RejectsUnsafeDisplayName(string name)
        => Assert.Throws<ArgumentException>(() => new DestinationLayout(@"E:\TND Backup", "PC-A").MirrorPath(name));

    [Theory]
    [MemberData(nameof(UnsafeNames))]
    public void Ctor_RejectsUnsafeMachineName(string name)
        => Assert.Throws<ArgumentException>(() => new DestinationLayout(@"E:\TND Backup", name));

    [Theory]
    [InlineData("大事な書類")]
    [InlineData("Documents 2")]
    [InlineData("a.b")]
    [InlineData("_deleted2")]
    public void MirrorPath_AcceptsOrdinaryNames(string name)
        => Assert.Equal(Path.Combine(@"E:\TND Backup\PC-A", name), new DestinationLayout(@"E:\TND Backup", "PC-A").MirrorPath(name));
}
