using System.Text.Json;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Core.State;

/// <summary>state.json が壊れていて読めないときに投げる。InnerException に元の例外。</summary>
public sealed class StateLoadException : Exception
{
    public StateLoadException(string message, Exception? inner) : base(message, inner) { }
}

public static class StateStore
{
    /// <summary>
    /// 読み込んで返す。ファイルが無ければ空の状態。
    /// 壊れていれば StateLoadException (InnerException = 元の例外)。
    /// </summary>
    public static RunState Load(string path)
    {
        RunState? s;
        try
        {
            s = JsonFile.Read<RunState>(path);
        }
        catch (JsonException e)
        {
            throw new StateLoadException($"状態ファイルを読み込めませんでした: {path}", e);
        }
        return Normalize(s);
    }

    public static void Save(string path, RunState s)
        => JsonFile.WriteAtomic(path, s);

    /// <summary>
    /// 1 回の実行結果 r を前回の状態 prev に反映した新しい状態を返す (設計書 6.3 手順 8)。
    /// お試し実行 (r.DryRun) は何も書かない約束なので、LastReport だけを差し替え、
    /// 最終成功・間引き・対象ごとの状態・保存先の不在回数は動かさない。
    /// </summary>
    public static RunState Apply(RunState prev, RunReport r)
    {
        if (r.DryRun) return prev with { LastReport = r };

        var succeeded = r.Outcome is RunOutcome.Success or RunOutcome.SuccessWithWarnings;

        // 保存先に着いた実行 = 実行できた、または目印・空き容量の判定まで進んだ実行。
        // 間引きと保存先未設定は保存先を見に行っていないので、不在の記録を動かさない。
        // NotRunReason.InsufficientSpace は、BackupRunner は現在この理由を出さない (空き容量は対象ごとに
        // 判定し、足りない対象を失敗にする)。他の呼び出し元 (計画 2 の UI など) のために分岐は残す。
        var unreachable = r.Outcome == RunOutcome.NotRun && r.NotRun == NotRunReason.DestinationUnreachable;
        var reached = r.Outcome != RunOutcome.NotRun || ReachedDestination(r.NotRun);

        var since = prev.DestinationMissingSince;
        var runs = prev.DestinationMissingRuns;
        if (unreachable)
        {
            since ??= r.EndedAt;
            runs += 1;
        }
        else if (reached)
        {
            since = null;
            runs = 0;
        }

        return new RunState(
            LastSuccess: succeeded ? r.EndedAt : prev.LastSuccess,
            LastRun: r.EndedAt,
            LastOutcome: r.Outcome,
            DestinationMissingSince: since,
            DestinationMissingRuns: runs,
            Sources: ApplySources(prev.Sources, r),
            LastReport: r);
    }

    /// <summary>
    /// 実行せずの理由のうち、保存先まで見に行って着いたもの。理由を足したらここで分けること
    /// (switch 式なので、分け忘れはビルドエラー CS8509 で分かる。Directory.Build.props)。
    /// </summary>
    private static bool ReachedDestination(NotRunReason reason) => reason switch
    {
        NotRunReason.MarkerMissing or NotRunReason.MarkerMismatch or NotRunReason.InsufficientSpace => true,
        NotRunReason.None or NotRunReason.DestinationUnreachable or NotRunReason.Throttled
            or NotRunReason.NoDestinationConfigured or NotRunReason.NoSourcesConfigured
            or NotRunReason.InvalidSettings or NotRunReason.AnotherRunInProgress => false,
    };

    private static List<SourceState> ApplySources(IReadOnlyList<SourceState> prev, RunReport r)
    {
        // 前回の並びを保ち、報告に無い対象 (無効化・削除された対象) はそのまま残す。新しい対象は末尾へ。
        var result = prev.ToList();
        foreach (var sr in r.Sources)
        {
            var i = result.FindIndex(x => x.SourceId == sr.SourceId);
            var old = i >= 0 ? result[i] : new SourceState(sr.SourceId, null, 0, SkipReason.None);
            SourceState updated;
            if (sr.Skip != SkipReason.None)
                updated = old with { ConsecutiveSkips = old.ConsecutiveSkips + 1, LastSkip = sr.Skip };
            else if (RobocopyExitCode.IsSuccess(sr.RobocopyExitCode))
                updated = old with { LastSuccess = r.EndedAt, ConsecutiveSkips = 0, LastSkip = SkipReason.None };
            else
                updated = old; // 失敗: 最終成功も連続して飛ばした数も動かさない

            if (i >= 0) result[i] = updated; else result.Add(updated);
        }
        return result;
    }

    // 手書き・古い版の JSON で欠けた一覧が null で入ってくるのを、読み手が気にしなくて済むように空にする。
    private static RunState Normalize(RunState? s)
    {
        if (s is null) return RunState.Empty;
        var report = s.LastReport;
        if (report is not null && report.Sources is null)
            report = report with { Sources = [] };
        return s with { Sources = s.Sources ?? [], LastReport = report };
    }
}
