using TNDBackup.Core.Notifications;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;

namespace TNDBackup.Core.Tests;

/// <summary>実行結果から、トースト通知を出すかどうかと種類を決める純粋な関数 (NotificationPolicy.Decide)。</summary>
public class NotificationPolicyTests
{
    static readonly DateTimeOffset At = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    // 日付の切り出しは DateTimeOffset.LocalDateTime を使うので、テストの時刻もこの PC の現地時刻で作る (時差に依らず同じ日になる)。
    static DateTimeOffset LocalNoon(int month, int day)
    {
        var local = new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    static SourceReport Src(string name, SkipReason skip = SkipReason.None, int exitCode = 1)
        => new(Guid.NewGuid(), name, skip, exitCode, null, 0, 0, null);

    static RunReport Report(RunOutcome outcome, params SourceReport[] sources)
        => new(outcome, NotRunReason.None, At, At, sources, 100, false);

    static RunReport NotRun(NotRunReason reason)
        => new(RunOutcome.NotRun, reason, At, At, Array.Empty<SourceReport>(), 0, false);

    static SourceState Skips(SourceReport s, int count)
        => new(s.SourceId, null, count, s.Skip);

    static RunState State(DateTimeOffset? missingSince = null, params SourceState[] sources)
        => new(null, At, null, missingSince, missingSince is null ? 0 : 1, sources, null);

    static BackupSettings Settings(bool onFailure = true, int days = 3)
        => BackupSettings.Default with { Notifications = new NotificationSettings(onFailure, days) };

    static readonly DateOnly Oct23 = new(2026, 10, 23);
    static readonly DateOnly Oct24 = new(2026, 10, 24);

    [Fact]
    public void Decide_DryRun_IsEmpty()
    {
        var failed = Src("Docs", exitCode: 8);
        var report = Report(RunOutcome.Failed, failed) with { DryRun = true };

        Assert.Empty(NotificationPolicy.Decide(Settings(), report, State(), Oct24));
    }

    [Fact]
    public void Decide_Throttled_IsEmpty()
        => Assert.Empty(NotificationPolicy.Decide(Settings(), NotRun(NotRunReason.Throttled), State(), Oct24));

    // Review Focus 2: 別の実行が進行中のときは、後から来た側は何も言わない (先の実行が結果を知らせる)。
    [Fact]
    public void Decide_AnotherRunInProgress_IsSilent()
        => Assert.Empty(NotificationPolicy.Decide(Settings(), NotRun(NotRunReason.AnotherRunInProgress), State(), Oct24));

    [Fact]
    public void Decide_Failed_WithOnFailure_ListsFailedSources()
    {
        var ok = Src("Pictures", exitCode: 1);
        var bad = Src("Documents", exitCode: 8);
        var report = Report(RunOutcome.Failed, ok, bad);

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(onFailure: true), report, State(), Oct24));

        Assert.Equal(AlertKind.Failed, alert.Kind);
        Assert.Equal(["Documents"], alert.DisplayNames);
    }

    [Fact]
    public void Decide_Failed_WithoutOnFailure_IsEmpty_UnlessGuard()
    {
        var bad = Src("Documents", exitCode: 8);
        var failedOnly = Report(RunOutcome.Failed, bad);
        Assert.Empty(NotificationPolicy.Decide(Settings(onFailure: false), failedOnly, State(), Oct24));

        // 歯止めで止めた対象がある場合は OnFailure に関わらず GuardBlocked だけが出る。
        var guarded = Src("Pictures", SkipReason.GuardBlocked, exitCode: 0);
        var withGuard = Report(RunOutcome.Failed, bad, guarded);

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(onFailure: false), withGuard, State(), Oct24));

        Assert.Equal(AlertKind.GuardBlocked, alert.Kind);
        Assert.Equal(["Pictures"], alert.DisplayNames);
    }

    [Fact]
    public void Decide_GuardBlocked_IsImmediate()
    {
        var ok = Src("Documents");
        var guarded = Src("Pictures", SkipReason.GuardBlocked, exitCode: 0);
        var report = Report(RunOutcome.SuccessWithWarnings, ok, guarded);

        // ConsecutiveSkips が 1 回目でも、歯止めはすぐ知らせる。
        var alert = Assert.Single(NotificationPolicy.Decide(Settings(), report, State(null, Skips(guarded, 1)), Oct24));

        Assert.Equal(AlertKind.GuardBlocked, alert.Kind);
        Assert.Equal(["Pictures"], alert.DisplayNames);
    }

    [Theory]
    [InlineData(NotRunReason.MarkerMismatch)]
    [InlineData(NotRunReason.MarkerMissing)]
    [InlineData(NotRunReason.NoSourcesConfigured)]
    [InlineData(NotRunReason.InvalidSettings)]
    [InlineData(NotRunReason.NoDestinationConfigured)]
    [InlineData(NotRunReason.InsufficientSpace)]
    public void Decide_SetupProblems_AreImmediate(NotRunReason reason)
    {
        var alert = Assert.Single(NotificationPolicy.Decide(Settings(), NotRun(reason), State(), Oct24));

        Assert.Equal(AlertKind.SetupProblem, alert.Kind);
        Assert.Equal(reason, alert.Reason);
    }

    [Fact]
    public void Decide_DestinationMissing_Day2_Of3_IsEmpty()
    {
        // since = 10/22 12:00、today = 10/23 -> 2 日目。しきい値 3 には届かない。
        var state = State(LocalNoon(10, 22));

        Assert.Empty(NotificationPolicy.Decide(Settings(days: 3), NotRun(NotRunReason.DestinationUnreachable), state, Oct23));
    }

    [Fact]
    public void Decide_DestinationMissing_Day3_Of3_Alerts_WithDays3()
    {
        // today = 10/24 -> 3 日目。
        var state = State(LocalNoon(10, 22));

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(days: 3), NotRun(NotRunReason.DestinationUnreachable), state, Oct24));

        Assert.Equal(AlertKind.DestinationMissing, alert.Kind);
        Assert.Equal(3, alert.Days);
    }

    [Fact]
    public void Decide_DestinationMissing_SinceNull_CountsAsDay1()
    {
        // 起点が無ければ 1 日目: しきい値 1 なら出て、3 なら出ない。
        var report = NotRun(NotRunReason.DestinationUnreachable);

        Assert.Empty(NotificationPolicy.Decide(Settings(days: 3), report, State(null), Oct24));

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(days: 1), report, State(null), Oct24));
        Assert.Equal(AlertKind.DestinationMissing, alert.Kind);
        Assert.Equal(1, alert.Days);
    }

    [Fact]
    public void Decide_SourceSkipped_BelowThreshold_IsEmpty()
    {
        var a = Src("Documents", SkipReason.SourceMissing, exitCode: 0);
        var report = Report(RunOutcome.SuccessWithWarnings, a);

        Assert.Empty(NotificationPolicy.Decide(Settings(days: 3), report, State(null, Skips(a, 2)), Oct24));
    }

    [Fact]
    public void Decide_SourceSkipped_AtThreshold_AlertsOnce_WithAllNames()
    {
        var a = Src("Documents", SkipReason.SourceMissing, exitCode: 0);
        var b = Src("Pictures", SkipReason.SourceEmpty, exitCode: 0);
        var report = Report(RunOutcome.SuccessWithWarnings, a, b);

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(days: 3), report, State(null, Skips(a, 3), Skips(b, 3)), Oct24));

        Assert.Equal(AlertKind.SourcesSkipped, alert.Kind);
        Assert.Equal(["Documents", "Pictures"], alert.DisplayNames);
        Assert.Equal(3, alert.Days);
    }

    [Fact]
    public void Decide_SourceSkipped_NamesOnlyThoseAtThreshold_DaysIsLargestCount()
    {
        var a = Src("Documents", SkipReason.SourceMissing, exitCode: 0);
        var b = Src("Pictures", SkipReason.SourceMissing, exitCode: 0);
        var c = Src("Music", SkipReason.SourceMissing, exitCode: 0);
        var report = Report(RunOutcome.SuccessWithWarnings, a, b, c);
        var state = State(null, Skips(a, 3), Skips(b, 5), Skips(c, 2));

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(days: 3), report, state, Oct24));

        Assert.Equal(["Documents", "Pictures"], alert.DisplayNames);
        Assert.Equal(5, alert.Days);
    }

    [Fact]
    public void Decide_SourceSkipped_NotReportedWhenRunFailed()
    {
        // 失敗した実行では、飛ばしの積み重ねの通知は出さない (失敗の通知が先に出る)。
        var skipped = Src("Documents", SkipReason.SourceMissing, exitCode: 0);
        var bad = Src("Pictures", exitCode: 8);
        var report = Report(RunOutcome.Failed, skipped, bad);

        var alert = Assert.Single(NotificationPolicy.Decide(Settings(), report, State(null, Skips(skipped, 4)), Oct24));

        Assert.Equal(AlertKind.Failed, alert.Kind);
    }

    [Fact]
    public void Decide_SourceSkipped_ExcludesGuardBlocked_EvenAtThreshold()
    {
        // 歯止めで止めた対象は (3) で知らせ済み。連続回数が閾値以上でも飛ばしの積み重ね (6) には入れない (二重に知らせない)。
        var guarded = Src("Pictures", SkipReason.GuardBlocked, exitCode: 0);
        var skipped = Src("Music", SkipReason.SourceMissing, exitCode: 0);
        var report = Report(RunOutcome.SuccessWithWarnings, guarded, skipped);
        var state = State(null, Skips(guarded, 4), Skips(skipped, 3));

        var alerts = NotificationPolicy.Decide(Settings(days: 3), report, state, Oct24);

        Assert.Equal([AlertKind.GuardBlocked, AlertKind.SourcesSkipped], alerts.Select(a => a.Kind));
        Assert.Equal(["Pictures"], alerts[0].DisplayNames);
        Assert.Equal(["Music"], alerts[1].DisplayNames);
        Assert.Equal(3, alerts[1].Days);                   // 歯止めの 4 回は最大の連続回数に入らない
    }

    [Fact]
    public void Decide_Order_IsFailedGuardSetupDestinationSources()
    {
        // 規則の順序そのものを固定する。実際の実行では同時に起きない組 (失敗と実行せず) も、判定関数としては
        // 入力どおりに規則の順で並べることを、人工の報告で確かめる。

        // 失敗 -> 歯止め -> 設定の問題
        var bad = Src("Documents", exitCode: 8);
        var guarded = Src("Pictures", SkipReason.GuardBlocked, exitCode: 0);
        var failedGuardSetup = Report(RunOutcome.Failed, bad, guarded) with { NotRun = NotRunReason.MarkerMismatch };
        Assert.Equal(
            [AlertKind.Failed, AlertKind.GuardBlocked, AlertKind.SetupProblem],
            NotificationPolicy.Decide(Settings(), failedGuardSetup, State(), Oct24).Select(a => a.Kind));

        // 歯止め -> 保存先 -> 飛ばしの積み重ね
        var skipped = Src("Music", SkipReason.SourceMissing, exitCode: 0);
        var guardDestSkips = Report(RunOutcome.SuccessWithWarnings, guarded, skipped) with { NotRun = NotRunReason.DestinationUnreachable };
        var state = State(LocalNoon(10, 22), Skips(guarded, 1), Skips(skipped, 3));
        Assert.Equal(
            [AlertKind.GuardBlocked, AlertKind.DestinationMissing, AlertKind.SourcesSkipped],
            NotificationPolicy.Decide(Settings(days: 3), guardDestSkips, state, Oct24).Select(a => a.Kind));
    }
}
