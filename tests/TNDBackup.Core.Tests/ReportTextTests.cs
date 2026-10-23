using TNDBackup.Cli;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Tests;

/// <summary>Cli の対象の行と締めの 1 行 (ReportText) の文言。</summary>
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
}
