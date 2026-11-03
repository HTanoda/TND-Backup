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

/// <summary>除外の残りの走査の状態 (状態画面の整理の欄)。</summary>
public enum RemnantScanState
{
    /// <summary>まだ調べていない (保存先が変わった・画面に入り直したなど)。</summary>
    NotScanned,

    /// <summary>調べたあとで設定が変わり、候補を捨てた (もう一度調べてもらう)。</summary>
    Stale,

    /// <summary>走査が例外で終わった (何個あるかは分からない)。</summary>
    Failed,

    /// <summary>走査が終わった (一部の対象を確かめられなかったことはある)。</summary>
    Done,
}

/// <summary>「N 分前」などの相対時刻。Key は resw のキー ({0} に Value)。IsStale は 48 時間を超えた (赤で出す)。</summary>
public sealed record RelativeTime(string Key, long Value, bool IsStale);

/// <summary>保存先の状態の 1 行。Key は resw のキー (見つからないときは {0} に Days = 見つからない暦日数)。</summary>
public sealed record DestinationStateDisplay(string Key, int Days, StatusLevel Level);

/// <summary>整理の結果の 1 行。Key は resw のキー ({0} に Count、{1} にログの場所)。</summary>
public sealed record CleanupLine(string Key, int Count)
{
    /// <summary>
    /// Key の文の Format の引数 (画面は対応表を持たず、<c>string.Format(Strings.Get(Key), FormatArgs(ログの場所))</c> とする)。
    /// Status_Cleanup_Failures だけが {1} にログの場所を取る。
    /// </summary>
    public object[] FormatArgs(string logDir) => Key == "Status_Cleanup_Failures" ? [Count, logDir] : [Count];
}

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
    /// 削除の前に外すもの (MirrorCleanup.Delete が断るパス) を分ける。MachineRoot (そのままの綴りか正規化した綴り) の外、
    /// MachineRoot そのもの、\\?\ 表記、途中に _deleted / .tndbackup (末尾のドット・空白を落として、大文字小文字を区別せず) か
    /// 空の階層・名前に使えない文字を含むものは Protected (画面では「削除できない場所」と言う)。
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

    /// <summary>
    /// Delete の検証と同じ規則: \\?\ 表記でなく、MachineRoot (そのままの綴りか、GetFullPath で正規化した綴り) の配下で、
    /// どの階層も空・名前に使えない文字・_deleted / .tndbackup でないこと。
    /// </summary>
    static bool IsDeletableUnder(string rawRoot, string? path)
    {
        if (string.IsNullOrEmpty(path)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return false;

        string? relative = null;
        foreach (var root in new[] { NormalizedRoot(rawRoot), rawRoot })
        {
            if (root is not null && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            {
                relative = path[(root.Length + 1)..].TrimEnd('\\');
                break;
            }
        }

        if (string.IsNullOrEmpty(relative))
            return false;
        foreach (var segment in relative.Split('\\'))
        {
            var trimmed = segment.TrimEnd('.', ' ');
            if (trimmed.Length == 0
                || segment.IndexOfAny(InvalidNameChars) >= 0
                || string.Equals(trimmed, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, DestinationMarker.DirName, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>GetFullPath で正規化した MachineRoot (末尾の区切りなし)。完全なパスでない・正規化できないときは null。</summary>
    static string? NormalizedRoot(string rawRoot)
    {
        if (!Path.IsPathFullyQualified(rawRoot))
            return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawRoot));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // ---- 整理の候補の世代 ----

    /// <summary>
    /// 整理の候補 (対象から外れた複製・除外の残り) を調べたときの設定の世代。保存先のパス、対象 (表示名・元のパス・除外の名前と
    /// パス。対象の並びは問わない) から作る。配色・保持日数・通知・対象の有効/無効は含めない (候補の探し方に関わらない)。
    /// 設定ファイルの更新時刻も含めない: 画面の候補は常に画面の設定 (SettingsViewModel.Current) から作り、画面の中の保存は
    /// 版と参照で捕まえている (時刻を含めると、配色を保存しただけで候補が捨てられ、削除も断られる)。
    /// 候補を調べた世代と今の世代が違えば、候補はもう今の設定のものではない (捨てて調べ直す。削除もしない)。
    /// 大文字小文字は区別する (表示名の綴りの変更でも調べ直す側に倒す)。
    /// </summary>
    public static string CleanupGeneration(BackupSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var text = new System.Text.StringBuilder();
        text.Append("dest\u001f").Append(settings.Destination?.Path ?? "\u0000").Append('\u001e');
        var sources = (settings.Sources ?? [])
            .Where(s => s is not null)
            .Select(s => string.Join('\u001f',
                s.DisplayName ?? string.Empty,
                s.Path ?? string.Empty,
                string.Join('\u001d', s.ExcludeDirNames ?? []),
                string.Join('\u001d', s.ExcludePaths ?? [])))
            .Order(StringComparer.Ordinal);
        foreach (var source in sources)
            text.Append("src\u001f").Append(source).Append('\u001e');

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 設定の保存 (before → after) が整理の候補に関わるか (世代が変わったか)。関わらない保存 (配色・保持日数・通知など) では、
    /// 状態の画面は候補を捨てず、保存先の確認と退避の容量の数え直しもしない。
    /// </summary>
    public static bool CleanupAffecting(BackupSettings before, BackupSettings after)
        => CleanupGeneration(before) != CleanupGeneration(after);

    // ---- 除外の残りの走査の結果 ----

    /// <summary>
    /// 除外の残りの欄の 1 行。Key が null なら何も出さない (まだ調べていない)。Key は resw のキー:
    /// Status_Remnants_ScanFailed ({0} にログの場所)、Status_Remnants_Stale、Status_Remnants_None、Status_Remnants_Count ({0} に Count)、
    /// Status_Remnants_PartialNone ({0} に Unchecked、{1} にログの場所)、Status_Remnants_PartialCount ({0} に Count、{1} に Unchecked、{2} にログの場所)。
    /// </summary>
    public sealed record RemnantSummary(string? Key, int Count, int Unchecked)
    {
        /// <summary>
        /// Key の文の Format の引数 (上の並び。画面は対応表を持たず、<c>string.Format(Strings.Get(Key), FormatArgs(ログの場所))</c> とする)。
        /// Key が null のときは空。<see cref="DescribeRemnants"/> が返すキーはすべて腕に書き切る (引数の無いキーも)。
        /// 腕の無いキーは投げる: キーを足して腕を足し忘れたとき、黙って空の引数で Format して FormatException になるより先に、
        /// テスト (RemnantScanState の全値 × 件数の組を通す) で見つけるため。
        /// </summary>
        public object[] FormatArgs(string logDir) => Key switch
        {
            null => [],
            "Status_Remnants_Stale" => [],
            "Status_Remnants_None" => [],
            "Status_Remnants_ScanFailed" => [logDir],
            "Status_Remnants_Count" => [Count],
            "Status_Remnants_PartialNone" => [Unchecked, logDir],
            "Status_Remnants_PartialCount" => [Count, Unchecked, logDir],
            _ => throw new InvalidOperationException($"FormatArgs に腕の無いキーです: {Key}"),
        };
    }

    /// <summary>
    /// 除外の残りの欄の文。「ありません」と言うのは、すべての対象を確かめられたときだけ。
    /// 走査が失敗したら「確かめられませんでした」(0 個とは言わない)。一部の対象を確かめられなかったら、その数も言う。
    /// 設定が変わって候補が古くなったら「もう一度調べてください」。
    /// </summary>
    /// <param name="found">見つかった除外の残りの数。</param>
    /// <param name="uncheckedSources">確かめられなかった対象の数。</param>
    public static RemnantSummary DescribeRemnants(RemnantScanState state, int found, int uncheckedSources)
        => state switch
        {
            RemnantScanState.NotScanned => new RemnantSummary(null, 0, 0),
            RemnantScanState.Stale => new RemnantSummary("Status_Remnants_Stale", 0, 0),
            RemnantScanState.Failed => new RemnantSummary("Status_Remnants_ScanFailed", 0, 0),
            RemnantScanState.Done when uncheckedSources > 0 => found > 0
                ? new RemnantSummary("Status_Remnants_PartialCount", found, uncheckedSources)
                : new RemnantSummary("Status_Remnants_PartialNone", 0, uncheckedSources),
            RemnantScanState.Done => found > 0
                ? new RemnantSummary("Status_Remnants_Count", found, 0)
                : new RemnantSummary("Status_Remnants_None", 0, 0),
        };

    /// <summary>除外の残りの走査を対象ごとに集めた結果。Paths = 見つかった残り、UncheckedSources = 確かめきれなかった対象の数。</summary>
    public sealed record RemnantTally(IReadOnlyList<string> Paths, int UncheckedSources)
    {
        /// <summary>見つかった残りの数 (<see cref="DescribeRemnants"/> の found)。</summary>
        public int Found => Paths.Count;
    }

    /// <summary>
    /// 除外の残りの走査 (対象ごとの <see cref="RemnantScan"/>) をまとめる。null は、その対象を調べられなかった
    /// (表示名をフォルダー名に使えない・複製のフォルダーそのものを見に行けないなど)。
    /// 画面が言うのは「確かめきれなかった対象」の数なので、一部のフォルダーを確かめられなかった対象 (Unverified &gt; 0) も、
    /// 調べられなかった対象も、対象ごとに 1 と数える (Unverified のフォルダーの数を足すと、利用者が見に行く場所の数と合わない)。
    /// 一部を確かめられなかった対象でも、見つかった残りは Paths に入れる。
    /// </summary>
    public static RemnantTally CountRemnantScan(IEnumerable<RemnantScan?> perSource)
    {
        ArgumentNullException.ThrowIfNull(perSource);
        var paths = new List<string>();
        var uncheckedSources = 0;
        foreach (var scan in perSource)
        {
            if (scan is null)
            {
                uncheckedSources++;
                continue;
            }

            paths.AddRange(scan.Paths);
            if (scan.Unverified > 0)
                uncheckedSources++;
        }

        return new RemnantTally(paths, uncheckedSources);
    }

    // ---- メインウインドウの大きさ ----

    /// <summary>
    /// ウインドウの大きさ (物理ピクセル) を表示モニターの作業領域に収める。論理ピクセル × 拡大率を作業領域の幅・高さで頭打ちにする
    /// (高 DPI の小さい画面で、最小の大きさのせいで下が画面の外に出ないため)。作業領域が分からない (0 以下) ときは頭打ちにしない。
    /// </summary>
    public static (int Width, int Height) FitWindowSize(int logicalWidth, int logicalHeight, double scale, int workWidth, int workHeight)
    {
        var w = (int)Math.Round(logicalWidth * scale, MidpointRounding.AwayFromZero);
        var h = (int)Math.Round(logicalHeight * scale, MidpointRounding.AwayFromZero);
        if (workWidth > 0)
            w = Math.Min(w, workWidth);
        if (workHeight > 0)
            h = Math.Min(h, workHeight);
        return (Math.Max(1, w), Math.Max(1, h));
    }

    /// <summary>作業領域の中央に置く左上の座標。ウインドウが作業領域より大きくても、作業領域の左上より外 (負の側) には出さない。</summary>
    public static (int X, int Y) CenterInWorkArea(int workX, int workY, int workWidth, int workHeight, int width, int height)
        => (workX + Math.Max(0, (workWidth - width) / 2), workY + Math.Max(0, (workHeight - height) / 2));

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
