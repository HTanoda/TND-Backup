using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Tests;

public class SettingsEditorTests
{
    const string DataRoot = @"C:\Users\u\AppData\Local\TND\TNDBackup";

    static BackupSettings With(params SourceSettings[] sources)
        => BackupSettings.Default with
        {
            Destination = new DestinationSettings(@"E:\TND Backup", Guid.NewGuid()),
            Sources = sources,
        };

    static SourceSettings Src(string path, string name, bool enabled = true, Guid? id = null)
        => new(id ?? Guid.NewGuid(), path, name, enabled, [], []);

    [Fact]
    public void Validate_NoDestination_IsBlocking()
    {
        var s = With(Src(@"C:\u\Docs", "Docs")) with { Destination = null };

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.NoDestination, null, true), p);
    }

    [Fact]
    public void Validate_NoEnabledSources_IsBlocking()
    {
        var s = With(Src(@"C:\u\Docs", "Docs", enabled: false));

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.NoEnabledSources, null, true), p);
    }

    [Fact]
    public void Validate_InvalidSourcePath_IsBlocking()
    {
        var bad = Src("Documents", "Documents");
        var s = With(Src(@"C:\u\Docs", "Docs"), bad);

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.InvalidSourcePath, bad.Id, true), p);
    }

    [Fact]
    public void Validate_DuplicatePath_IsRejected()
    {
        var first = Src(@"C:\u\Docs", "Docs");
        var second = Src(@"c:\U\DOCS\", "Docs2");
        var s = With(first, second);

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.DuplicatePath, second.Id, true), p);
    }

    [Fact]
    public void Validate_NestedSources_Warns()
    {
        var outer = Src(@"C:\u", "u");
        var inner = Src(@"C:\u\Docs", "Docs");
        var s = With(outer, inner);

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.NestedSources, inner.Id, false), p);
    }

    [Fact]
    public void Validate_SourceNestedWithDestination_Warns()
    {
        var inside = Src(@"E:\TND Backup\x", "x");
        var s = With(Src(@"C:\u\Docs", "Docs"), inside);

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(new SettingsProblem(SettingsProblemKind.SourceNestedWithDestination, inside.Id, false), p);
    }

    [Fact]
    public void Validate_MapsGateIssues()
    {
        var s = With(Src(@"C:\u\Docs", "Docs"), Src(@"C:\u\Docs2", "docs"));

        var p = Assert.Single(SettingsEditor.Validate(s, DataRoot));
        Assert.Equal(SettingsProblemKind.DuplicateDisplayName, p.Kind);
        Assert.True(p.Blocking);
    }

    [Fact]
    public void CanAddPath_SamePath_False_WithReason()
    {
        // 無効の対象も「既存」として数える
        var s = With(Src(@"C:\u\Docs", "Docs", enabled: false));

        Assert.False(SettingsEditor.CanAddPath(s, @"c:\U\DOCS\", out var reason));
        Assert.Equal(SettingsProblemKind.DuplicatePath, reason);

        Assert.False(SettingsEditor.CanAddPath(s, "Documents", out reason));
        Assert.Equal(SettingsProblemKind.InvalidSourcePath, reason);

        Assert.True(SettingsEditor.CanAddPath(s, @"C:\u\Docs\Sub", out reason));
        Assert.Null(reason);
    }

    [Theory]
    [InlineData(@"C:\Users\u\Documents", "Documents")]
    [InlineData(@"D:\", "Drive D")]
    [InlineData(@"\\nas\share\", "share")]
    [InlineData(@"C:\x\Docs.", "Docs")]
    public void DisplayNameFor_UsesLeaf_NormalizedAndDriveRootNamed(string path, string expected)
        => Assert.Equal(expected, SettingsEditor.DisplayNameFor(path));

    [Fact]
    public void NewSource_UniqueName_AndNewId()
    {
        var existing = Src(@"D:\old\Documents", "Documents", enabled: false);
        var s = With(existing);

        var n = SettingsEditor.NewSource(@"C:\Users\u\Documents", s);

        Assert.Equal("Documents (2)", n.DisplayName);
        Assert.NotEqual(Guid.Empty, n.Id);
        Assert.NotEqual(existing.Id, n.Id);
        Assert.Equal(@"C:\Users\u\Documents", n.Path);
        Assert.True(n.Enabled);
        Assert.Empty(n.ExcludeDirNames);
        Assert.Empty(n.ExcludePaths);
    }
}
