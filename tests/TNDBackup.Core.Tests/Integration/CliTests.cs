using TNDBackup.Cli;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests.Integration;

/// <summary>
/// Program.Main を直接呼ぶ (プロセスは起動しない)。標準出力は Console.SetOut で受け取る。
/// Console はプロセス全体で 1 つなので、このクラスのテストは並列にしない (xUnit はクラス内を順に実行する)。
/// </summary>
[Trait("Category", "Integration")]
public class CliTests
{
    static async Task<(int ExitCode, string[] Lines)> RunMainAsync(params string[] args)
    {
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        int exitCode;
        try
        {
            exitCode = await Program.Main(args);
        }
        finally
        {
            Console.SetOut(original);
        }
        var lines = captured.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        return (exitCode, lines);
    }

    [Fact]
    public async Task DryRun_PrintsOneLinePerSource_AndExit0()
    {
        var root = TestDir.New();
        var src = Path.Combine(root, "src");
        var dest = Path.Combine(root, "dest");
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(src, "a.txt"), "hello");
        var marker = DestinationMarker.Create(dest, "PC-A", "0.1.0");
        var paths = new AppPaths(data);
        SettingsStore.Save(paths.SettingsPath, BackupSettings.Default with
        {
            Destination = new DestinationSettings(dest, marker.Id),
            Sources = [new SourceSettings(Guid.NewGuid(), src, "Docs", true, [], [])],
        });

        var (exitCode, lines) = await RunMainAsync("--dry-run", "--data-root", data);

        Assert.Equal(0, exitCode);
        var docs = Assert.Single(lines, l => l.StartsWith("Docs:", StringComparison.Ordinal));
        Assert.Equal("Docs: コピー 1 件 0.0 MB / 退避 0 件 (消える 0、書き換え 0)", docs);
        // お試し実行は何も記録しない・書かない
        Assert.False(File.Exists(paths.StatePath));
        Assert.False(Directory.Exists(Path.Combine(dest, Environment.MachineName)));
    }

    [Fact]
    public async Task Run_WithoutDestination_Exit2()
    {
        var data = Path.Combine(TestDir.New(), "data");

        var (exitCode, lines) = await RunMainAsync("--run", "--data-root", data);

        Assert.Equal(2, exitCode);
        Assert.Contains(lines, l => l.Contains("保存先が設定されていません", StringComparison.Ordinal));
        // 本番の実行は「実行しなかった」ことも記録する
        var state = StateStore.Load(new AppPaths(data).StatePath);
        Assert.Equal(RunOutcome.NotRun, state.LastOutcome);
        Assert.Equal(NotRunReason.NoDestinationConfigured, state.LastReport!.NotRun);
        Assert.True(File.Exists(Path.Combine(data, "logs", AppPaths.LogFileName(DateTime.Now))));
    }

    [Fact]
    public async Task UnknownArgs_PrintsUsage_Exit2()
    {
        var (exitCode, lines) = await RunMainAsync("--bogus");

        Assert.Equal(2, exitCode);
        Assert.Contains(lines, l => l.StartsWith("使い方", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData()]
    [InlineData("--run", "--dry-run")]
    [InlineData("--dry-run", "--force")]
    [InlineData("--force")]
    [InlineData("--run", "--run")]
    [InlineData("--run", "--data-root")]
    // --data-root の値の位置に別の引数が来たら、それを置き場のフォルダー名として取らない (矛盾した指定を本番実行にしない)
    [InlineData("--run", "--data-root", "--dry-run")]
    [InlineData("--dry-run", "--data-root", "--run")]
    public async Task InvalidArgs_PrintsUsage_Exit2(params string[] args)
    {
        var (exitCode, lines) = await RunMainAsync(args);

        Assert.Equal(2, exitCode);
        Assert.Contains(lines, l => l.StartsWith("使い方", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorruptSettings_Exit2_WithoutStackTrace()
    {
        var data = Path.Combine(TestDir.New(), "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(new AppPaths(data).SettingsPath, "{ not json");

        var (exitCode, lines) = await RunMainAsync("--run", "--data-root", data);

        Assert.Equal(2, exitCode);
        var line = Assert.Single(lines);
        Assert.StartsWith("設定ファイルを読めませんでした。詳細はログ (", line);
        Assert.DoesNotContain("Exception", line);
        Assert.False(File.Exists(new AppPaths(data).StatePath));
    }

    /// <summary>保存先 (目印つき) と元フォルダー 1 件 (表示名 Docs) の設定を書いた置き場。</summary>
    sealed class Backup
    {
        public string Src { get; }
        public string Dest { get; }
        public string Data { get; }
        public AppPaths Paths => new(Data);
        public string Mirror => Path.Combine(Dest, Environment.MachineName, "Docs");

        /// <param name="rootName">null でなければ、置き場・元・保存先をこの名前のフォルダー (空白を含めてよい) の下に作る。</param>
        public Backup(BigChangeGuardSettings? guard = null, string? rootName = null)
        {
            var root = rootName is null ? TestDir.New() : Path.Combine(TestDir.New(), rootName);
            Src = Path.Combine(root, "src");
            Dest = Path.Combine(root, "dest");
            Data = Path.Combine(root, "data");
            Directory.CreateDirectory(Src);
            Directory.CreateDirectory(Dest);
            var marker = DestinationMarker.Create(Dest, "PC-A", "0.1.0");
            SettingsStore.Save(Paths.SettingsPath, BackupSettings.Default with
            {
                Destination = new DestinationSettings(Dest, marker.Id),
                Sources = [new SourceSettings(Guid.NewGuid(), Src, "Docs", true, [], [])],
                BigChangeGuard = guard ?? BackupSettings.Default.BigChangeGuard,
            });
        }

        public string WriteSource(string name, string text)
        {
            var path = Path.Combine(Src, name);
            File.WriteAllText(path, text);
            return path;
        }
    }

    static string[] SplitLines(string text) => text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>「詳細はログ (パス) を確認してください。」の パス を取り出す。</summary>
    static string LogFileIn(string line)
    {
        const string Lead = "詳細はログ (";
        const string Tail = ") を確認してください。";
        Assert.Contains(Lead, line);
        Assert.EndsWith(Tail, line);
        var start = line.IndexOf(Lead, StringComparison.Ordinal) + Lead.Length;
        return line[start..^Tail.Length];
    }

    [Fact]
    public async Task Failed_ClosingLine_NamesTheLogFileThatRecordedTheFailure()
    {
        var b = new Backup();
        var locked = b.WriteSource("a.txt", "hello");

        (int ExitCode, string[] Lines) result;
        // 元のファイルを排他で開いたままにして、robocopy の複製を失敗させる (終了コード 8 以上)
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = await RunMainAsync("--run", "--data-root", b.Data);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(2, result.Lines.Length); // 対象の行 + 締めの 1 行
        Assert.StartsWith("Docs: 失敗しました (終了コード ", result.Lines[0]);
        Assert.StartsWith("失敗あり。", result.Lines[1]);
        // 案内したファイルは在り、CLI の失敗の記録がそこに書かれている
        var logFile = LogFileIn(result.Lines[1]);
        Assert.True(File.Exists(logFile), logFile);
        Assert.Contains("[ERROR] cli: ", File.ReadAllText(logFile));
    }

    [Fact]
    public async Task Failed_LogNotWritable_ClosingLineSaysSo_InsteadOfPointingAtTheLog()
    {
        var b = new Backup();
        var locked = b.WriteSource("a.txt", "hello");
        var logDir = Path.Combine(b.Data, "logs");
        // 今日の日次ログと同じ名前のフォルダーを置いて、日次ログを書けなくする
        Directory.CreateDirectory(Path.Combine(logDir, AppPaths.LogFileName(DateTime.Now)));

        (int ExitCode, string[] Lines) result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = await RunMainAsync("--run", "--data-root", b.Data);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(2, result.Lines.Length);
        Assert.StartsWith("Docs: 失敗しました (終了コード ", result.Lines[0]);
        Assert.Equal($"失敗あり。ログにも記録できませんでした (ログの置き場: {logDir})。", result.Lines[1]);
    }

    [Fact]
    public async Task CancelArrivingAfterRunnerReturned_Exit1_WithoutRecording()
    {
        var b = new Backup();
        b.WriteSource("a.txt", "hello");
        var output = new StringWriter();
        var hookCalls = 0;

        // Core の最後の取り消し確認を通って報告が返った直後に Ctrl+C が届いた、を再現する
        var exitCode = await CliApp.RunAsync(["--run", "--data-root", b.Data], output, cts =>
        {
            hookCalls++;
            cts.Cancel();
        });

        Assert.Equal(1, hookCalls);
        Assert.Equal(1, exitCode);
        Assert.Equal(["中断しました。"], SplitLines(output.ToString()));
        Assert.False(File.Exists(b.Paths.StatePath)); // 取り消した実行は記録しない (次回は間引かれずに実行される)
    }

    [Fact]
    public async Task AnotherRunInProgress_Exit2_AndDoesNotRecordState()
    {
        // 後から来た実行が state.json を保存すると、先の実行の成功の記録を古い状態で上書きしうるので記録しない
        var b = new Backup();
        b.WriteSource("a.txt", "hello");
        var lockName = TNDBackup.Core.Run.RunLock.NameFor(Path.Combine(b.Dest, Environment.MachineName));
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var mutex = new Mutex(false, lockName);
            mutex.WaitOne();
            held.Set();
            release.Wait();
            mutex.ReleaseMutex();
        }) { IsBackground = true };
        holder.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(10)));

        (int ExitCode, string[] Lines) result;
        try
        {
            result = await RunMainAsync("--run", "--data-root", b.Data);
        }
        finally
        {
            release.Set();
            Assert.True(holder.Join(TimeSpan.FromSeconds(10)));
        }

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("実行しませんでした (別の実行が進行中です)", Assert.Single(result.Lines));
        Assert.False(File.Exists(b.Paths.StatePath));
        Assert.False(Directory.Exists(b.Mirror));
    }

    [Fact]
    public async Task StateSaveFails_PrintsOneClosingLine_Exit1()
    {
        var data = Path.Combine(TestDir.New(), "data");
        var statePath = new AppPaths(data).StatePath;
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        File.WriteAllText(statePath, "{}");
        // 読み取り専用の state.json には差し替え (File.Move の上書き) ができない
        File.SetAttributes(statePath, FileAttributes.ReadOnly);
        (int ExitCode, string[] Lines) result;
        try
        {
            result = await RunMainAsync("--run", "--data-root", data);
        }
        finally
        {
            File.SetAttributes(statePath, FileAttributes.Normal);
        }

        Assert.Equal(1, result.ExitCode);
        var line = Assert.Single(result.Lines); // 「実行しませんでした」は出さず、記録の失敗だけが締めの 1 行
        Assert.StartsWith("実行の結果を記録できませんでした。", line);
        Assert.True(File.Exists(LogFileIn(line)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("with space")]   // 置き場のパスに空白があっても、案内の引数は 1 つの引数として読める
    public async Task GuardBlocked_HintedCommand_RunsImmediately_WithoutBeingThrottled(string? rootName)
    {
        var b = new Backup(new BigChangeGuardSettings(Ratio: 0.5, MinFiles: 1), rootName);
        var aFile = b.WriteSource("a.txt", "a");
        var bFile = b.WriteSource("b.txt", "b");
        b.WriteSource("c.txt", "c");
        var first = await RunMainAsync("--run", "--data-root", b.Data);
        Assert.Equal(0, first.ExitCode);

        // 3 件中 2 件を消す: 退避 2 件 > 0.5 × 3 件 なので歯止めで止まる (直前に成功しているので --force で間引きを外す)
        File.Delete(aFile);
        File.Delete(bFile);
        var second = await RunMainAsync("--run", "--force", "--data-root", b.Data);
        Assert.Equal(0, second.ExitCode);
        var guardLine = Assert.Single(second.Lines, l => l.StartsWith("Docs: 変更が大きすぎるため止めました", StringComparison.Ordinal));
        const string Lead = "確かめたうえで実行するには ";
        Assert.Contains(Lead, guardLine);
        var hint = guardLine[(guardLine.IndexOf(Lead, StringComparison.Ordinal) + Lead.Length)..];
        Assert.Equal($"--run --force --override-guard --data-root {CliArguments.QuoteArg(b.Data)}", hint);

        // 案内どおりにすぐ実行すると、間引かれずに複製まで進む (案内の文字列は Windows の規則で引数に分ける)
        var hintArgs = SplitCommandLine(hint);
        Assert.Equal(["--run", "--force", "--override-guard", "--data-root", b.Data], hintArgs);
        var third = await RunMainAsync(hintArgs);
        Assert.Equal(0, third.ExitCode);
        Assert.Equal("完了 (すべて成功)", third.Lines[^1]);
        Assert.Equal(["c.txt"], Directory.GetFiles(b.Mirror).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(null, "--run --force --override-guard")]
    [InlineData(@"C:\data", @"--run --force --override-guard --data-root C:\data")]
    [InlineData(@"C:\my data", @"--run --force --override-guard --data-root ""C:\my data""")]
    // 閉じの " の直前の \ は 2 つにする (1 つだと " が打ち消されて引数が閉じない)
    [InlineData(@"C:\my data\", @"--run --force --override-guard --data-root ""C:\my data\\""")]
    public void GuardOverrideCommand_KeepsDataRoot_AsOneArgument(string? dataRoot, string expected)
    {
        Assert.Equal(expected, CliArguments.GuardOverrideCommand(dataRoot));
        if (dataRoot is not null)
            Assert.Equal(dataRoot, SplitCommandLine(expected)[^1]); // 分け直すと元の値に戻る
    }

    /// <summary>
    /// コマンドラインの文字列を、Windows (CommandLineToArgvW / C ランタイム) の規則で引数に分ける (CliArguments.QuoteArg の逆)。
    /// 引用の外の空白で区切る。" の直前の \ が 2n 個なら \ n 個 + 引用の開閉、2n+1 個なら \ n 個 + 文字の "。
    /// " が続かない \ はそのまま。
    /// </summary>
    static string[] SplitCommandLine(string commandLine)
    {
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var hasArg = false;
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (c == '\\')
            {
                var n = 0;
                while (i < commandLine.Length && commandLine[i] == '\\') { n++; i++; }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', n / 2);
                    if (n % 2 == 1) current.Append('"');
                    else inQuotes = !inQuotes;
                }
                else
                {
                    current.Append('\\', n);
                    i--;
                }
                hasArg = true;
            }
            else if (c == '"')
            {
                inQuotes = !inQuotes;
                hasArg = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasArg) args.Add(current.ToString());
                current.Clear();
                hasArg = false;
            }
            else
            {
                current.Append(c);
                hasArg = true;
            }
        }
        if (hasArg) args.Add(current.ToString());
        return args.ToArray();
    }
}
