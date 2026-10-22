using TNDBackup.Core.Robocopy;

namespace TNDBackup.Core.Tests;

public class RobocopySummaryParserTests
{
    [Fact]
    public void Parse_BytesRow_WithUnits()
    {
        var s = RobocopySummaryParser.Parse(new[] {
            "   Files :       782         0       782         0         0         0",
            "   Bytes :  15.347 g         0  15.347 g         0         0         0" })!;
        Assert.Equal(782, s.FilesTotal);
        Assert.Equal(0, s.FilesCopied);
        Assert.InRange(s.BytesTotal, 16_477_000_000, 16_479_000_000);
    }
    [Fact] public void Parse_NoSummary_ReturnsNull() => Assert.Null(RobocopySummaryParser.Parse(new[] { "", "garbage" }));

    [Fact]
    public void Parse_FullBlock_WithPlainBytes_MapsColumns()
    {
        var s = RobocopySummaryParser.Parse(new[] {
            "------------------------------------------------------------------------------",
            "",
            "               Total    Copied   Skipped  Mismatch    FAILED    Extras",
            "    Dirs :         3         1         2         0         0         1",
            "   Files :        10         4         5         0         1         2",
            "   Bytes :      1234       567       600         0        67        89",
            "   Times :   0:00:00   0:00:00                       0:00:00   0:00:00",
            "   Ended : 2026年10月22日 10:00:00",
        })!;
        Assert.Equal(new RobocopySummary(10, 4, 5, 1, 2, 1234, 567), s);
    }

    [Fact]
    public void Parse_MixedUnits_k_m()
    {
        var s = RobocopySummaryParser.Parse(new[] {
            "   Files :         2         1         1         0         0         0",
            "   Bytes :     1.5 m       512     1.0 k         0         0         0" })!;
        Assert.Equal(1_572_864, s.BytesTotal);
        Assert.Equal(512, s.BytesCopied);
    }

    [Fact]
    public void Parse_FilesRowWithoutBytesRow_ReturnsNull()
        => Assert.Null(RobocopySummaryParser.Parse(new[] { "   Files :         2         1         1         0         0         0" }));
}
