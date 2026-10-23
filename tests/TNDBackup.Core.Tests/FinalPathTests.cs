using TNDBackup.Core.Sources;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class FinalPathTests
{
    [Fact]
    public void Resolve_Junction_ReturnsTargetsFinalPath()
    {
        var root = TestDir.New();
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(target, "inner"));
        var link = Path.Combine(root, "link");
        Junction.Create(link, target);
        try
        {
            var viaLink = FinalPath.Resolve(Path.Combine(link, "inner"));

            Assert.StartsWith(@"\\?\", viaLink);
            Assert.Equal(FinalPath.Resolve(Path.Combine(target, "inner")), viaLink);
            Assert.True(PathRelation.IsSameOrNested(viaLink, target));
        }
        finally
        {
            Junction.Remove(link);
        }
    }

    [Fact]
    public void Resolve_SameFolderSpelledDifferently_SameResult()
    {
        var root = TestDir.New();
        Assert.Equal(FinalPath.Resolve(root), FinalPath.Resolve(root.ToUpperInvariant().Replace('\\', '/') + "/"));
    }

    [Fact]
    public void Resolve_Missing_ThrowsIOException()
        => Assert.Throws<IOException>(() => FinalPath.Resolve(Path.Combine(TestDir.New(), "missing")));
}
