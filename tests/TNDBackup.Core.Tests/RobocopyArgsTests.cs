using TNDBackup.Core.Robocopy;

namespace TNDBackup.Core.Tests;

public class RobocopyArgsTests
{
    [Fact]
    public void ForMirror_HasSpecSwitches_AndExcludes()
    {
        var j = new RobocopyJob(@"C:\u\Documents", @"E:\b\PC-A\Documents", new[] { ".venv" }, new[] { @"C:\u\Documents\big" }, @"C:\l\r.log");
        var a = RobocopyArgs.ForMirror(j);
        Assert.Equal(new[] { @"C:\u\Documents", @"E:\b\PC-A\Documents", "/MIR", "/XJ", "/R:1", "/W:1", "/NP", "/NDL", "/NFL", "/NJH", "/MT:8", "/XA:SO", "/FFT", "/DST", @"/UNILOG:C:\l\r.log", "/XD", "System Volume Information", "$RECYCLE.BIN", ".venv", @"C:\u\Documents\big" }, a);
    }
    [Fact]
    public void ForList_IsListOnly_WithFullPathsAndBytes()
    {
        var a = RobocopyArgs.ForList(new RobocopyJob(@"C:\s", @"E:\m", Array.Empty<string>(), Array.Empty<string>(), @"C:\l\l.log"));
        Assert.Contains("/L", a); Assert.Contains("/FP", a); Assert.Contains("/BYTES", a);
        Assert.Contains("/R:1", a); Assert.Contains("/W:1", a);
        Assert.DoesNotContain("/NFL", a); Assert.DoesNotContain("/MT:8", a);
    }

    [Fact]
    public void ForList_ExactOrder_WithExcludes()
    {
        var j = new RobocopyJob(@"C:\s", @"E:\m", new[] { "node_modules", ".git" }, new[] { @"C:\s\x y" }, @"C:\l\l.log");
        Assert.Equal(new[] { @"C:\s", @"E:\m", "/L", "/MIR", "/XJ", "/R:1", "/W:1", "/NP", "/NJH", "/NDL", "/FP", "/BYTES", "/XA:SO", "/FFT", "/DST", @"/UNILOG:C:\l\l.log", "/XD", "System Volume Information", "$RECYCLE.BIN", "node_modules", ".git", @"C:\s\x y" },
                     RobocopyArgs.ForList(j));
    }

    [Fact]
    public void OnlyExcludePaths_StillEmitsXD()
    {
        var j = new RobocopyJob(@"C:\s", @"E:\m", Array.Empty<string>(), new[] { @"C:\s\big" }, @"C:\l\l.log");
        Assert.Equal(new[] { "/XD", "System Volume Information", "$RECYCLE.BIN", @"C:\s\big" }, RobocopyArgs.ForMirror(j).TakeLast(4));
    }

    [Fact]
    public void ForMirror_AlwaysExcludesVolumeSystemFolders_BeforeUserExcludes()
    {
        var j = new RobocopyJob(@"D:\", @"E:\b\PC-A\Drive D", [".venv"], [@"D:\big"], @"C:\l\r.log");
        var a = RobocopyArgs.ForMirror(j);
        var xd = a.ToList().IndexOf("/XD");
        Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN", ".venv", @"D:\big"], a.Skip(xd));
    }

    [Fact]
    public void NoUserExcludes_StillEmitsXD_WithVolumeSystemFolders()
    {
        var j = new RobocopyJob(@"C:\s", @"E:\m", [], [], @"C:\l\l.log");
        Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN"], RobocopyArgs.ForList(j).TakeLast(3));
        Assert.Equal(["/XD", "System Volume Information", "$RECYCLE.BIN"], RobocopyArgs.ForMirror(j).TakeLast(3));
    }
}
