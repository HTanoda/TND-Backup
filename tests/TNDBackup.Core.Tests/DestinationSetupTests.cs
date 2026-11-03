using TNDBackup.Core.Destination;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DestinationSetupTests
{
    [Fact]
    public void Inspect_MissingPath_IsUnreachable()
    {
        // フォルダー選択ダイアログから来たパスが「無い」のは、抜かれたドライブなどと同じ扱い (作り直さない)
        var path = Path.Combine(TestDir.New(), "missing");

        var r = DestinationSetup.Inspect(path, "PC-A");

        Assert.Equal(DestinationInspection.Unreachable, r.Kind);
        Assert.Null(r.Marker);
        Assert.False(r.HasThisMachine);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void Inspect_File_IsNotAFolder()
    {
        var file = Path.Combine(TestDir.New(), "file.txt");
        File.WriteAllText(file, "v");

        Assert.Equal(DestinationInspection.NotAFolder, DestinationSetup.Inspect(file, "PC-A").Kind);
    }

    [Fact]
    public void Inspect_EmptyFolder()
    {
        var r = DestinationSetup.Inspect(TestDir.New(), "PC-A");

        Assert.Equal(DestinationInspection.EmptyFolder, r.Kind);
        Assert.Null(r.Marker);
        Assert.False(r.HasThisMachine);
    }

    [Fact]
    public void Inspect_NonEmptyFolder()
    {
        var path = TestDir.New();
        File.WriteAllText(Path.Combine(path, "photo.jpg"), "v");

        var r = DestinationSetup.Inspect(path, "PC-A");

        Assert.Equal(DestinationInspection.NonEmptyFolder, r.Kind);
        Assert.Null(r.Marker);
    }

    [Fact]
    public void Inspect_WithMarker_ReturnsMarker_AndThisMachine_FromMarkerList()
    {
        var path = TestDir.New();
        var created = DestinationMarker.Create(path, "PC-A", "0.1.0");

        var mine = DestinationSetup.Inspect(path, "pc-a");   // 大文字小文字は区別しない
        var other = DestinationSetup.Inspect(path, "PC-B");

        Assert.Equal(DestinationInspection.HasMarker, mine.Kind);
        Assert.Equal(created.Id, mine.Marker!.Id);
        Assert.True(mine.HasThisMachine);
        Assert.Equal(DestinationInspection.HasMarker, other.Kind);
        Assert.False(other.HasThisMachine);
    }

    [Fact]
    public void Inspect_WithMarker_ThisMachine_FromExistingFolder()
    {
        // 目印の一覧には PC-A が無いが、<保存先>\PC-A は有る (一覧に足す前に複製した、など)
        var path = TestDir.New();
        DestinationMarker.Create(path, "PC-B", "0.1.0");
        Directory.CreateDirectory(Path.Combine(path, "PC-A"));

        var r = DestinationSetup.Inspect(path, "PC-A");

        Assert.Equal(DestinationInspection.HasMarker, r.Kind);
        Assert.DoesNotContain("PC-A", r.Marker!.Machines);
        Assert.True(r.HasThisMachine);
    }

    [Fact]
    public void Inspect_CorruptMarker()
    {
        var path = TestDir.New();
        Directory.CreateDirectory(Path.Combine(path, DestinationMarker.DirName));
        File.WriteAllText(DestinationMarker.PathFor(path), "{");

        var r = DestinationSetup.Inspect(path, "PC-A");

        Assert.Equal(DestinationInspection.MarkerCorrupt, r.Kind);
        Assert.Null(r.Marker);
        Assert.Equal("{", File.ReadAllText(DestinationMarker.PathFor(path)));   // 壊れた目印を書き換えない
    }

    [Fact]
    public void CreateHere_WritesMarker_AndSettingsPointToIt()
    {
        var path = TestDir.New();

        var settings = DestinationSetup.CreateHere(path, "PC-A", "0.1.0");

        Assert.Equal(path, settings.Path);
        Assert.Equal(MarkerVerification.Ok, DestinationMarker.Verify(path, settings.MarkerId));
        Assert.Equal(new[] { "PC-A" }, DestinationMarker.TryRead(path)!.Machines);
    }

    [Fact]
    public void CreateSubfolder_CreatesTNDBackup_UnderParent()
    {
        var parent = TestDir.New();
        File.WriteAllText(Path.Combine(parent, "photo.jpg"), "v");   // 中身のあるフォルダーを選んだ場面

        var settings = DestinationSetup.CreateSubfolder(parent, "PC-A", "0.1.0");

        var sub = Path.Combine(parent, "TND Backup");
        Assert.Equal(sub, settings.Path);
        Assert.Equal(MarkerVerification.Ok, DestinationMarker.Verify(sub, settings.MarkerId));
        Assert.Null(DestinationMarker.TryRead(parent));   // 親には目印を作らない
        Assert.True(File.Exists(Path.Combine(parent, "photo.jpg")));
    }

    [Fact]
    public void Adopt_UsesMarkerId()
    {
        var path = TestDir.New();
        var marker = DestinationMarker.Create(path, "PC-B", "0.1.0");

        var settings = DestinationSetup.Adopt(path, marker);

        Assert.Equal(new DestinationSettings(path, marker.Id), settings);
    }
}
