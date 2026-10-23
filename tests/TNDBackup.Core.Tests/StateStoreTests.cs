using TNDBackup.Core.Run;
using TNDBackup.Core.State;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class StateStoreTests
{
    static readonly DateTimeOffset T = new(2026, 10, 22, 12, 9, 0, TimeSpan.FromHours(9));

    static RunState Empty() => StateStore.Load(Path.Combine(TestDir.New(), "none.json"));

    static SourceReport Src(Guid id, SkipReason skip = SkipReason.None, int exit = 1)
        => new(id, "S", skip, exit, null, 0, 0, null);

    static RunReport Run(RunOutcome o, DateTimeOffset at, params SourceReport[] sources)
        => new(o, NotRunReason.None, at.AddMinutes(-9), at, sources, 0, false);

    static RunReport NotRun(NotRunReason why, DateTimeOffset at)
        => new(RunOutcome.NotRun, why, at, at, Array.Empty<SourceReport>(), 0, false);

    [Fact]
    public void Apply_WarningsUpdateGlobalButNotSkippedSource()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var t = new DateTimeOffset(2026, 10, 22, 12, 9, 0, TimeSpan.FromHours(9));
        var r = new RunReport(RunOutcome.SuccessWithWarnings, NotRunReason.None, t.AddMinutes(-9), t,
            new[] { new SourceReport(a, "A", SkipReason.None, 1, null, 0, 0, null), new SourceReport(b, "B", SkipReason.SourceEmpty, 0, null, 0, 0, null) }, 0, false);
        var s = StateStore.Apply(StateStore.Load(Path.Combine(TestDir.New(), "none.json")), r);
        Assert.Equal(t, s.LastSuccess);
        Assert.Equal(t, s.Sources.Single(x => x.SourceId == a).LastSuccess);
        Assert.Null(s.Sources.Single(x => x.SourceId == b).LastSuccess);
        Assert.Equal(1, s.Sources.Single(x => x.SourceId == b).ConsecutiveSkips);
    }

    [Fact]
    public void Apply_DestinationUnreachable_CountsRuns_AndResetsWhenBack()
    {
        var t = DateTimeOffset.Now;
        RunReport NotRun(DateTimeOffset at) => new(RunOutcome.NotRun, NotRunReason.DestinationUnreachable, at, at, Array.Empty<SourceReport>(), 0, false);
        var s = StateStore.Apply(StateStore.Apply(new RunState(null, null, null, null, 0, Array.Empty<SourceState>(), null), NotRun(t)), NotRun(t.AddDays(1)));
        Assert.Equal(t, s.DestinationMissingSince); Assert.Equal(2, s.DestinationMissingRuns);
        var back = StateStore.Apply(s, new RunReport(RunOutcome.Success, NotRunReason.None, t.AddDays(2), t.AddDays(2), Array.Empty<SourceReport>(), 0, false));
        Assert.Null(back.DestinationMissingSince); Assert.Equal(0, back.DestinationMissingRuns);
    }

    [Fact]
    public void SaveLoad_RoundTrip()
    {
        var p = Path.Combine(TestDir.New(), "state.json");
        var s = new RunState(DateTimeOffset.Now, DateTimeOffset.Now, RunOutcome.Success, null, 0, Array.Empty<SourceState>(), null);
        StateStore.Save(p, s);
        Assert.Equal(s, StateStore.Load(p));
    }

    [Fact]
    public void SaveLoad_RoundTrip_WithSourcesAndLastReport()
    {
        var p = Path.Combine(TestDir.New(), "state.json");
        var id = Guid.NewGuid();
        var report = new RunReport(RunOutcome.SuccessWithWarnings, NotRunReason.None, T.AddMinutes(-5), T,
            new[]
            {
                new SourceReport(id, "Docs", SkipReason.GuardBlocked, 0,
                    new Robocopy.RobocopySummary(10, 2, 8, 0, 1, 1000, 200), 3, 4, new GuardVerdict(true, 7, 10, 0.7), 1),
            }, 12345, false);
        var s = new RunState(T, T, RunOutcome.SuccessWithWarnings, T.AddDays(-1), 2,
            new[] { new SourceState(id, T.AddDays(-3), 2, SkipReason.GuardBlocked) }, report);
        StateStore.Save(p, s);
        var loaded = StateStore.Load(p);
        Assert.Equal(s, loaded);
        Assert.Contains("\"guardBlocked\"", File.ReadAllText(p), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyState()
    {
        var s = Empty();
        Assert.Null(s.LastSuccess); Assert.Null(s.LastRun); Assert.Null(s.LastOutcome);
        Assert.Null(s.DestinationMissingSince); Assert.Equal(0, s.DestinationMissingRuns);
        Assert.Empty(s.Sources); Assert.Null(s.LastReport);
    }

    [Fact]
    public void Load_MissingSourcesProperty_GivesEmptyList()
    {
        var p = Path.Combine(TestDir.New(), "state.json");
        File.WriteAllText(p, "{ \"destinationMissingRuns\": 3 }");
        var s = StateStore.Load(p);
        Assert.Equal(3, s.DestinationMissingRuns);
        Assert.NotNull(s.Sources);
        Assert.Empty(s.Sources);
    }

    [Fact]
    public void Load_Corrupt_ThrowsStateLoadException_WithInner()
    {
        var p = Path.Combine(TestDir.New(), "state.json");
        File.WriteAllText(p, "{ not json");
        var e = Assert.Throws<StateLoadException>(() => StateStore.Load(p));
        Assert.NotNull(e.InnerException);
    }

    [Fact]
    public void Apply_Success_SetsLastSuccessLastRunLastOutcomeAndLastReport()
    {
        var a = Guid.NewGuid();
        var r = Run(RunOutcome.Success, T, Src(a));
        var s = StateStore.Apply(Empty(), r);
        Assert.Equal(T, s.LastSuccess); Assert.Equal(T, s.LastRun);
        Assert.Equal(RunOutcome.Success, s.LastOutcome);
        Assert.Same(r, s.LastReport);
    }

    [Fact]
    public void Apply_Failed_KeepsLastSuccess_ButUpdatesRunOutcomeAndReport()
    {
        var a = Guid.NewGuid();
        var prev = StateStore.Apply(Empty(), Run(RunOutcome.Success, T, Src(a)));
        var r = Run(RunOutcome.Failed, T.AddDays(1), Src(a, exit: 8));
        var s = StateStore.Apply(prev, r);
        Assert.Equal(T, s.LastSuccess);
        Assert.Equal(T.AddDays(1), s.LastRun);
        Assert.Equal(RunOutcome.Failed, s.LastOutcome);
        Assert.Same(r, s.LastReport);
    }

    [Fact]
    public void Apply_FailedSource_KeepsLastSuccessSkipsAndLastSkip()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.SuccessWithWarnings, null, 0,
            new[] { new SourceState(a, T.AddDays(-2), 2, SkipReason.SourceEmpty) }, null);
        var s = StateStore.Apply(prev, Run(RunOutcome.Failed, T.AddDays(1), Src(a, exit: 8)));
        var st = s.Sources.Single();
        Assert.Equal(T.AddDays(-2), st.LastSuccess);
        Assert.Equal(2, st.ConsecutiveSkips);
        Assert.Equal(SkipReason.SourceEmpty, st.LastSkip);
    }

    [Fact]
    public void Apply_SuccessfulSource_ResetsConsecutiveSkipsAndLastSkip()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.SuccessWithWarnings, null, 0,
            new[] { new SourceState(a, T.AddDays(-5), 4, SkipReason.GuardBlocked) }, null);
        var s = StateStore.Apply(prev, Run(RunOutcome.Success, T.AddDays(1), Src(a)));
        var st = s.Sources.Single();
        Assert.Equal(T.AddDays(1), st.LastSuccess);
        Assert.Equal(0, st.ConsecutiveSkips);
        Assert.Equal(SkipReason.None, st.LastSkip);
    }

    [Fact]
    public void Apply_SkippedSource_IncrementsConsecutiveSkips_AndKeepsLastSuccess()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.Success, null, 0,
            new[] { new SourceState(a, T, 1, SkipReason.SourceMissing) }, null);
        var s = StateStore.Apply(prev, Run(RunOutcome.SuccessWithWarnings, T.AddDays(1), Src(a, SkipReason.SourceUnreachable, 0)));
        var st = s.Sources.Single();
        Assert.Equal(T, st.LastSuccess);
        Assert.Equal(2, st.ConsecutiveSkips);
        Assert.Equal(SkipReason.SourceUnreachable, st.LastSkip);
    }

    [Fact]
    public void Apply_SourceAbsentFromReport_IsKeptAsItWas()
    {
        var a = Guid.NewGuid(); var gone = Guid.NewGuid();
        var kept = new SourceState(gone, T.AddDays(-9), 3, SkipReason.SourceMissing);
        var prev = new RunState(T, T, RunOutcome.Success, null, 0, new[] { kept }, null);
        var s = StateStore.Apply(prev, Run(RunOutcome.Success, T.AddDays(1), Src(a)));
        Assert.Equal(2, s.Sources.Count);
        Assert.Equal(kept, s.Sources.Single(x => x.SourceId == gone));
        Assert.Equal(T.AddDays(1), s.Sources.Single(x => x.SourceId == a).LastSuccess);
    }

    [Fact]
    public void Apply_DoesNotMutatePrevious()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.Success, null, 0, new[] { new SourceState(a, T, 0, SkipReason.None) }, null);
        _ = StateStore.Apply(prev, Run(RunOutcome.SuccessWithWarnings, T.AddDays(1), Src(a, SkipReason.SourceEmpty, 0)));
        Assert.Equal(0, prev.Sources.Single().ConsecutiveSkips);
        Assert.Equal(T, prev.LastRun);
    }

    [Fact]
    public void Apply_DestinationUnreachable_KeepsLastSuccess_AndSetsSinceOnlyOnce()
    {
        var prev = StateStore.Apply(Empty(), Run(RunOutcome.Success, T));
        var s1 = StateStore.Apply(prev, NotRun(NotRunReason.DestinationUnreachable, T.AddDays(1)));
        var s2 = StateStore.Apply(s1, NotRun(NotRunReason.DestinationUnreachable, T.AddDays(2)));
        Assert.Equal(T, s2.LastSuccess);
        Assert.Equal(T.AddDays(1), s2.DestinationMissingSince);
        Assert.Equal(2, s2.DestinationMissingRuns);
        Assert.Equal(RunOutcome.NotRun, s2.LastOutcome);
    }

    [Theory]
    [InlineData(NotRunReason.MarkerMissing)]
    [InlineData(NotRunReason.MarkerMismatch)]
    [InlineData(NotRunReason.InsufficientSpace)]
    public void Apply_NotRunButDestinationReachable_ResetsDestinationMissing(NotRunReason why)
    {
        var missing = new RunState(null, null, null, T, 2, Array.Empty<SourceState>(), null);
        var s = StateStore.Apply(missing, NotRun(why, T.AddDays(1)));
        Assert.Null(s.DestinationMissingSince);
        Assert.Equal(0, s.DestinationMissingRuns);
    }

    [Theory]
    [InlineData(NotRunReason.Throttled)]
    [InlineData(NotRunReason.NoDestinationConfigured)]
    [InlineData(NotRunReason.NoSourcesConfigured)]
    [InlineData(NotRunReason.InvalidSettings)]
    [InlineData(NotRunReason.AnotherRunInProgress)]
    public void Apply_NotRunWithoutReachingDestination_LeavesDestinationMissingAlone(NotRunReason why)
    {
        var missing = new RunState(null, null, null, T, 2, Array.Empty<SourceState>(), null);
        var s = StateStore.Apply(missing, NotRun(why, T.AddDays(1)));
        Assert.Equal(T, s.DestinationMissingSince);
        Assert.Equal(2, s.DestinationMissingRuns);
        Assert.Equal(T.AddDays(1), s.LastRun);
    }

    [Fact]
    public void Apply_NotRun_DoesNotTouchSources()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.Success, null, 0, new[] { new SourceState(a, T, 1, SkipReason.SourceEmpty) }, null);
        var s = StateStore.Apply(prev, NotRun(NotRunReason.Throttled, T.AddHours(1)));
        Assert.Equal(prev.Sources, s.Sources);
    }

    [Fact]
    public void Apply_DryRun_OnlyRecordsLastReport()
    {
        var a = Guid.NewGuid();
        var prev = new RunState(T, T, RunOutcome.Success, null, 0, new[] { new SourceState(a, T, 0, SkipReason.None) }, null);
        var r = Run(RunOutcome.SuccessWithWarnings, T.AddDays(1), Src(a, SkipReason.SourceEmpty, 0)) with { DryRun = true };
        var s = StateStore.Apply(prev, r);
        Assert.Same(r, s.LastReport);
        Assert.Equal(prev with { LastReport = r }, s);
    }
}
