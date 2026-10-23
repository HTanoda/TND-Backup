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
    public void Ok_WhenOnlyHiddenSystemFileExists()
    {
        // 隠し・システム属性のファイルも「ファイルが有る」に数える (EnumerationOptions の既定は飛ばすので明示している)
        var src = TestDir.New();
        var f = Path.Combine(src, "a", "desktop.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, "x");
        File.SetAttributes(f, FileAttributes.Hidden | FileAttributes.System);
        Assert.Equal(SourceStatus.Ok, new SourceProbe(new RealFileSystemProbe()).Check(src, mirrorHasFiles: true));
    }

    [Fact]
    public void Empty_WhenFilesExistOnlyBehindJunction()
    {
        // ジャンクションの先は robocopy (/XJ) も複製しない。そこにだけファイルがあっても「元が空」とみなす
        // (たどって Ok にすると、空の元で複製を空にしてしまう)。
        var root = TestDir.New();
        var src = Path.Combine(root, "src");
        var elsewhere = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "f.txt"), "x");
        var link = Path.Combine(src, "link");
        Junction.Create(link, elsewhere);
        try
        {
            Assert.Equal(SourceStatus.Empty, new SourceProbe(new RealFileSystemProbe()).Check(src, mirrorHasFiles: true));
        }
        finally
        {
            Junction.Remove(link);
        }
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
