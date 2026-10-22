using TNDBackup.Core.Run;
using TNDBackup.Core.State;

namespace TNDBackup.Core.Tests;

public class ThrottleTests
{
    static RunState At(DateTimeOffset? last) => new(last, null, null, null, 0, Array.Empty<SourceState>(), null);
    static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.FromHours(9));

    [Fact] public void Skip_WhenWithinMinHours() => Assert.True(Throttle.ShouldSkip(At(Now.AddHours(-19.5)), Now, 20, false));

    [Fact] public void Run_WhenPastMinHours() => Assert.False(Throttle.ShouldSkip(At(Now.AddHours(-20.5)), Now, 20, false));

    [Fact] public void Run_WhenExactlyMinHours() => Assert.False(Throttle.ShouldSkip(At(Now.AddHours(-20)), Now, 20, false));

    [Fact] public void Run_WhenNeverSucceeded() => Assert.False(Throttle.ShouldSkip(At(null), Now, 20, false));

    [Fact] public void Run_WhenForced() => Assert.False(Throttle.ShouldSkip(At(Now), Now, 20, true));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Run_WhenMinHoursIsZeroOrLess(int minHours) => Assert.False(Throttle.ShouldSkip(At(Now), Now, minHours, false));
}
