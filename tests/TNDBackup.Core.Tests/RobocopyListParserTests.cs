using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Tests;

public class RobocopyListParserTests
{
    const string Src = @"C:\u\src", Mir = @"E:\b\PC-A\Docs";
    static readonly string[] Lines =
    {
        "",
        "\t                   2\tC:\\u\\src\\",
        "\t*EXTRA Dir        -1\tE:\\b\\PC-A\\Docs\\gone\\",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\gone\\old.txt",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\extra.txt",
        "\t    Newer     \t\t       4\tC:\\u\\src\\newer.txt",
        "\t    Older     \t\t       9\tC:\\u\\src\\a\\older.txt",
        "\t    Changed   \t\t       5\tC:\\u\\src\\changed.txt",
        "\t  New Dir          1\tC:\\u\\src\\sub\\",
        "\t    New File  \t\t       3\tC:\\u\\src\\sub\\new.txt",
        "------------------------------------------------------------------------------",
        "   Files :         3         2         1         0         0         2",
    };

    [Fact]
    public void Parse_SplitsExtrasAndOverwrites_WithRelativePaths()
    {
        var cs = RobocopyListParser.Parse(Lines, Src, Mir);
        Assert.Equal(new[] { @"gone\old.txt", "extra.txt" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal(new[] { ("newer.txt", ChangeKind.Newer), (@"a\older.txt", ChangeKind.Older), ("changed.txt", ChangeKind.Changed) },
                     cs.Overwrites.Select(o => (o.RelativePath, o.Kind)));
        Assert.Equal(1, cs.NewFiles);
        Assert.Equal(3, cs.NewBytes);
        Assert.Equal(4, cs.Overwrites[0].Bytes);
    }

    [Fact]
    public void Parse_KeepsFullPathAndKind_ForExtras()
    {
        var cs = RobocopyListParser.Parse(Lines, Src, Mir);
        Assert.Equal(@"E:\b\PC-A\Docs\gone\old.txt", cs.Extras[0].FullPath);
        Assert.Equal(ChangeKind.Extra, cs.Extras[0].Kind);
        Assert.Equal(3, cs.Extras[0].Bytes);
        Assert.Equal(@"C:\u\src\a\older.txt", cs.Overwrites[1].FullPath);
    }

    [Fact]
    public void Parse_RootsWithTrailingBackslash_AndCaseDifference()
    {
        var cs = RobocopyListParser.Parse(Lines, @"c:\U\SRC\", @"e:\b\pc-a\docs\");
        Assert.Equal(new[] { @"gone\old.txt", "extra.txt" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal("newer.txt", cs.Overwrites[0].RelativePath);
    }

    [Fact]
    public void Parse_IgnoresUnknownClasses_LinesWithoutTab_AndKeepsJapanesePaths()
    {
        var lines = new[]
        {
            "garbage without tab",
            "\t    same      \t\t       7\tC:\\u\\src\\same.txt",
            "\t    Lonely    \t\t       7\tC:\\u\\src\\lonely.txt",
            "\t    Newer     \t\t      10\tC:\\u\\src\\資料\\報告書 (最終).docx",
            "\t  *EXTRA File \t\t       2\tE:\\b\\PC-A\\Docs\\写真\\古い.jpg",
        };
        var cs = RobocopyListParser.Parse(lines, Src, Mir);
        Assert.Equal(new[] { @"写真\古い.jpg" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal(new[] { @"資料\報告書 (最終).docx" }, cs.Overwrites.Select(o => o.RelativePath));
        Assert.Equal(0, cs.NewFiles);
    }

    [Fact]
    public void Parse_PathOutsideRoot_IsKeptRelative_NotThrown()
    {
        var lines = new[] { "\t  *EXTRA File \t\t       1\tF:\\other\\x.txt" };
        var cs = RobocopyListParser.Parse(lines, Src, Mir);
        var e = Assert.Single(cs.Extras);
        Assert.Equal(@"F:\other\x.txt", e.FullPath);
        Assert.Equal(@"other\x.txt", e.RelativePath);
        Assert.False(Path.IsPathRooted(e.RelativePath));
    }

    [Fact]
    public void Parse_RootPrefixWithoutSeparator_IsNotTreatedAsInsideRoot()
    {
        // "C:\u\src2\..." は "C:\u\src" の中ではない
        var lines = new[] { "\t    Newer     \t\t       1\tC:\\u\\src2\\y.txt" };
        var cs = RobocopyListParser.Parse(lines, Src, Mir);
        Assert.Equal(@"u\src2\y.txt", Assert.Single(cs.Overwrites).RelativePath);
    }
}
