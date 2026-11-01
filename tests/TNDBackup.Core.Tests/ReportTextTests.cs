using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Headless;

namespace TNDBackup.Core.Tests;

/// <summary>画面なし実行 (Headless) の対象の行と締めの 1 行 (ReportText) の文言。</summary>
public class ReportTextTests
{
    static readonly DateTimeOffset At = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    static RunReport Report(RunOutcome outcome, params SourceReport[] sources)
        => new(outcome, NotRunReason.None, At, At, sources, 100, false);

    static SourceReport Source(int exitCode = 1, RobocopySummary? summary = null, SpaceShortage? space = null)
        => new(Guid.NewGuid(), "Docs", SkipReason.None, exitCode, summary, 0, 0, null, Space: space);

    [Fact]
    public void InsufficientSpace_SourceLine_SaysFailedWithRequiredAndFree()
    {
        var report = Report(RunOutcome.Failed, Source(RobocopyExitCode.Fatal, space: new SpaceShortage(3L * 1024 * 1024, 1024L * 1024)));

        var line = Assert.Single(ReportText.SourceLines(report, "--run --force --override-guard"));

        Assert.Equal("Docs: 失敗しました (保存先の空き容量が足りません: 必要 3.0 MB / 空き 1.0 MB)", line);
    }

    [Fact]
    public void UnstagedChanges_SourceLine_SaysOldVersionsMayNotHaveBeenStaged()
    {
        var summary = new RobocopySummary(3, 3, 0, 0, 1, 3 * 1024 * 1024, 3 * 1024 * 1024);
        var source = new SourceReport(Guid.NewGuid(), "Docs", SkipReason.None, 3, summary, 1, 1, null, UnstagedChanges: 2);
        var report = Report(RunReport.Classify([source]), source);

        var line = Assert.Single(ReportText.SourceLines(report, "--run --force --override-guard"));

        Assert.Equal(RunOutcome.SuccessWithWarnings, report.Outcome);
        Assert.Equal("Docs: コピー 3 件 3.0 MB / 退避 2 件 (消える 1、書き換え 1)。一覧の後に 2 件が変更され、旧版を退避できなかった可能性があります", line);
        Assert.Equal("完了 (警告あり)", ReportText.FinalLine(report, BackupSettings.Default, "(log)"));
    }

    [Theory]
    [InlineData(NotRunReason.NoSourcesConfigured, SettingsIssue.None, "実行しませんでした (対象が設定されていません)")]
    [InlineData(NotRunReason.AnotherRunInProgress, SettingsIssue.None, "実行しませんでした (別の実行が進行中です)")]
    [InlineData(NotRunReason.InvalidSettings, SettingsIssue.DuplicateDisplayName, "実行しませんでした (設定に同じ表示名か同じ Id の対象があります)")]
    [InlineData(NotRunReason.InvalidSettings, SettingsIssue.DuplicateId, "実行しませんでした (設定に同じ表示名か同じ Id の対象があります)")]
    [InlineData(NotRunReason.InvalidSettings, SettingsIssue.MissingId, "実行しませんでした (設定に Id の無い対象があります)")]
    [InlineData(NotRunReason.InvalidSettings, SettingsIssue.DataRootOverlap, "実行しませんでした (データの置き場が保存先のフォルダーと重なっています)")]
    public void NotRun_FinalLine_NamesTheReason(NotRunReason reason, SettingsIssue issue, string expected)
    {
        var report = new RunReport(RunOutcome.NotRun, reason, At, At, [], -1, false, issue);

        Assert.Equal(2, report.ExitCode);
        Assert.Equal(expected, ReportText.FinalLine(report, BackupSettings.Default, "(log)"));
    }
}
