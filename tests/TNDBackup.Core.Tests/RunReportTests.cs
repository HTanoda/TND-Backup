using TNDBackup.Core.Run;

namespace TNDBackup.Core.Tests;

public class RunReportTests
{
    static SourceReport Ok(string n) => new(Guid.NewGuid(), n, SkipReason.None, 1, null, 0, 0, null);

    [Fact] public void Classify_AllOk_Success() => Assert.Equal(RunOutcome.Success, RunReport.Classify(new[] { Ok("a"), Ok("b") }));

    [Fact] public void Classify_OneSkipped_Warnings() => Assert.Equal(RunOutcome.SuccessWithWarnings, RunReport.Classify(new[] { Ok("a"), Ok("b") with { Skip = SkipReason.SourceEmpty } }));

    [Fact] public void Classify_OneFailed_Failed_EvenWithSkips() => Assert.Equal(RunOutcome.Failed, RunReport.Classify(new[] { Ok("a") with { RobocopyExitCode = 8 }, Ok("b") with { Skip = SkipReason.SourceMissing } }));

    [Fact] public void Classify_NoSources_Success() => Assert.Equal(RunOutcome.Success, RunReport.Classify(Array.Empty<SourceReport>()));

    [Fact] public void Classify_UnstagedChanges_Warnings() => Assert.Equal(RunOutcome.SuccessWithWarnings, RunReport.Classify(new[] { Ok("a"), Ok("b") with { UnstagedChanges = 1 } }));

    [Fact] public void Classify_UnstagedChangesWithFailure_Failed() => Assert.Equal(RunOutcome.Failed, RunReport.Classify(new[] { Ok("a") with { RobocopyExitCode = 16 }, Ok("b") with { UnstagedChanges = 1 } }));

    [Fact]
    public void Equality_ComparesSettingsIssue()
    {
        var t = DateTimeOffset.Now;
        var a = new RunReport(RunOutcome.NotRun, NotRunReason.InvalidSettings, t, t, Array.Empty<SourceReport>(), 0, false, SettingsIssue.DuplicateId);
        Assert.NotEqual(a, a with { SettingsIssue = SettingsIssue.MissingId });
    }

    [Fact] public void Classify_ExitCode7_IsStillSuccess() => Assert.Equal(RunOutcome.Success, RunReport.Classify(new[] { Ok("a") with { RobocopyExitCode = 7 } }));

    [Fact] public void Classify_ExitCode16_Failed() => Assert.Equal(RunOutcome.Failed, RunReport.Classify(new[] { Ok("a") with { RobocopyExitCode = 16 } }));

    [Theory]
    [InlineData(RunOutcome.Success, 0)]
    [InlineData(RunOutcome.SuccessWithWarnings, 0)]
    [InlineData(RunOutcome.Failed, 1)]
    [InlineData(RunOutcome.NotRun, 2)]
    public void ExitCode(RunOutcome o, int code) => Assert.Equal(code, (new RunReport(o, NotRunReason.None, DateTimeOffset.Now, DateTimeOffset.Now, Array.Empty<SourceReport>(), 0, false)).ExitCode);

    [Fact]
    public void StagingFailures_DefaultsToZero()
        => Assert.Equal(0, Ok("a").StagingFailures);

    [Fact]
    public void Equality_ComparesSourcesByContent()
    {
        var t = DateTimeOffset.Now;
        var id = Guid.NewGuid();
        RunReport Make() => new(RunOutcome.Success, NotRunReason.None, t, t,
            new[] { new SourceReport(id, "A", SkipReason.None, 1, null, 0, 0, null) }, 5, false);
        Assert.Equal(Make(), Make());
        Assert.Equal(Make().GetHashCode(), Make().GetHashCode());
        Assert.NotEqual(Make(), Make() with { Sources = Array.Empty<SourceReport>() });
    }
}
