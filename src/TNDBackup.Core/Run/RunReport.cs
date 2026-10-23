using System.Text.Json.Serialization;
using TNDBackup.Core.Robocopy;

namespace TNDBackup.Core.Run;

/// <summary>実行全体の結果の区分 (設計書 6.3 手順 8)。</summary>
public enum RunOutcome { Success, SuccessWithWarnings, Failed, NotRun }

/// <summary>
/// 対象を飛ばした理由 (警告。ミラーは変更しない)。空き容量の不足は飛ばしではなく、その対象の失敗 (SourceReport.Space)。
/// </summary>
public enum SkipReason { None, SourceMissing, SourceUnreachable, SourceEmpty, GuardBlocked, NestedWithDestination }

/// <summary>
/// 実行せずに終わった理由 (Outcome が NotRun のとき)。InsufficientSpace は互換のために残しているが、
/// BackupRunner は使わない (空き容量は対象ごとに一覧の直後で判定し、足りない対象を失敗にする)。
/// </summary>
public enum NotRunReason { None, DestinationUnreachable, MarkerMissing, MarkerMismatch, Throttled, InsufficientSpace, NoDestinationConfigured }

/// <summary>保存先の空き容量が足りなかった (その対象は失敗)。</summary>
/// <param name="RequiredBytes">一覧から見込んだ、この対象で書き込む量 (新規 + 上書き)。</param>
/// <param name="FreeBytes">一覧の直後に確かめ直した保存先の空き容量。</param>
public sealed record SpaceShortage(long RequiredBytes, long FreeBytes);

/// <param name="StagingFailures">退避できなかった項目の数。1 件でもあればその対象は本番の複製をせず失敗扱いにする。</param>
/// <param name="Space">空き容量が足りずに失敗した (終了コード 16) ときの見込みと空き。それ以外は null。</param>
public sealed record SourceReport(
    Guid SourceId,
    string DisplayName,
    SkipReason Skip,
    int RobocopyExitCode,
    RobocopySummary? Summary,
    int StagedExtras,
    int StagedOverwrites,
    GuardVerdict? Guard,
    int StagingFailures = 0,
    SpaceShortage? Space = null);

public sealed record RunReport(
    RunOutcome Outcome,
    NotRunReason NotRun,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    IReadOnlyList<SourceReport> Sources,
    long DestinationFreeBytes,
    bool DryRun)
{
    /// <summary>プロセスの終了コード。成功と警告つき成功は 0、失敗は 1、実行せずは 2。</summary>
    [JsonIgnore]
    public int ExitCode => Outcome switch
    {
        RunOutcome.Failed => 1,
        RunOutcome.NotRun => 2,
        _ => 0,
    };

    /// <summary>
    /// 対象ごとの結果から全体の区分を決める。終了コードが 8 以上の対象が 1 つでもあれば Failed、
    /// なければ飛ばした対象が 1 つでもあれば SuccessWithWarnings、どちらも無ければ Success (対象が 0 件でも Success)。
    /// </summary>
    public static RunOutcome Classify(IReadOnlyList<SourceReport> sources)
    {
        if (sources.Any(s => !RobocopyExitCode.IsSuccess(s.RobocopyExitCode))) return RunOutcome.Failed;
        if (sources.Any(s => s.Skip != SkipReason.None)) return RunOutcome.SuccessWithWarnings;
        return RunOutcome.Success;
    }

    // レコード既定の等価は IReadOnlyList を参照で比べる。state.json を読み戻したものと
    // 元の値を比べられるように、Sources は中身で比べる。
    public bool Equals(RunReport? other)
        => other is not null
           && Outcome == other.Outcome
           && NotRun == other.NotRun
           && StartedAt == other.StartedAt
           && EndedAt == other.EndedAt
           && DestinationFreeBytes == other.DestinationFreeBytes
           && DryRun == other.DryRun
           && Sources.SequenceEqual(other.Sources);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Outcome); h.Add(NotRun); h.Add(StartedAt); h.Add(EndedAt);
        h.Add(DestinationFreeBytes); h.Add(DryRun);
        foreach (var s in Sources) h.Add(s);
        return h.ToHashCode();
    }
}
