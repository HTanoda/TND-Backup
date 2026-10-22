using TNDBackup.Core.Sources;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class SourceProbeTests
{
    [Fact]
    public void Missing_WhenProbeMissing()
        => Assert.Equal(SourceStatus.Missing, new SourceProbe(new FakeFileSystemProbe { [@"C:\gone"] = DirectoryProbe.Missing }).Check(@"C:\gone", mirrorHasFiles: true));

    [Fact]
    public void Unreachable_WhenProbeUnreachable()
        => Assert.Equal(SourceStatus.Unreachable, new SourceProbe(new FakeFileSystemProbe { [@"\\nas\s"] = DirectoryProbe.Unreachable }).Check(@"\\nas\s", true));

    [Fact]
    public void Missing_And_Unreachable_AreReportedEvenWhenMirrorHasNoFiles()
    {
        var fs = new FakeFileSystemProbe
        {
            [@"C:\gone"] = DirectoryProbe.Missing,
            [@"\\nas\s"] = DirectoryProbe.Unreachable,
        };
        var p = new SourceProbe(fs);
        Assert.Equal(SourceStatus.Missing, p.Check(@"C:\gone", mirrorHasFiles: false));
        Assert.Equal(SourceStatus.Unreachable, p.Check(@"\\nas\s", mirrorHasFiles: false));
    }

    [Fact]
    public void Empty_OnlyWhenMirrorHasFiles()
    {
        var src = TestDir.New();
        var p = new SourceProbe(new RealFileSystemProbe());
        Assert.Equal(SourceStatus.Empty, p.Check(src, mirrorHasFiles: true));
        Assert.Equal(SourceStatus.Ok, p.Check(src, mirrorHasFiles: false));
    }

    [Fact]
    public void Empty_WhenOnlyEmptySubfoldersExist()
    {
        var src = TestDir.New();
        Directory.CreateDirectory(Path.Combine(src, "a", "b"));
        Assert.Equal(SourceStatus.Empty, new SourceProbe(new RealFileSystemProbe()).Check(src, mirrorHasFiles: true));
    }

    [Fact]
    public void Ok_WhenNestedFileExists()
    {
        var src = TestDir.New();
        Directory.CreateDirectory(Path.Combine(src, "a"));
        File.WriteAllText(Path.Combine(src, "a", "f.txt"), "x");
        Assert.Equal(SourceStatus.Ok, new SourceProbe(new RealFileSystemProbe()).Check(src, true));
    }

    [Fact]
    public void Missing_WhenProbeSaysExists_ButEnumerationFindsNoDirectory()
    {
        // 判定と列挙の間に消えた、を模す。列挙中の DirectoryNotFound は「無い」。
        var gone = Path.Combine(TestDir.New(), "vanished");
        var fs = new FakeFileSystemProbe { [gone] = DirectoryProbe.Exists };
        Assert.Equal(SourceStatus.Missing, new SourceProbe(fs).Check(gone, mirrorHasFiles: true));
    }

    [Fact]
    public void Unreachable_WhenEnumerationFailsForAnotherReason()
    {
        // フォルダーのつもりのパスが実はファイル: 列挙は DirectoryNotFound 以外で失敗する。
        // 見に行けなかったので「無い」とも「空」とも言わない。
        var file = Path.Combine(TestDir.New(), "not-a-folder.txt");
        File.WriteAllText(file, "x");
        var fs = new FakeFileSystemProbe { [file] = DirectoryProbe.Exists };
        Assert.Equal(SourceStatus.Unreachable, new SourceProbe(fs).Check(file, mirrorHasFiles: true));
    }
}
