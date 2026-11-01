using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;

namespace TNDBackup.Headless;

/// <summary>保存先の設定の状態 (保存先を見に行く前に、設定だけから決める)。</summary>
public enum DestinationConfig
{
    /// <summary>settings.destination が無い (「保存先が設定されていません」)。</summary>
    NotSet,

    /// <summary>在るが、パスが空・完全なパスでない・PC 名フォルダーを決められない (「保存先の設定が正しくありません」)。</summary>
    Invalid,

    Ok,
}

/// <summary>画面に出す 1 行の重さ (色と InfoBar の種類を画面が決める)。</summary>
public enum StatusLevel
{
    Normal,
    Success,
    Warning,
    Error,
}

/// <summary>「N 分前」などの相対時刻。Key は resw のキー ({0} に Value)。IsStale は 48 時間を超えた (赤で出す)。</summary>
public sealed record RelativeTime(string Key, long Value, bool IsStale);

/// <summary>保存先の状態の 1 行。Key は resw のキー (見つからないときは {0} に Days = 見つからない暦日数)。</summary>
public sealed record DestinationStateDisplay(string Key, int Days, StatusLevel Level);

/// <summary>整理の結果の 1 行。Key は resw のキー ({0} に Count、{1} にログの場所)。</summary>
public sealed record CleanupLine(string Key, int Count);

/// <summary>対象ごとの前回集計の 1 行 (表示名は前回の報告から、最終成功と連続回数は state から)。</summary>
public sealed record SourceSummary(Guid SourceId, string DisplayName, DateTimeOffset? LastSuccess, int ConsecutiveSkips)
{
    /// <summary>「N 回続けてバックアップされていません」を出すか。</summary>
    public bool ShowStreak => ConsecutiveSkips >= StatusPageRules.StreakThreshold;
}

/// <summary>
/// 状態画面の判断のうち、画面 (WinUI) に依存しないもの。画面のプロジェクトはテストから参照できないため、
/// 分岐と文言キーの対応をここに置いて単体テストで固定する (SettingsPageRules と同じ方針)。
/// ファイルシステムを見るのは <see cref="CountDayFolders(string)"/> だけ。
/// </summary>
public static class StatusPageRules
{
    /// <summary>最終成功がこれより古いと赤で出す (設計書 §6.6)。</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(48);

    /// <summary>対象ごとの「N 回続けて」を出す最小の回数 (1 回だけの飛ばしは「今回の結果」の行で分かる)。</summary>
    public const int StreakThreshold = 2;

    /// <summary>保存先の設定を、BackupRunner が NoDestinationConfigured で止める条件と同じ規則で分ける。</summary>
    public static DestinationConfig ClassifyDestination(BackupSettings settings, string machineName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Destination is not { } d)
            return DestinationConfig.NotSet;
        if (string.IsNullOrWhiteSpace(d.Path) || !Path.IsPathFullyQualified(d.Path))
            return DestinationConfig.Invalid;
        try
        {
            _ = new DestinationLayout(d.Path, machineName);
        }
        catch (ArgumentException)
        {
            return DestinationConfig.Invalid;
        }
        return DestinationConfig.Ok;
    }

    /// <summary>保存先の設定が使えないときの案内のキー。使えるときは null。</summary>
    public static string? DestinationConfigKey(DestinationConfig config) => config switch
    {
        DestinationConfig.NotSet => "Status_DestinationNotSet",
        DestinationConfig.Invalid => "Status_DestinationInvalid",
        DestinationConfig.Ok => null,
    };

    /// <summary>
    /// 最終成功の表示。null は「まだ成功していません」(赤にしない)。60 分未満は分、24 時間未満は時間、それ以上は日 (切り捨て)。
    /// 時計が戻って未来の日時になったときは 0 分前。48 時間を超えたら IsStale。
    /// </summary>
    public static RelativeTime DescribeLastSuccess(DateTimeOffset? lastSuccess, DateTimeOffset now)
        => lastSuccess is { } at ? Ago(at, now) : new RelativeTime("Status_LastSuccess_Never", 0, false);

    /// <summary>対象ごとの最終成功 (null は「この対象はまだ成功していません」)。</summary>
    public static RelativeTime DescribeSourceLastSuccess(DateTimeOffset? lastSuccess, DateTimeOffset now)
        => lastSuccess is { } at ? Ago(at, now) : new RelativeTime("Status_SourceLastSuccess_Never", 0, false);

    static RelativeTime Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var elapsed = now - at;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        var stale = elapsed > StaleAfter;
        if (elapsed < TimeSpan.FromHours(1))
            return new RelativeTime("Status_Ago_Minutes", (long)elapsed.TotalMinutes, stale);
        if (elapsed < TimeSpan.FromDays(1))
            return new RelativeTime("Status_Ago_Hours", (long)elapsed.TotalHours, stale);
        return new RelativeTime("Status_Ago_Days", (long)elapsed.TotalDays, stale);
    }

    /// <summary>
    /// 保存先の状態。見つからないときは、state の destinationMissingSince の日付から今日までの暦日数 (当日を 1 日と数える。
    /// 通知の規則 NotificationPolicy と同じ数え方)。まだ記録が無ければ、今見つからないので 1 日。
    /// </summary>
    public static DestinationStateDisplay DescribeDestination(DestinationStatus status, DateTimeOffset? missingSince, DateTimeOffset now)
        => status switch
        {
            DestinationStatus.Ok => new DestinationStateDisplay("Status_Dest_Connected", 0, StatusLevel.Normal),
            DestinationStatus.Unreachable => new DestinationStateDisplay("Status_Dest_Missing", MissingDays(missingSince, now), StatusLevel.Warning),
            DestinationStatus.MarkerMissing => new DestinationStateDisplay("Status_Dest_MarkerMissing", 0, StatusLevel.Error),
            DestinationStatus.MarkerMismatch => new DestinationStateDisplay("Status_Dest_MarkerMismatch", 0, StatusLevel.Error),
        };

    /// <summary>見つからない暦日数 (当日を 1 日)。起点が無い・未来なら 1。</summary>
    public static int MissingDays(DateTimeOffset? since, DateTimeOffset now)
    {
        if (since is not { } s)
            return 1;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var days = today.DayNumber - DateOnly.FromDateTime(s.LocalDateTime).DayNumber + 1;
        return Math.Max(1, days);
    }

    /// <summary>空き容量。-1 (DestinationCheck.UnknownFreeBytes) などの負の値は「不明」(0 と読まない)。</summary>
    public static string FreeSpaceText(long freeBytes, string unknownText)
        => freeBytes < 0 ? unknownText : ReportText.Size(freeBytes);

    /// <summary>退避の日付フォルダーの名前か (yyyyMMdd、InvariantCulture。和暦の PC でも西暦で読む)。</summary>
    public static bool IsDayFolderName(string? name)
        => name is { Length: 8 }
           && DateOnly.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>
    /// _deleted の直下にある日付フォルダーの数。_deleted が「無い」と言われた (DirectoryNotFound / FileNotFound) ときは 0、
    /// それ以外で見に行けなかったときは null (不明。0 と言わない)。
    /// </summary>
    public static int? CountDayFolders(string deletedRoot)
        => CountDayFolders(deletedRoot, p => Directory.EnumerateDirectories(p).Select(Path.GetFileName));

    /// <summary>テスト用の差し込み口: 一覧の取得を差し替えて任意の例外を注入できる。</summary>
    internal static int? CountDayFolders(string deletedRoot, Func<string, IEnumerable<string?>> listDirectoryNames)
    {
        try
        {
            return listDirectoryNames(deletedRoot).Count(IsDayFolderName);
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
        {
            return 0;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 削除の前に外すもの (MirrorCleanup.Delete が断るパス) を分ける。MachineRoot の外、MachineRoot そのもの、
    /// 途中に _deleted / .tndbackup (末尾のドット・空白を落として、大文字小文字を区別せず) か空の階層を含むものは Protected。
    /// 除外の名前に「_deleted」を書くと、FindExcludedRemnants は複製の中のそのフォルダーを返すことがある。
    /// Delete も同じ規則で断る (こちらは事前に外して利用者に知らせるための写し)。
    /// </summary>
    public static (IReadOnlyList<string> Deletable, IReadOnlyList<string> Protected) PartitionForDelete(
        string machineRoot, IEnumerable<string> paths)
    {
        var root = Path.TrimEndingDirectorySeparator(machineRoot);
        var deletable = new List<string>();
        var protectedPaths = new List<string>();
        foreach (var path in paths)
        {
            if (IsDeletableUnder(root, path))
                deletable.Add(path);
            else
                protectedPaths.Add(path);
        }
        return (deletable, protectedPaths);
    }

    static bool IsDeletableUnder(string root, string? path)
    {
        if (string.IsNullOrEmpty(path) || !path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            return false;
        var relative = path[(root.Length + 1)..].TrimEnd('\\');
        if (relative.Length == 0)
            return false;
        foreach (var segment in relative.Split('\\'))
        {
            var trimmed = segment.TrimEnd('.', ' ');
            if (trimmed.Length == 0
                || string.Equals(trimmed, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, DestinationMarker.DirName, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    /// <summary>
    /// 整理の結果の行。削除できた数は必ず出す。Failures は「消せなかった」と「消えたことを確かめられなかった」の両方を含むので、
    /// 1 つの文で両方を言う。事前に外したもの (Protected) があれば、その数も出す。
    /// 削除の前から無かったものはどれにも数えない (MirrorCleanup の約束)。
    /// </summary>
    public static IReadOnlyList<CleanupLine> DescribeCleanup(int deleted, int failures, int skipped)
    {
        var lines = new List<CleanupLine> { new("Status_Cleanup_Deleted", deleted) };
        if (failures > 0)
            lines.Add(new CleanupLine("Status_Cleanup_Failures", failures));
        if (skipped > 0)
            lines.Add(new CleanupLine("Status_Cleanup_Skipped", skipped));
        return lines;
    }

    /// <summary>整理の結果の重さ。消せなかった・確かめられなかった・外したものが 1 つでもあれば Warning。</summary>
    public static StatusLevel CleanupLevel(int failures, int skipped)
        => failures > 0 || skipped > 0 ? StatusLevel.Warning : StatusLevel.Success;

    /// <summary>
    /// 「このまま実行」(歯止めを外して本番を実行し直す) を出すか: 本番の報告に歯止めで止めた対象があるときだけ (設計書 §6.3)。
    /// お試し実行の報告では出さない (お試しの結果を見ただけで、歯止めを外した本番が保存先に書き込む操作を出さない)。
    /// </summary>
    public static bool OffersGuardOverride(RunReport? report)
        => report is { DryRun: false } && report.Sources.Any(s => s.Skip == SkipReason.GuardBlocked);

    /// <summary>
    /// 歯止めで止めた対象の行に添える案内のキー (画面なしの実行のコマンドの代わり)。本番の報告は「このまま実行」を案内し、
    /// お試し実行の報告は「今すぐバックアップ」で本番を実行するよう案内する (お試しでは「このまま実行」を出さないため)。
    /// </summary>
    public static string GuardHintKey(RunReport report)
        => report.DryRun ? "Status_GuardHint_DryRun" : "Status_GuardHint";

    /// <summary>今回の結果の締めの 1 行の重さ。</summary>
    public static StatusLevel ResultLevel(RunReport report) => report.Outcome switch
    {
        RunOutcome.Success => StatusLevel.Success,
        RunOutcome.SuccessWithWarnings => StatusLevel.Warning,
        RunOutcome.Failed => StatusLevel.Error,
        RunOutcome.NotRun => StatusLevel.Warning,
    };

    /// <summary>
    /// 対象ごとの前回集計。並びと表示名は前回の報告 (LastReport.Sources)、最終成功と連続して飛ばした回数は state の対象ごとの状態から。
    /// 前回の報告に対象の行が無い (まだ実行していない・間引き・保存先が見つからないなどで実行しなかった) ときは、設定の有効な対象を
    /// 設定の順に、設定の表示名で出す (実行しなかった回のせいで、それまでの記録を隠さない)。state に無い対象は「まだ成功していない・0 回」。
    /// </summary>
    public static IReadOnlyList<SourceSummary> SourceSummaries(
        RunReport? report, IReadOnlyList<SourceState> states, IReadOnlyList<SourceSettings>? settingsSources)
    {
        var byId = new Dictionary<Guid, SourceState>();
        foreach (var s in states)
            byId.TryAdd(s.SourceId, s);

        var rows = report is { Sources.Count: > 0 }
            ? report.Sources.Select(r => (Id: r.SourceId, Name: r.DisplayName))
            : (settingsSources ?? []).Where(s => s is not null && s.Enabled).Select(s => (Id: s.Id, Name: s.DisplayName));

        return rows
            .Select(r => byId.TryGetValue(r.Id, out var st)
                ? new SourceSummary(r.Id, r.Name, st.LastSuccess, st.ConsecutiveSkips)
                : new SourceSummary(r.Id, r.Name, null, 0))
            .ToList();
    }
}
