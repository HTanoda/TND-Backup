using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;

namespace TNDBackup.Core.Notifications;

/// <summary>通知の種類。</summary>
public enum AlertKind { Failed, GuardBlocked, SetupProblem, DestinationMissing, SourcesSkipped }

/// <summary>
/// 出すべき通知 1 件。
/// </summary>
/// <param name="Reason">SetupProblem のときだけ意味を持つ (実行せずの理由)。それ以外は None。</param>
/// <param name="DisplayNames">関係する対象の表示名 (報告の並び順)。DestinationMissing と SetupProblem では空。</param>
/// <param name="Days">DestinationMissing の暦日数、または SourcesSkipped の最大の連続回数。それ以外は 0。</param>
public sealed record Alert(AlertKind Kind, NotRunReason Reason, IReadOnlyList<string> DisplayNames, int Days);

/// <summary>
/// 実行結果から通知を出すかどうかを決める純粋な関数 (I/O なし)。トーストの文言は Headless の ToastText が決める。
/// </summary>
public static class NotificationPolicy
{
    /// <summary>
    /// 出すべき通知を、失敗、歯止め、設定の問題、保存先、飛ばしの積み重ねの順に返す。
    /// お試し実行と、実行を間引いた・別の実行が進行中のときは何も出さない。
    /// </summary>
    /// <param name="stateAfter">この実行の結果を反映した後の状態 (StateStore.Apply の戻り値)。</param>
    /// <param name="today">今日の日付 (保存先が届かない日数の数え方に使う。時刻・時差の計算はしない)。</param>
    public static IReadOnlyList<Alert> Decide(BackupSettings settings, RunReport report, RunState stateAfter, DateOnly today)
    {
        if (report.DryRun || report.NotRun is NotRunReason.Throttled or NotRunReason.AnotherRunInProgress)
            return [];

        var alerts = new List<Alert>();
        var notifications = settings.Notifications;

        // (2) 失敗。OnFailure を切っていれば出さない。
        if (report.Outcome == RunOutcome.Failed && notifications.OnFailure)
        {
            var names = report.Sources.Where(s => !RobocopyExitCode.IsSuccess(s.RobocopyExitCode)).Select(s => s.DisplayName).ToList();
            alerts.Add(new Alert(AlertKind.Failed, NotRunReason.None, names, 0));
        }

        // (3) 歯止め。OnFailure に関わらず、止めた回に必ず知らせる (利用者の判断が要る)。
        var guarded = report.Sources.Where(s => s.Skip == SkipReason.GuardBlocked).Select(s => s.DisplayName).ToList();
        if (guarded.Count > 0)
            alerts.Add(new Alert(AlertKind.GuardBlocked, NotRunReason.None, guarded, 0));

        // (4) 設定の問題は待たずに知らせる。switch 式の既定の腕は書かない (値を足したときにビルドで気づく)。
        if (IsSetupProblem(report.NotRun))
            alerts.Add(new Alert(AlertKind.SetupProblem, report.NotRun, [], 0));

        // (5) 保存先に届かない日が続いたとき。起点が無ければ 1 日目。
        if (report.NotRun == NotRunReason.DestinationUnreachable)
        {
            var days = stateAfter.DestinationMissingSince is { } since
                ? today.DayNumber - DateOnly.FromDateTime(since.LocalDateTime).DayNumber + 1
                : 1;
            if (days >= notifications.OnDestinationMissingDays)
                alerts.Add(new Alert(AlertKind.DestinationMissing, NotRunReason.None, [], days));
        }

        // (6) 飛ばしが続いている対象 (歯止めは (3) で知らせ済み)。複数あっても 1 件にまとめる。
        if (report.Outcome is RunOutcome.Success or RunOutcome.SuccessWithWarnings)
        {
            var counts = stateAfter.Sources.ToDictionary(s => s.SourceId, s => s.ConsecutiveSkips);
            var repeated = report.Sources
                .Where(s => s.Skip is not (SkipReason.None or SkipReason.GuardBlocked))
                .Where(s => counts.TryGetValue(s.SourceId, out var n) && n >= notifications.OnDestinationMissingDays)
                .ToList();
            if (repeated.Count > 0)
                alerts.Add(new Alert(AlertKind.SourcesSkipped, NotRunReason.None,
                    repeated.Select(s => s.DisplayName).ToList(), repeated.Max(s => counts[s.SourceId])));
        }

        return alerts;
    }

    // 既定の腕 (_) は書かない: NotRunReason に値を足したら、通知するかどうかの決め忘れをビルドで止める (CS8509)。
    private static bool IsSetupProblem(NotRunReason reason) => reason switch
    {
        NotRunReason.MarkerMissing or NotRunReason.MarkerMismatch or NotRunReason.NoSourcesConfigured
            or NotRunReason.InvalidSettings or NotRunReason.NoDestinationConfigured or NotRunReason.InsufficientSpace => true,
        NotRunReason.None or NotRunReason.DestinationUnreachable or NotRunReason.Throttled
            or NotRunReason.AnotherRunInProgress => false,
    };
}
