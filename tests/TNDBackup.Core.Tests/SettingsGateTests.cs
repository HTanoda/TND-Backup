using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Tests;

public class SettingsGateTests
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
    public void FindIssues_ReturnsInRunnerOrder()
    {
        // id が無い対象と、大文字小文字だけ違う表示名の組を同時に置く。Runner と同じ順 (MissingId が先)。
        var s = With(
            Src(@"C:\u\Pics", "Docs"),
            Src(@"C:\u\Music", "Music", id: Guid.Empty),
            Src(@"C:\u\Docs", "docs"));

        Assert.Equal(new[] { SettingsIssue.MissingId, SettingsIssue.DuplicateDisplayName }, SettingsGate.FindIssues(s, DataRoot));
    }

    [Fact]
    public void FindIssues_IgnoresDisabledSources()
    {
        var id = Guid.NewGuid();
        var s = With(
            Src(@"C:\u\Docs", "Docs", id: id),
            Src(@"C:\u\Docs2", "docs", enabled: false),
            Src(@"C:\u\Pics", "Pics", enabled: false, id: id),
            Src(@"C:\u\Music", "Music", enabled: false, id: Guid.Empty));

        Assert.Empty(SettingsGate.FindIssues(s, DataRoot));
    }

    [Fact]
    public void FindIssues_DataRootOverlap()
    {
        var s = With(Src(@"C:\u\Docs", "Docs"));

        Assert.Equal(new[] { SettingsIssue.DataRootOverlap }, SettingsGate.FindIssues(s, @"E:\TND Backup\data"));
        Assert.Equal(new[] { SettingsIssue.DataRootOverlap }, SettingsGate.FindIssues(s, "data"));
        Assert.Empty(SettingsGate.FindIssues(s with { Destination = null }, @"E:\TND Backup\data"));
    }
}
