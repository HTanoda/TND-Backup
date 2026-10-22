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
    public void IsSameOrNested(string a, string b, bool expected) => Assert.Equal(expected, PathRelation.IsSameOrNested(a, b));
}
