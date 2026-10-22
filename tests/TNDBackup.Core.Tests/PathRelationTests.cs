using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Tests;

public class PathRelationTests
{
    [Theory]
    [InlineData(@"D:\Backup", @"D:\", true)]
    [InlineData(@"D:\", @"D:\Backup", true)]
    [InlineData(@"d:\backup\", @"D:\Backup", true)]
    [InlineData(@"D:\Backup", @"D:\Backup2", false)]
    [InlineData(@"C:\Users\a\Documents", @"E:\TND Backup", false)]
    [InlineData(@"D:/Backup/sub", @"D:\Backup", true)]
    [InlineData(@"\\nas\share\TND Backup", @"\\nas\share", true)]
    [InlineData(@"\\NAS\Share", @"\\nas\share\TND Backup\PC-A", true)]
    [InlineData(@"\\nas\share2", @"\\nas\share", false)]
    [InlineData(@"\\nas\share\TND Backup", @"\\nas2\share\TND Backup", false)]
    [InlineData(@"\\?\D:\Backup\sub", @"D:\Backup", true)]
    [InlineData(@"D:\Backup", @"\\?\d:\backup", true)]
    [InlineData(@"\\?\UNC\nas\share\a", @"\\nas\share", true)]
    [InlineData(@"\\.\D:\Backup\sub", @"D:\Backup", true)]
    [InlineData(@"\\?\D:\Backup2", @"D:\Backup", false)]
    [InlineData(@"D:\Other\..\Backup\sub", @"D:\Backup", true)]
    [InlineData(@"\\?\D:", @"D:\Backup", true)]
    [InlineData(@"\\?\D:", @"E:\Backup", false)]
    public void IsSameOrNested(string a, string b, bool expected) => Assert.Equal(expected, PathRelation.IsSameOrNested(a, b));

    [Theory]
    [InlineData("Backup")]
    [InlineData("D:")]
    [InlineData(@"D:Backup")]
    [InlineData(@"\Backup")]
    [InlineData("")]
    [InlineData(@"\\?\D:Backup")]
    [InlineData(@"\\.\D:Backup")]
    public void IsSameOrNested_NotFullyQualified_Throws(string relative)
    {
        Assert.Throws<ArgumentException>(() => PathRelation.IsSameOrNested(relative, @"D:\Backup"));
        Assert.Throws<ArgumentException>(() => PathRelation.IsSameOrNested(@"D:\Backup", relative));
    }
}
