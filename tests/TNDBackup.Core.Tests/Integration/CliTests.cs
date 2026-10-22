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
}
