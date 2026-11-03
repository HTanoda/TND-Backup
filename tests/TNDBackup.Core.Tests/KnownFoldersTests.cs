using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Tests;

public class KnownFoldersTests
{
    [Fact]
    public void Resolve_SkipsFailedAndEmpty_KeepsOrder()
    {
        var documents = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
        var desktop = new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        var pictures = new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB");
        var videos = new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC");

        // Pictures を先に定義しても、一覧の順序は enum の順 (Documents, Pictures)。
        // Desktop は空文字、Videos は空白だけ、それ以外 (Music など) は null (取得失敗)。
        string? Fake(Guid id)
        {
            if (id == pictures) return @"C:\Users\x\Pictures";
            if (id == documents) return @"C:\Users\x\Documents";
            if (id == desktop) return "";
            if (id == videos) return "   ";
            return null;
        }

        var result = KnownFolders.Resolve(Fake);

        Assert.Equal(2, result.Count);
        Assert.Equal(new KnownFolder(KnownFolderKind.Documents, @"C:\Users\x\Documents"), result[0]);
        Assert.Equal(new KnownFolder(KnownFolderKind.Pictures, @"C:\Users\x\Pictures"), result[1]);
    }

    [Fact]
    public void Resolve_GetterThrows_IsTreatedAsNotAvailable()
    {
        var result = KnownFolders.Resolve(_ => throw new InvalidOperationException("boom"));
        Assert.Empty(result);
    }

    [Fact]
    public void Resolve_Real_ReturnsAtLeastDocumentsAndDesktop_AsFullyQualifiedPaths()
    {
        var result = KnownFolders.Resolve();

        var documents = Assert.Single(result, f => f.Kind == KnownFolderKind.Documents);
        var desktop = Assert.Single(result, f => f.Kind == KnownFolderKind.Desktop);
        Assert.True(Path.IsPathFullyQualified(documents.Path), documents.Path);
        Assert.True(Path.IsPathFullyQualified(desktop.Path), desktop.Path);

        // 順序は enum の順
        var kinds = result.Select(f => (int)f.Kind).ToList();
        Assert.Equal(kinds.OrderBy(k => k).ToList(), kinds);
    }
}
