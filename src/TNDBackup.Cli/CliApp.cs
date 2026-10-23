using System.Reflection;
using TNDBackup.Core;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.State;

namespace TNDBackup.Cli;

/// <summary>
/// コマンドラインの 1 回の実行: 引数 → データの置き場 → 設定・状態 → BackupRunner → 表示と記録。
/// 利用者に見せるのは日本語の 1 行の案内だけで、例外の詳細 (スタックトレース) はログにだけ書く。
/// 終了コード: 0 成功 (警告つきを含む)、1 失敗・中断、2 実行せず (使い方の誤り・設定ファイルの破損を含む)。
/// </summary>
internal static class CliApp
{
    const string Module = "cli";

    public static Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output)
        => RunAsync(args, output, afterRunnerReturned: null);

    /// <param name="afterRunnerReturned">
    /// テスト用の差し込み口。BackupRunner が報告を返した直後 (CLI が取り消しを確かめ直す前) に呼ぶ。
    /// Ctrl+C を自動で起こす手段が無いので、「Core の最後の取り消し確認を通ったあとに Ctrl+C が届いた」をこれで再現する。
    /// </param>
    internal static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, Action<CancellationTokenSource>? afterRunnerReturned)
    {
        var parsed = CliArguments.Parse(args);
        if (parsed is null)
        {
            output.WriteLine(CliArguments.Usage);
            return 2;
        }

        AppPaths paths;
        DailyFileLogger log;
        try
        {
            paths = parsed.DataRoot is null ? AppPaths.Default : new AppPaths(Path.GetFullPath(parsed.DataRoot));
            Directory.CreateDirectory(paths.DataRoot);
            Directory.CreateDirectory(paths.LogDir);
            Directory.CreateDirectory(paths.RobocopyLogDir);
            log = new DailyFileLogger(paths.LogDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // ログの置き場そのものを作れないので、ログには書けない。理由の文だけを出す (スタックトレースは出さない)。
            output.WriteLine($"データの置き場を準備できませんでした ({parsed.DataRoot ?? AppPaths.Default.DataRoot}): {e.Message}");
            return 1;
        }

        using (log)
        using (var cts = new CancellationTokenSource())
        {
            // Ctrl+C は処理の最後 (結果の表示と状態の保存) まで受け止める。購読の間はプロセスを既定の終了で止めないので、
            // どの時点で押されても終了コードと締めの 1 行を出して終わる。取り消しとして扱うのは BackupRunner が返るまでで、
            // それより後 (表示・保存の最中) に届いた Ctrl+C は保存を最後まで行い、通常の締めで終わる。
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true; // プロセスをすぐには終わらせず、robocopy を止めてから抜ける
                try { cts.Cancel(); } catch (ObjectDisposedException) { /* 終わった後の Ctrl+C */ }
            };
            Console.CancelKeyPress += onCancel;
            try
            {
                int exitCode;
                try
                {
                    exitCode = await RunWithLogAsync(parsed, paths, log, output, cts, afterRunnerReturned).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    var file = log.TryError(Module, "処理に失敗しました。", e);
                    output.WriteLine($"処理に失敗しました。{SeeLog(file, paths)}");
                    exitCode = 1;
                }
                log.Info(Module, $"終了コード {exitCode} で終わります。");
                return exitCode;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
    }

    static async Task<int> RunWithLogAsync(CliArguments parsed, AppPaths paths, DailyFileLogger log, TextWriter output,
                                           CancellationTokenSource cts, Action<CancellationTokenSource>? afterRunnerReturned)
    {
        BackupSettings settings;
        try
        {
            settings = SettingsStore.Load(paths.SettingsPath);
        }
        catch (SettingsLoadException e)
        {
            var file = log.TryError(Module, "設定ファイルを読めませんでした。", e);
            output.WriteLine($"設定ファイルを読めませんでした。{SeeLog(file, paths)}");
            return 2;
        }

        RunState state;
        try
        {
            state = StateStore.Load(paths.StatePath);
        }
        catch (StateLoadException e)
        {
            // state.json は実行の結果から作り直せる情報なので、空の状態から続ける (間引きは今回だけ効かない)。
            log.Warn(Module, $"状態ファイルを読めないため、空の状態から始めます: {e.Message} ({e.InnerException?.Message})");
            state = RunState.Empty;
        }

        var options = new RunOptions(parsed.DryRun, parsed.Force, parsed.OverrideGuard, Environment.MachineName, AppVersion());
        var runner = new BackupRunner(paths, new RealFileSystemProbe(), new ProcessRobocopyRunner(), log, () => DateTimeOffset.Now);

        RunReport report;
        try
        {
            report = await runner.RunAsync(settings, state, options, null, cts.Token).ConfigureAwait(false);
            afterRunnerReturned?.Invoke(cts);
            // Core の最後の取り消し確認を通ったあとに届いた Ctrl+C も中断として扱い、結果を表示も記録もしない
            // (記録しないのは安全側: 次回は間引かれずに実行される)。
            cts.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            log.Warn(Module, "取り消されたため中断しました。");
            output.WriteLine("中断しました。");
            return 1;
        }
        catch (RobocopyStopFailedException e)
        {
            var file = log.TryError(Module, "取り消しで robocopy を停止できませんでした。", e);
            output.WriteLine($"robocopy を停止できませんでした。タスク マネージャーで robocopy.exe を確認してください。{SeeLog(file, paths)}");
            return 1;
        }

        var guardOverride = CliArguments.GuardOverrideCommand(parsed.DataRoot is null ? null : paths.DataRoot);
        foreach (var line in ReportText.SourceLines(report, guardOverride))
            output.WriteLine(line);

        // 失敗ありの案内は、失敗を実際に書けたログのファイルだけを指す (日付をまたいだ実行でも、書けなかったときも食い違わない)。
        var failureLog = report.Outcome == RunOutcome.Failed ? log.TryError(Module, FailureSummary(report)) : null;

        // 締めの 1 行は記録の成否を見てから出す (保存に失敗したら、結果の締めの代わりに記録の失敗を締めにする)。
        // お試し実行は何も記録しない (state.json に触れない)。別の実行が進行中で実行しなかったときも記録しない:
        // こちらが state.json を読んでから保存するまでの間に先の実行が保存を終えると、先の実行の記録を古い状態で上書きしてしまう。
        var record = !report.DryRun && report.NotRun != NotRunReason.AnotherRunInProgress;
        if (record)
        {
            try
            {
                StateStore.Save(paths.StatePath, StateStore.Apply(state, report));
            }
            catch (Exception e)
            {
                // 複製は済んでいる (または実行しなかった) が、その記録が無いと次回の間引きと通知が正しく判断できない。
                var file = log.TryError(Module, "実行の結果を状態ファイルに記録できませんでした。", e);
                output.WriteLine($"実行の結果を記録できませんでした。{SeeLog(file, paths)}");
                return 1;
            }
        }

        output.WriteLine(ReportText.FinalLine(report, settings, SeeLog(failureLog, paths)));
        return report.ExitCode;
    }

    static string FailureSummary(RunReport report)
    {
        var failed = report.Sources
            .Where(s => !RobocopyExitCode.IsSuccess(s.RobocopyExitCode))
            .Select(s => s switch
            {
                { Space: not null } => $"{s.DisplayName} (終了コード {s.RobocopyExitCode}、保存先の空き容量不足)",
                { StagingFailures: > 0 } => $"{s.DisplayName} (終了コード {s.RobocopyExitCode}、退避できなかった項目 {s.StagingFailures} 件)",
                _ => $"{s.DisplayName} (終了コード {s.RobocopyExitCode})",
            });
        return $"失敗した対象があります: {string.Join("、", failed)}";
    }

    /// <summary>ログの場所の案内。ログに書けなかったときは「ログを見て」とは言わない。</summary>
    static string SeeLog(string? logFile, AppPaths paths)
        => logFile is not null
            ? $"詳細はログ ({logFile}) を確認してください。"
            : $"ログにも記録できませんでした (ログの置き場: {paths.LogDir})。";

    /// <summary>Core の製品バージョン (x.y.z)。ビルドが付ける "+コミット" は除く。</summary>
    static string AppVersion()
    {
        var assembly = typeof(BackupRunner).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0];
        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
