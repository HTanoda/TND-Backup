using TNDBackup.Core.State;

namespace TNDBackup.Core.Run;

/// <summary>前回の成功から間もないときは何もしないで終わるための判定 (設計書 6.3 の「間引き」)。</summary>
public static class Throttle
{
    /// <summary>
    /// 強制でなく、最終成功があり、そこから minHoursBetweenRuns 時間未満なら true。
    /// minHoursBetweenRuns が 0 以下なら間引かない。
    /// </summary>
    public static bool ShouldSkip(RunState s, DateTimeOffset now, int minHoursBetweenRuns, bool force)
    {
        if (force || minHoursBetweenRuns <= 0 || s.LastSuccess is not { } last) return false;
        return now - last < TimeSpan.FromHours(minHoursBetweenRuns);
    }
}
