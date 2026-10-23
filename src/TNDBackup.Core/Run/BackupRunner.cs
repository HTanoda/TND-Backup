using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.State;

namespace TNDBackup.Core.Run;

/// <summary>
/// 1 回の実行の司令塔 (設計書 6.3 / 6.4)。保存先に触ってよいかをここで決める。
/// state.json は読み書きしない (受け取った RunState を判定に使い、RunReport を返すだけ。記録は呼び出し側)。
/// <para>
/// 前提確認: 保存先の設定 → 有効な対象の有無と設定の矛盾 (id・表示名・データの置き場の重なり) →
/// 実行の排他 (RunLock。取れなければ AnotherRunInProgress、終わるまで持つ) →
/// 間引き (dry run は間引かない) → 保存先の到達と目印 → PC 名の登録 (dry run はしない)。
/// 対象ごとの判定・空き容量・複製は SourcePipeline。最後に (本番のみ) 古い退避フォルダーとログを整理する。
/// </para>
/// <para>
/// 取り消し (OperationCanceledException) と、取り消しで robocopy を止められなかった (RobocopyStopFailedException) は
/// そのまま投げる (整理も報告もしない)。
/// </para>
/// </summary>
public sealed class BackupRunner
{
    internal const string Module = "run";

    readonly AppPaths _paths;
    readonly IFileSystemProbe _fs;
    readonly IRobocopyRunner _robocopy;
    readonly ILogger _log;
    readonly Func<DateTimeOffset> _clock;
    readonly Func<DestinationSettings, DestinationCheck> _checkDestination;
    readonly Func<string, FileAttributes> _getAttributes;
    readonly Func<string, string> _resolveFinalPath;

    public BackupRunner(AppPaths paths, IFileSystemProbe fs, IRobocopyRunner robocopy, ILogger log, Func<DateTimeOffset> clock)
        : this(paths, fs, robocopy, log, clock, null, null)
    {
    }

    /// <summary>
    /// テスト用の差し込み口: 保存先の確認 (既定は DestinationProbe.Check。空き容量を不明にするなど)、
    /// 鎖の確認に使う属性の読み取り (既定は File.GetAttributes。「見に行けなかった」を注入する)、
    /// 元と保存先の実体のパスの解決 (既定は FinalPath.Resolve。解決できない場合を注入する) を差し替える。
    /// </summary>
    internal BackupRunner(AppPaths paths, IFileSystemProbe fs, IRobocopyRunner robocopy, ILogger log, Func<DateTimeOffset> clock,
                          Func<DestinationSettings, DestinationCheck>? checkDestination, Func<string, FileAttributes>? getAttributes,
                          Func<string, string>? resolveFinalPath = null)
    {
        _paths = paths;
        _fs = fs;
        _robocopy = robocopy;
        _log = log;
        _clock = clock;
        _checkDestination = checkDestination ?? new DestinationProbe(fs).Check;
        _getAttributes = getAttributes ?? File.GetAttributes;
        _resolveFinalPath = resolveFinalPath ?? FinalPath.Resolve;
    }

    /// <exception cref="OperationCanceledException">取り消された。</exception>
    /// <exception cref="RobocopyStopFailedException">取り消されたが、robocopy の終了を確かめられなかった。</exception>
    public async Task<RunReport> RunAsync(BackupSettings settings, RunState state, RunOptions o, IProgress<string>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 開始時刻を 1 回だけ読み、退避フォルダーの日付とログ名もここから決める (日付をまたいでも割れない)。
        var startedAt = _clock();
        var today = DateOnly.FromDateTime(startedAt.LocalDateTime);
        var mode = o.DryRun ? "お試し実行" : "実行";
        _log.Info(Module, $"{mode}を開始します (バージョン {o.AppVersion})。");

        var dest = settings.Destination;
        if (dest is null)
            return NotRun(NotRunReason.NoDestinationConfigured, "保存先が設定されていません", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);

        if (string.IsNullOrWhiteSpace(dest.Path) || !Path.IsPathFullyQualified(dest.Path))
        {
            _log.Error(Module, $"保存先のパスが空か、完全なパスではありません: {dest.Path}");
            return NotRun(NotRunReason.NoDestinationConfigured, "保存先が正しく設定されていません", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);
        }

        DestinationLayout layout;
        try
        {
            layout = new DestinationLayout(dest.Path, o.MachineName);
        }
        catch (ArgumentException e)
        {
            _log.Error(Module, $"保存先の中の PC 名フォルダーを決められません (PC 名 {o.MachineName})。", e);
            return NotRun(NotRunReason.NoDestinationConfigured, "保存先の中の PC 名フォルダーを決められません", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);
        }

        // 設定の矛盾は保存先を見に行く前に止める (dry run も同じ)。利用者の設定は書き換えない。
        var sources = settings.Sources.Where(s => s.Enabled).ToList();
        if (sources.Count == 0)
            return NotRun(NotRunReason.NoSourcesConfigured, "対象が設定されていません", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);
        if (FindSettingsIssue(sources, dest, layout) is { } invalid)
            return NotRun(NotRunReason.InvalidSettings, invalid.Message, startedAt, DestinationCheck.UnknownFreeBytes, o, ct, invalid.Issue);

        // 同じ PC 名フォルダーへの実行は 1 つだけ (dry run も。お試しの一覧の最中に本番が書き換えないように)。待たない。
        ct.ThrowIfCancellationRequested();
        var runLock = RunLock.TryAcquire(layout.MachineRoot);
        if (runLock is null)
            return NotRun(NotRunReason.AnotherRunInProgress, $"別の実行が進行中です ({layout.MachineRoot})", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);
        using (runLock)
            return await RunLockedAsync(settings, state, o, progress, startedAt, today, mode, dest, layout, sources, ct).ConfigureAwait(false);
    }

    /// <summary>実行の排他を取った後の残り: 間引き → 保存先の到達と目印 → PC 名の登録 → 対象ごと → 整理。</summary>
    async Task<RunReport> RunLockedAsync(BackupSettings settings, RunState state, RunOptions o, IProgress<string>? progress,
                                         DateTimeOffset startedAt, DateOnly today, string mode, DestinationSettings dest,
                                         DestinationLayout layout, IReadOnlyList<SourceSettings> sources, CancellationToken ct)
    {
        if (!o.DryRun && Throttle.ShouldSkip(state, startedAt, settings.Schedule.MinHoursBetweenRuns, o.Force))
            return NotRun(NotRunReason.Throttled, "前回の成功から間もないため実行しません", startedAt, DestinationCheck.UnknownFreeBytes, o, ct);

        var check = _checkDestination(dest);
        switch (check.Status)
        {
            case DestinationStatus.Unreachable:
                return NotRun(NotRunReason.DestinationUnreachable, "保存先が見つかりません", startedAt, check.FreeBytes, o, ct);
            case DestinationStatus.MarkerMissing:
                return NotRun(NotRunReason.MarkerMissing, "保存先に目印がありません", startedAt, check.FreeBytes, o, ct);
            case DestinationStatus.MarkerMismatch:
                return NotRun(NotRunReason.MarkerMismatch, "保存先が違います (目印が一致しません)", startedAt, check.FreeBytes, o, ct);
        }

        // 空き容量は対象ごとに一覧の直後で判定する (SourcePipeline)。前回の BytesCopied からの見込みは、
        // 初回の全量コピーの直後に誤って止めるので使わない。
        if (!o.DryRun)
        {
            ct.ThrowIfCancellationRequested();
            RegisterMachine(check, dest, o.MachineName);
        }

        var pipeline = new SourcePipeline(_paths, _fs, _robocopy, _log, _checkDestination, _getAttributes, _resolveFinalPath,
                                          dest, layout, today, startedAt, settings.BigChangeGuard, o, progress);
        var reports = new List<SourceReport>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            reports.Add(await RunSourceAsync(pipeline, source, ct).ConfigureAwait(false));
            ct.ThrowIfCancellationRequested();
        }

        if (!o.DryRun)
        {
            ct.ThrowIfCancellationRequested();
            Purge(dest, layout, today, settings, ct);
        }

        // 取り消された実行は報告を返さない (途中の結果を成功・失敗として記録させない)。
        ct.ThrowIfCancellationRequested();
        var report = new RunReport(RunReport.Classify(reports), NotRunReason.None, startedAt, _clock(), reports, check.FreeBytes, o.DryRun);
        _log.Info(Module, $"{mode}を終えました: {report.Outcome} (対象 {reports.Count} 件)");
        return report;
    }

    /// <summary>
    /// 1 対象を処理する。想定外の例外はその対象の失敗 (16) にして次の対象へ進む。
    /// 取り消し (OperationCanceledException) と、取り消しで robocopy を止められなかった (RobocopyStopFailedException) は
    /// そのまま投げる (robocopy がまだ動いているかもしれないので、次の対象にも整理にも進まない)。
    /// SourcePipeline は保存先に書く前に必ず確認を済ませるので、ここで捕まえても書きかけの状態で続けることはない。
    /// </summary>
    async Task<SourceReport> RunSourceAsync(SourcePipeline pipeline, SourceSettings source, CancellationToken ct)
    {
        try
        {
            return await pipeline.RunAsync(source, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or RobocopyStopFailedException))
        {
            _log.Error(Module, $"{source.DisplayName}: 想定外の誤りで失敗しました。", e);
            return new SourceReport(source.Id, source.DisplayName, SkipReason.None, RobocopyExitCode.Fatal, null, 0, 0, null);
        }
    }

    /// <summary>実行せずの報告。取り消されていたら報告ではなく OperationCanceledException にする。</summary>
    RunReport NotRun(NotRunReason reason, string message, DateTimeOffset startedAt, long freeBytes, RunOptions o, CancellationToken ct,
                     SettingsIssue issue = SettingsIssue.None)
    {
        ct.ThrowIfCancellationRequested();
        if (reason == NotRunReason.Throttled)
            _log.Info(Module, $"実行しませんでした: {message}");
        else
            _log.Warn(Module, $"実行しませんでした: {message}");
        return new RunReport(RunOutcome.NotRun, reason, startedAt, _clock(), [], freeBytes, o.DryRun, issue);
    }

    /// <summary>
    /// 有効な対象とデータの置き場の矛盾を探す。問題が無ければ null。見る順: id が無い → id の重複 →
    /// 表示名の重複 (複製フォルダーのパスを大文字小文字を区別せずに比べる) → データの置き場と保存先・対象の重なり。
    /// 表示名をフォルダー名に使えない対象・完全なパスでない対象は、ここでは比べない (SourcePipeline がその対象を飛ばす)。
    /// </summary>
    (SettingsIssue Issue, string Message)? FindSettingsIssue(IReadOnlyList<SourceSettings> sources, DestinationSettings dest, DestinationLayout layout)
    {
        var missing = sources.Where(s => s.Id == Guid.Empty).Select(s => s.DisplayName).ToList();
        if (missing.Count > 0)
            return (SettingsIssue.MissingId, $"id が無い対象があります: {string.Join("、", missing)}");

        var sameId = sources.GroupBy(s => s.Id).FirstOrDefault(g => g.Count() > 1);
        if (sameId is not null)
            return (SettingsIssue.DuplicateId, $"設定に同じ Id の対象があります: {sameId.Key} ({string.Join("、", sameId.Select(s => s.DisplayName))})");

        var byMirror = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in sources)
        {
            string mirror;
            try
            {
                mirror = layout.MirrorPath(s.DisplayName);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (byMirror.TryGetValue(mirror, out var first))
                return (SettingsIssue.DuplicateDisplayName, $"設定に同じ表示名の対象があります: {first} と {s.DisplayName}");
            byMirror.Add(mirror, s.DisplayName);
        }

        // データの置き場 (ログ・状態) が保存先か対象の中にあると、目印の照合の前や複製の最中に自分で書き込んでしまう。
        try
        {
            if (PathRelation.IsSameOrNested(_paths.DataRoot, dest.Path))
                return (SettingsIssue.DataRootOverlap, $"データの置き場が保存先と重なっています: {_paths.DataRoot}");
        }
        catch (ArgumentException)
        {
            return (SettingsIssue.DataRootOverlap, $"データの置き場が完全なパスではありません: {_paths.DataRoot}");
        }
        foreach (var s in sources)
        {
            bool overlaps;
            try
            {
                overlaps = PathRelation.IsSameOrNested(_paths.DataRoot, s.Path);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (overlaps)
                return (SettingsIssue.DataRootOverlap, $"データの置き場が対象 {s.DisplayName} と重なっています: {_paths.DataRoot}");
        }
        return null;
    }

    /// <summary>
    /// 目印の Machines に PC 名が無ければ加える。失敗してもログに残して続ける
    /// (対象ごとに保存先と目印を確かめ直してから書くので、ここで止めなくても安全側に倒れる)。
    /// </summary>
    void RegisterMachine(DestinationCheck check, DestinationSettings dest, string machineName)
    {
        var machines = check.Marker?.Machines ?? [];
        if (machines.Contains(machineName, StringComparer.OrdinalIgnoreCase))
            return;
        try
        {
            DestinationMarker.AddMachine(dest.Path, machineName);
            _log.Info(Module, $"保存先の目印に PC 名 {machineName} を登録しました。");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Error(Module, $"保存先の目印に PC 名 {machineName} を登録できませんでした。", e);
        }
    }

    /// <summary>
    /// 古い退避フォルダーとログの整理 (本番のみ)。退避フォルダーは、保存先と目印をもう一度確かめ、PC 名フォルダーと
    /// _deleted が再解析ポイントでないときだけ整理する (_deleted の外の日付フォルダーを消さないため)。
    /// 失敗はログに残し、実行の結果は変えない。
    /// </summary>
    void Purge(DestinationSettings dest, DestinationLayout layout, DateOnly today, BackupSettings settings, CancellationToken ct)
    {
        var retention = new Retention(_log);
        try
        {
            if (CanPurgeDeleted(dest, layout))
            {
                ct.ThrowIfCancellationRequested();
                retention.PurgeDeleted(layout.DeletedRoot, today, settings.RetentionDays, ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Error(Module, "古い退避フォルダーの整理に失敗しました。", e);
        }

        try
        {
            retention.PurgeLogs(_paths.LogDir, today, settings.LogRetentionDays, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Error(Module, "古いログの整理に失敗しました。", e);
        }
    }

    bool CanPurgeDeleted(DestinationSettings dest, DestinationLayout layout)
    {
        if (_checkDestination(dest).Status != DestinationStatus.Ok)
        {
            _log.Warn(Module, "保存先を確かめ直せなかったため、古い退避フォルダーの整理をしません。");
            return false;
        }
        foreach (var path in new[] { layout.MachineRoot, layout.DeletedRoot })
        {
            switch (SourcePipeline.ProbeChainEntry(path, _getAttributes))
            {
                case ChainEntry.Absent:
                    return false; // 整理するものが無い
                case ChainEntry.ReparsePoint:
                    _log.Warn(Module, $"再解析ポイントのため、古い退避フォルダーの整理をしません: {path}");
                    return false;
                case ChainEntry.Unreadable:
                    _log.Warn(Module, $"確かめられなかったため、古い退避フォルダーの整理をしません: {path}");
                    return false;
            }
        }
        return true;
    }
}
