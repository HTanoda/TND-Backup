using TNDBackup.Core.Run;

namespace TNDBackup.Core.State;

/// <summary>対象ごとの状態。LastSuccess は「その対象が飛ばされず成功した」最後の日時。</summary>
public sealed record SourceState(Guid SourceId, DateTimeOffset? LastSuccess, int ConsecutiveSkips, SkipReason LastSkip);

/// <summary>state.json の中身。</summary>
public sealed record RunState(
    DateTimeOffset? LastSuccess,
    DateTimeOffset? LastRun,
    RunOutcome? LastOutcome,
    DateTimeOffset? DestinationMissingSince,
    int DestinationMissingRuns,
    IReadOnlyList<SourceState> Sources,
    RunReport? LastReport)
{
    /// <summary>まだ一度も実行していない状態。</summary>
    public static RunState Empty => new(null, null, null, null, 0, [], null);

    // レコード既定の等価は IReadOnlyList を参照で比べる。読み戻したものと比べられるように中身で比べる。
    public bool Equals(RunState? other)
        => other is not null
           && LastSuccess == other.LastSuccess
           && LastRun == other.LastRun
           && LastOutcome == other.LastOutcome
           && DestinationMissingSince == other.DestinationMissingSince
           && DestinationMissingRuns == other.DestinationMissingRuns
           && Sources.SequenceEqual(other.Sources)
           && Equals(LastReport, other.LastReport);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(LastSuccess); h.Add(LastRun); h.Add(LastOutcome);
        h.Add(DestinationMissingSince); h.Add(DestinationMissingRuns);
        foreach (var s in Sources) h.Add(s);
        h.Add(LastReport);
        return h.ToHashCode();
    }
}
