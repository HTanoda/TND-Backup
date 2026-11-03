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
/// NoSourcesConfigured は有効な対象が 0 件。InvalidSettings は設定の矛盾 (中身は RunReport.SettingsIssue)。
/// AnotherRunInProgress は同じ保存先の PC 名フォルダーへの別の実行が進行中 (RunLock)。
/// 値を足したら、switch 式 (Headless の ReportText、StateStore) に腕を足す (足し忘れはビルドエラー CS8509)。
/// </summary>
public enum NotRunReason
{
    None, DestinationUnreachable, MarkerMissing, MarkerMismatch, Throttled, InsufficientSpace, NoDestinationConfigured,
    NoSourcesConfigured, InvalidSettings, AnotherRunInProgress,
}

/// <summary>NotRunReason.InvalidSettings の中身 (それ以外の報告では None)。</summary>
public enum SettingsIssue
{
    None,

    /// <summary>有効な対象に id が無い (Guid.Empty。手書きの JSON で省いた)。state.json の対象ごとの状態が潰れる。</summary>
    MissingId,

    /// <summary>有効な対象の id が重なっている。</summary>
    DuplicateId,

    /// <summary>有効な対象の表示名が、大文字小文字を区別せずに重なっている (同じ複製フォルダー・退避フォルダーになる)。</summary>
    DuplicateDisplayName,

    /// <summary>データの置き場 (設定・状態・ログ) が保存先と同じか入れ子 (対象の中にあるのは許す)。</summary>
    DataRootOverlap,
}

/// <summary>保存先の空き容量が足りなかった (その対象は失敗)。</summary>
/// <param name="RequiredBytes">一覧から見込んだ、この対象で書き込む量 (新規 + 上書き)。</param>
/// <param name="FreeBytes">一覧の直後に確かめ直した保存先の空き容量。</param>
public sealed record SpaceShortage(long RequiredBytes, long FreeBytes);

/// <param name="StagingFailures">退避できなかった項目の数。1 件でもあればその対象は本番の複製をせず失敗扱いにする。</param>
/// <param name="Space">空き容量が足りずに失敗した (終了コード 16) ときの見込みと空き。それ以外は null。</param>
/// <param name="UnstagedChanges">
/// 退避しなかったのに本番がコピー・削除した件数 (コピーの一覧の新規 + 上書きからの超過 + 本番の削除。一覧の後に元が変わった分)。
/// その旧版は退避されずに上書き・削除された
/// 可能性がある。0 より大きければその対象は警告 (Classify で SuccessWithWarnings)。
/// </param>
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
    SpaceShortage? Space = null,
    int UnstagedChanges = 0);

/// <param name="SettingsIssue">NotRun が InvalidSettings のときの中身。それ以外は None。</param>
public sealed record RunReport(
    RunOutcome Outcome,
    NotRunReason NotRun,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    IReadOnlyList<SourceReport> Sources,
    long DestinationFreeBytes,
    bool DryRun,
    SettingsIssue SettingsIssue = SettingsIssue.None)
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
    /// なければ飛ばした対象か、一覧の後の変更 (UnstagedChanges) がある対象が 1 つでもあれば SuccessWithWarnings、
    /// どちらも無ければ Success (対象が 0 件でも Success。BackupRunner は 0 件なら NotRun にする)。
    /// </summary>
    public static RunOutcome Classify(IReadOnlyList<SourceReport> sources)
    {
        if (sources.Any(s => !RobocopyExitCode.IsSuccess(s.RobocopyExitCode))) return RunOutcome.Failed;
        if (sources.Any(s => s.Skip != SkipReason.None || s.UnstagedChanges > 0)) return RunOutcome.SuccessWithWarnings;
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
           && SettingsIssue == other.SettingsIssue
           && Sources.SequenceEqual(other.Sources);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Outcome); h.Add(NotRun); h.Add(StartedAt); h.Add(EndedAt);
        h.Add(DestinationFreeBytes); h.Add(DryRun); h.Add(SettingsIssue);
        foreach (var s in Sources) h.Add(s);
        return h.ToHashCode();
    }
}
