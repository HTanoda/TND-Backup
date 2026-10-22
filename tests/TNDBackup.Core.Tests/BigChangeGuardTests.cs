using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Tests;

public class BigChangeGuardTests
{
    static ChangeSet Cs(int extras, int overwrites) => new(
        Enumerable.Range(0, extras).Select(i => new ChangeItem($@"E:\m\e{i}", $"e{i}", 1, ChangeKind.Extra)).ToList(),
        Enumerable.Range(0, overwrites).Select(i => new ChangeItem($@"C:\s\o{i}", $"o{i}", 1, ChangeKind.Newer)).ToList(), 0, 0);
    static readonly BigChangeGuardSettings G = new(0.5, 100);

    [Fact] public void Blocked_WhenOverRatioAndOverMinFiles() => Assert.True(BigChangeGuard.Evaluate(Cs(60, 41), 200, G, false).Blocked);
    [Fact] public void NotBlocked_AtExactlyMinFiles() => Assert.False(BigChangeGuard.Evaluate(Cs(100, 0), 10, G, false).Blocked);
    [Fact] public void NotBlocked_AtExactlyRatio() => Assert.False(BigChangeGuard.Evaluate(Cs(101, 0), 202, G, false).Blocked);
    [Fact] public void NotBlocked_WhenOverride() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 10, G, true).Blocked);
    [Fact] public void NotBlocked_WhenRatioZero() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 10, new(0, 100), false).Blocked);
    [Fact] public void NotBlocked_WhenMirrorEmpty() => Assert.False(BigChangeGuard.Evaluate(Cs(500, 0), 0, G, false).Blocked);

    [Fact]
    public void Verdict_ReportsStagedCountMirrorFilesAndRatio()
    {
        var v = BigChangeGuard.Evaluate(Cs(60, 41), 200, G, false);
        Assert.Equal(101, v.StagedCount);
        Assert.Equal(200, v.MirrorFiles);
        Assert.Equal(101 / 200.0, v.Ratio);
    }

    [Fact]
    public void Verdict_RatioIsZero_WhenMirrorEmpty()
        => Assert.Equal(0, BigChangeGuard.Evaluate(Cs(500, 0), 0, G, false).Ratio);

    [Fact]
    public void Overwrites_CountTowardStaged()
        => Assert.True(BigChangeGuard.Evaluate(Cs(0, 101), 200, G, false).Blocked);
}
