using System.Globalization;
using System.Text;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Run;

/// <summary>退避先の鎖の 1 フォルダーを見た結果。</summary>
internal enum ChainEntry { Absent, Directory, ReparsePoint, Unreadable }

/// <summary>
/// 1 つの対象についての判定と複製 (設計書 6.3 手順 1〜5)。順序は固定:
/// (1) 複製フォルダー名 → (2) 保存先との重なり (文字列) → (3) 複製側のファイル数 → (4) 元の状態 →
/// (4b) 保存先との重なり (実体のパス) → (5) 退避先の鎖の再解析ポイント →
/// (6) 一覧 robocopy → (7) 一覧の解析 → (8) 保存先の再確認と空き容量 (足りなければ失敗) → (9) 歯止め → (10) dry run はここまで →
/// (11) 退避 → (12) 本番 robocopy → (13) 本番の集計と一覧の突き合わせ (一覧の後の変更は警告)。
/// 保存先に書くのは (11) と (12) だけで、どちらも (5) と (8) を通った後にしか届かない。
/// 「見に行けなかった」は「無い」「空」とは扱わず、その対象の失敗 (終了コード 16) にする。
/// </summary>
internal sealed class SourcePipeline(
    AppPaths paths,
    IFileSystemProbe fs,
    IRobocopyRunner robocopy,
    ILogger log,
    Func<DestinationSettings, DestinationCheck> checkDestination,
    Func<string, FileAttributes> getAttributes,
    Func<string, string> resolveFinalPath,
    DestinationSettings dest,
    DestinationLayout layout,
    DateOnly today,
    DateTimeOffset startedAt,
    BigChangeGuardSettings guard,
    RunOptions options,
    IProgress<string>? progress)
{
    const string Module = BackupRunner.Module;

    /// <summary>
    /// 複製側のファイル数の数え方。再解析ポイントはたどらない。IgnoreInaccessible を外すのは、
    /// 権限の無いサブフォルダーを黙って飛ばして少なく数えないため (数えられなければ失敗にする)。
    /// </summary>
    static readonly EnumerationOptions MirrorEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    readonly string _logStamp = startedAt.LocalDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    public async Task<SourceReport> RunAsync(SourceSettings source, CancellationToken ct)
    {
        var name = source.DisplayName;

        // (1) 複製フォルダー名。保存先の 1 階層のフォルダー名として使えなければ、保存先の外や _deleted を指しうる。
        string mirror;
        try
        {
            mirror = layout.MirrorPath(name);
        }
        catch (ArgumentException e)
        {
            log.Error(Module, $"{name}: 表示名を保存先のフォルダー名として使えないため飛ばしました。", e);
            return Skip(source, SkipReason.NestedWithDestination, "表示名を保存先のフォルダー名として使えません", logged: true);
        }

        // (2) 元と保存先の重なり。判定できない (完全なパスでない) ものも重なりとして飛ばす。
        try
        {
            if (PathRelation.IsSameOrNested(source.Path, dest.Path))
                return Skip(source, SkipReason.NestedWithDestination, "元フォルダーと保存先が重なっています");
        }
        catch (ArgumentException)
        {
            return Skip(source, SkipReason.NestedWithDestination, "元フォルダーか保存先が完全なパスではありません");
        }

        // (3) 複製側のファイル数 (空の判定と歯止めの両方に使う)。数えられなければ「空」とは言わない。
        int mirrorFileCount;
        switch (fs.ProbeDirectory(mirror))
        {
            case DirectoryProbe.Missing:
                mirrorFileCount = 0;
                break;
            case DirectoryProbe.Unreachable:
                return Fail(source, "複製フォルダーを見に行けません");
            default:
                try
                {
                    mirrorFileCount = Directory.EnumerateFiles(mirror, "*", MirrorEnumeration).Count();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return Fail(source, "複製フォルダーの中身を数えられません", e);
                }
                break;
        }

        // (4) 元の状態
        switch (new SourceProbe(fs).Check(source.Path, mirrorFileCount > 0))
        {
            case SourceStatus.Missing:
                return Skip(source, SkipReason.SourceMissing, "元フォルダーがありません");
            case SourceStatus.Unreachable:
                return Skip(source, SkipReason.SourceUnreachable, "元フォルダーを見に行けません");
            case SourceStatus.Empty:
                return Skip(source, SkipReason.SourceEmpty, "元フォルダーが空です。外付けが外れていませんか");
        }

        // (4b) 実体のパスでの重なり。ジャンクション・割り当てたドライブなどの別名を通すと、(2) の文字列の判定では
        // 重なりが見えない。実体のパスを確かめられなければ「重なっていない」とは言わない (その対象の失敗)。
        string finalSource, finalDest;
        try
        {
            finalSource = resolveFinalPath(source.Path);
            finalDest = resolveFinalPath(dest.Path);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Fail(source, "元フォルダーか保存先の実体のパスを確かめられません", e);
        }
        bool nestedFinal;
        try
        {
            nestedFinal = PathRelation.IsSameOrNested(finalSource, finalDest);
        }
        catch (ArgumentException e)
        {
            return Fail(source, $"元フォルダーか保存先の実体のパスを比べられません ({finalSource} / {finalDest})", e);
        }
        if (nestedFinal)
            return Skip(source, SkipReason.NestedWithDestination, $"元フォルダーと保存先が実体で重なっています ({finalSource} / {finalDest})");

        // (5) 退避先の鎖。Staging は保存先の根を知らないので、ここで 1 回確かめる。
        if (FindChainProblem(mirror, name) is { } chainProblem)
            return Fail(source, chainProblem);

        // (6) 一覧 robocopy
        ct.ThrowIfCancellationRequested();
        progress?.Report($"{name}: 一覧を確認中");
        var job = new RobocopyJob(source.Path, mirror, source.ExcludeDirNames ?? [], source.ExcludePaths ?? [], LogPath(name, "list"));
        var list = await RunRobocopyAsync(RobocopyArgs.ForList(job), job.LogPath, name, "一覧", ct).ConfigureAwait(false);
        if (list.Problem is not null)
            return Fail(source, list.Problem);
        if (!RobocopyExitCode.IsSuccess(list.ExitCode))
            return Fail(source, $"一覧の robocopy が終了コード {list.ExitCode} で終わりました", exitCode: list.ExitCode);
        if (list.Lines is null)
            return Fail(source, "一覧の robocopy のログがありません");
        var listSummary = RobocopySummaryParser.Parse(list.Lines);
        if (listSummary is null)
            return Fail(source, "一覧の robocopy のログに集計がありません");

        // (7) 一覧の解析。読み違い・エラー行があれば退避の一覧を信用しない (黙って退避を飛ばさない)。
        var cs = RobocopyListParser.Parse(list.Lines, source.Path, mirror);
        if (cs.Unclassified > 0 || cs.Errors > 0)
            return Fail(source, $"一覧を読み切れません (分類できない行 {cs.Unclassified} 件、エラー行 {cs.Errors} 件)");

        // (8) 保存先の再確認 (共有だけが消えた一覧は、エラー行なしで全件が新規に見える)
        var (again, destProblem) = RecheckDestination(mirror, mirrorFileCount, cs);
        if (destProblem is not null)
            return Fail(source, destProblem);

        // (8b) 空き容量。再確認で得た空きと、この対象で書き込む量 (新規 + 上書き) を比べる。不明 (-1) なら判定しない。
        // 足りなければその対象の失敗 (16。設計書 6.3 手順 8 の赤): 飛ばした (警告) にすると最終成功が進み、
        // 保存先が一杯のまま毎日「成功」で終わってしまう。
        var required = RequiredBytes(cs);
        if (again.FreeBytes >= 0 && required > again.FreeBytes)
        {
            var why = $"保存先の空き容量が足りません (必要 {Gb(required)} GB、空き {Gb(again.FreeBytes)} GB)";
            log.Error(Module, $"{name}: 失敗しました ({why})");
            progress?.Report($"{name}: 失敗しました ({why})");
            return new SourceReport(source.Id, name, SkipReason.None, RobocopyExitCode.Fatal, null, 0, 0, null,
                                    Space: new SpaceShortage(required, again.FreeBytes));
        }

        // (9) 歯止め
        var verdict = BigChangeGuard.Evaluate(cs, mirrorFileCount, guard, options.OverrideGuard);
        if (verdict.Blocked)
        {
            return Skip(source, SkipReason.GuardBlocked,
                $"変更が大きすぎます (消える {cs.Extras.Count} 件 / 書き換え {cs.Overwrites.Count} 件)", guard: verdict);
        }

        // (10) お試し実行はここまで (何も書かない)
        if (options.DryRun)
        {
            log.Info(Module, $"{name}: お試し実行 — 退避 {cs.Extras.Count + cs.Overwrites.Count} 件 (消える {cs.Extras.Count} 件 / 書き換え {cs.Overwrites.Count} 件)、新規 {cs.NewFiles} 件");
            return new SourceReport(source.Id, name, SkipReason.None, 0, listSummary, cs.Extras.Count, cs.Overwrites.Count, verdict);
        }

        // (11) 退避。1 件でも退避できなければ本番を実行しない (退避できなかった旧版を /MIR で失わないため)。
        var toStage = cs.Extras.Count + cs.Overwrites.Count;
        if (toStage > 0)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"{name}: 退避中 {toStage} 件");
            var staged = new Staging(log).Stage(cs, mirror, Path.Combine(layout.DeletedDayPath(today), name), ct);
            if (staged.Failures.Count > 0)
            {
                var failed = staged.Failures.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
                log.Error(Module, $"{name}: 退避できなかった項目が {staged.Failures.Count} 件あるため、複製を実行しませんでした。");
                return new SourceReport(source.Id, name, SkipReason.None, RobocopyExitCode.Fatal, null,
                    cs.Extras.Count(e => !failed.Contains(e.RelativePath)),
                    cs.Overwrites.Count(e => !failed.Contains(e.RelativePath)),
                    verdict, staged.Failures.Count);
            }
        }

        // (12) 本番 robocopy
        ct.ThrowIfCancellationRequested();
        progress?.Report($"{name}: 複製中");
        var mirrorJob = job with { LogPath = LogPath(name, "mirror") };
        var run = await RunRobocopyAsync(RobocopyArgs.ForMirror(mirrorJob), mirrorJob.LogPath, name, "複製", ct).ConfigureAwait(false);
        if (run.Problem is not null)
        {
            log.Error(Module, $"{name}: 失敗しました ({run.Problem})");
            return new SourceReport(source.Id, name, SkipReason.None, RobocopyExitCode.Fatal, null, cs.Extras.Count, cs.Overwrites.Count, verdict);
        }

        if (!RobocopyExitCode.IsSuccess(run.ExitCode))
        {
            log.Error(Module, $"{name}: 複製の robocopy が終了コード {run.ExitCode} で終わりました。");
            var failedSummary = run.Lines is null ? null : RobocopySummaryParser.Parse(run.Lines);
            return new SourceReport(source.Id, name, SkipReason.None, run.ExitCode, failedSummary, cs.Extras.Count, cs.Overwrites.Count, verdict);
        }

        // 終了コードが成功でも、ログの集計で確かめられなければ「複製しました」とは言わない。
        var summary = run.Lines is null ? null : RobocopySummaryParser.Parse(run.Lines);
        if (summary is null)
        {
            log.Error(Module, $"{name}: 本番の集計を確認できません (終了コード {run.ExitCode}、ログが無いか集計がありません)。");
            return new SourceReport(source.Id, name, SkipReason.None, RobocopyExitCode.Fatal, null, cs.Extras.Count, cs.Overwrites.Count, verdict);
        }
        log.Info(Module, $"{name}: 複製しました (終了コード {run.ExitCode}、コピー {summary.FilesCopied} 件、退避 {toStage} 件)");

        // (13) 一覧の後の変更。本番の /MIR は元を見直すので、一覧の後に変わったファイルの旧版は退避されずに上書き・削除されうる
        // (設計書 6.3 手順 2 の「1 回だけ判定させる」が受け入れている競合の窓)。黙って失わないよう、退避しなかったのに
        // 本番がコピー・削除した件数を数えて警告にする。
        var unstaged = UnstagedChanges(summary, cs);
        if (unstaged > 0)
        {
            log.Warn(Module, $"{name}: 一覧の後に {unstaged} 件が変更され、旧版を退避できなかった可能性があります "
                             + $"(コピー {summary.FilesCopied} 件 / 一覧の新規と上書き {cs.NewFiles + cs.Overwrites.Count} 件、"
                             + $"削除 {summary.FilesExtras} 件 (一覧の消える {cs.Extras.Count} 件は退避済み))");
        }
        return new SourceReport(source.Id, name, SkipReason.None, run.ExitCode, summary, cs.Extras.Count, cs.Overwrites.Count, verdict,
                                UnstagedChanges: unstaged);
    }

    /// <summary>
    /// 退避しなかったのに本番がコピー・削除した件数。一覧の消える・上書きは退避で本番の前に複製側から移してあるので、
    /// 本番の集計では上書き分は新規のコピーとして数えられ (コピー = 一覧の新規 + 上書き)、消える分は削除に現れない。
    /// したがって コピーの超過 (FilesCopied − (新規 + 上書き)、少ない分は数えない) + 削除 (FilesExtras) の全部。
    /// </summary>
    internal static int UnstagedChanges(RobocopySummary mirrorSummary, ChangeSet cs)
    {
        var copied = Math.Max(0, mirrorSummary.FilesCopied - ((long)cs.NewFiles + cs.Overwrites.Count));
        var removed = Math.Max(0, mirrorSummary.FilesExtras);
        return (int)Math.Min(int.MaxValue, copied + removed);
    }

    string LogPath(string displayName, string kind)
        => Path.Combine(paths.RobocopyLogDir, $"{_logStamp}-{displayName}-{kind}.log");

    /// <param name="Problem">robocopy の結果を使えない理由 (ログの準備に失敗)。null なら ExitCode と Lines を見る。</param>
    /// <param name="Lines">ログの行。ログが無い・読めなければ null。</param>
    readonly record struct RobocopyRun(int ExitCode, string[]? Lines, string? Problem);

    /// <summary>
    /// robocopy を 1 回実行してログを読む。前回の同名のログが残っていると、書かれなかったログを「在る」と読むので先に消す。
    /// 取り消し (OperationCanceledException) と、取り消しで止められなかった (RobocopyStopFailedException) はそのまま投げる。
    /// </summary>
    async Task<RobocopyRun> RunRobocopyAsync(IReadOnlyList<string> args, string logPath, string name, string stage, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(paths.RobocopyLogDir);
            File.Delete(logPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Error(Module, $"{name}: {stage}のログを準備できませんでした。", e);
            return new RobocopyRun(RobocopyExitCode.Fatal, null, $"{stage}のログを準備できません");
        }

        int exitCode;
        try
        {
            exitCode = await robocopy.RunAsync(args, ct).ConfigureAwait(false);
        }
        catch (RobocopyStopFailedException e)
        {
            // 取り消しの途中でしか起きない (ct は取り消し済み)。robocopy がまだ動いているかもしれないので、
            // 次の対象にも整理にも進まず、そのまま投げる。
            log.Error(Module, $"{name}: 取り消しで{stage}の robocopy を止められませんでした。", e);
            throw;
        }

        try
        {
            return new RobocopyRun(exitCode, File.ReadAllLines(logPath, Encoding.Unicode), null);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new RobocopyRun(exitCode, null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Warn(Module, $"{name}: {stage}のログを読めませんでした: {e.Message}");
            return new RobocopyRun(exitCode, null, null);
        }
    }

    /// <summary>
    /// MachineRoot → 複製フォルダー、および MachineRoot → _deleted → yyyyMMdd → 表示名 のうち、在るものに再解析ポイントが
    /// 無いことを確かめる。在るか確かめられなかったものも問題とする。問題が無ければ null。
    /// </summary>
    string? FindChainProblem(string mirror, string name)
    {
        var day = layout.DeletedDayPath(today);
        foreach (var path in new[] { layout.MachineRoot, mirror, layout.DeletedRoot, day, Path.Combine(day, name) })
        {
            switch (ProbeChainEntry(path, getAttributes))
            {
                case ChainEntry.ReparsePoint:
                    return $"保存先のフォルダーが再解析ポイント (ジャンクションなど) です: {path}";
                case ChainEntry.Unreadable:
                    return $"保存先のフォルダーを確かめられません: {path}";
            }
        }
        return null;
    }

    /// <summary>フォルダー 1 つの属性を見る。「無い」と言われたとき (FileNotFound / DirectoryNotFound) だけ Absent。</summary>
    internal static ChainEntry ProbeChainEntry(string path, Func<string, FileAttributes> getAttributes)
    {
        try
        {
            return (getAttributes(path) & FileAttributes.ReparsePoint) != 0 ? ChainEntry.ReparsePoint : ChainEntry.Directory;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return ChainEntry.Absent;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return ChainEntry.Unreadable;
        }
    }

    /// <summary>
    /// 一覧の直後に保存先を確かめ直す。目印まで確かめて Ok で、複製フォルダーが見えること。
    /// 複製フォルダーが無いのを認めるのは、一覧の前から無かった (ファイル数 0) うえに一覧も退避するものを挙げておらず、
    /// PC 名フォルダーが「見に行けない」ではないとき (初回) だけ。
    /// 戻り値の Check は再確認の結果 (空き容量の判定に使う)、Problem は問題が無ければ null。
    /// </summary>
    (DestinationCheck Check, string? Problem) RecheckDestination(string mirror, int mirrorFileCount, ChangeSet cs)
    {
        var again = checkDestination(dest);
        if (again.Status != DestinationStatus.Ok)
            return (again, $"一覧の後に保存先を確かめ直せません ({again.Status})");

        switch (fs.ProbeDirectory(mirror))
        {
            case DirectoryProbe.Exists:
                return (again, null);
            case DirectoryProbe.Unreachable:
                return (again, "一覧の後に複製フォルダーを見に行けません");
        }

        if (mirrorFileCount > 0 || cs.Extras.Count + cs.Overwrites.Count > 0)
            return (again, "一覧の後に複製フォルダーが見えなくなりました");
        return fs.ProbeDirectory(layout.MachineRoot) == DirectoryProbe.Unreachable
            ? (again, "一覧の後に PC 名のフォルダーを見に行けません")
            : (again, null);
    }

    /// <summary>この対象の本番で保存先に書き込む量 = 新規の合計 + 上書きされるファイルの元側の大きさ (負は数えず、溢れたら上限)。</summary>
    internal static long RequiredBytes(ChangeSet cs)
    {
        var total = Math.Max(0, cs.NewBytes);
        foreach (var o in cs.Overwrites)
        {
            if (o.Bytes <= 0) continue;
            total = total > long.MaxValue - o.Bytes ? long.MaxValue : total + o.Bytes;
        }
        return total;
    }

    /// <summary>バイトを GB (1024^3) の小数 1 桁で表す。</summary>
    static string Gb(long bytes) => (bytes / (1024d * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture);

    SourceReport Skip(SourceSettings source, SkipReason reason, string why, GuardVerdict? guard = null, bool logged = false)
    {
        if (!logged)
            log.Warn(Module, $"{source.DisplayName}: 飛ばしました ({why})");
        progress?.Report($"{source.DisplayName}: 飛ばしました ({why})");
        return new SourceReport(source.Id, source.DisplayName, reason, 0, null, 0, 0, guard);
    }

    SourceReport Fail(SourceSettings source, string why, Exception? e = null, int exitCode = RobocopyExitCode.Fatal)
    {
        log.Error(Module, $"{source.DisplayName}: 失敗しました ({why})", e);
        return new SourceReport(source.Id, source.DisplayName, SkipReason.None, exitCode, null, 0, 0, null);
    }
}
