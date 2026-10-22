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

    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output)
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
        {
            int exitCode;
            try
            {
                exitCode = await RunWithLogAsync(parsed, paths, log, output).ConfigureAwait(false);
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
    }

    static async Task<int> RunWithLogAsync(CliArguments parsed, AppPaths paths, DailyFileLogger log, TextWriter output)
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

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true; // プロセスをすぐには終わらせず、robocopy を止めてから抜ける
            try { cts.Cancel(); } catch (ObjectDisposedException) { /* 終わった後の Ctrl+C */ }
        };
        Console.CancelKeyPress += onCancel;
        RunReport report;
        try
        {
            report = await runner.RunAsync(settings, state, options, null, cts.Token).ConfigureAwait(false);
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
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }

        foreach (var line in ReportText.SourceLines(report))
            output.WriteLine(line);
        output.WriteLine(ReportText.FinalLine(report, settings, TodayLogFile(paths)));

        // お試し実行は何も記録しない (state.json に触れない)。
        if (report.DryRun)
            return report.ExitCode;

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
        return report.ExitCode;
    }

    /// <summary>ログの場所の案内。ログに書けなかったときは「ログを見て」とは言わない。</summary>
    static string SeeLog(string? logFile, AppPaths paths)
        => logFile is not null
            ? $"詳細はログ ({logFile}) を確認してください。"
            : $"ログにも記録できませんでした (ログの置き場: {paths.LogDir})。";

    static string TodayLogFile(AppPaths paths) => Path.Combine(paths.LogDir, AppPaths.LogFileName(DateTime.Now));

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
