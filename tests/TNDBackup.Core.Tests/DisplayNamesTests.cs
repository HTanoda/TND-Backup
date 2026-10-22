using TNDBackup.Core.Destination;
using TNDBackup.Core.Sources;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DisplayNamesTests
{
    [Theory]
    [InlineData("Documents", "Documents")]
    [InlineData("Docs.", "Docs")]
    [InlineData("a:b", "a_b")]
    [InlineData("  ", "Folder")]
    [InlineData("con", "con_")]
    [InlineData("大事な書類 ", "大事な書類")]
    [InlineData("COM1", "COM1_")]
    [InlineData("Lpt9", "Lpt9_")]
    [InlineData("com10", "com10")]
    [InlineData(".venv", "_venv")]
    [InlineData("_deleted", "_deleted_")]
    [InlineData("_DELETED", "_DELETED_")]
    [InlineData("a/b", "a_b")]
    [InlineData(@"a\b", "a_b")]
    [InlineData("　", "Folder")]
    [InlineData(" ", "Folder")]
    [InlineData("　.", "Folder")]
    public void Normalize(string given, string expected) => Assert.Equal(expected, DisplayNames.Normalize(given));

    [Theory]
    [InlineData(".venv")]
    [InlineData("_deleted")]
    [InlineData("a/b")]
    [InlineData("con")]
    [InlineData("Docs.")]
    [InlineData("   ")]
    [InlineData("a:b")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(".deleted")]
    [InlineData("")]
    [InlineData("　")]
    [InlineData(" ")]
    [InlineData("　.")]
    [InlineData("\u0085")]
    public void Normalize_AlwaysPassesMirrorPathValidation(string hostile)
    {
        var layout = new DestinationLayout(TestDir.New(), "PC-A");
        var normalized = DisplayNames.Normalize(hostile);
        var ex = Record.Exception(() => layout.MirrorPath(normalized));
        Assert.Null(ex);
    }

    [Fact]
    public void MakeUnique_AppendsCounter_CaseInsensitive()
        => Assert.Equal(new[] { "Documents", "documents (2)", "Documents (3)" }, DisplayNames.MakeUnique(new[] { "Documents", "documents", "Documents" }));

    [Fact]
    public void MakeUnique_DoesNotCollideWithAnExistingCounterName()
        => Assert.Equal(new[] { "A", "A (2)", "a (3)" }, DisplayNames.MakeUnique(new[] { "A", "A (2)", "a" }));
}
