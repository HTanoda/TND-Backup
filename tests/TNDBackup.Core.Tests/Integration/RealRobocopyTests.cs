using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.State;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests.Integration;

/// <summary>
/// 実 robocopy (ProcessRobocopyRunner) と実ファイルシステム (RealFileSystemProbe) で BackupRunner を通す。
/// robocopy の出力は OS の表示言語で変わるが、解析は言語に依存しないので、コードページの細工はしない。
/// </summary>
[Trait("Category", "Integration")]
public class RealRobocopyTests
{
    const string Machine = "PC-A";

    static readonly DateTimeOffset Day1 = new(new DateTime(2026, 10, 22, 12, 0, 0, DateTimeKind.Local));
    static readonly DateTimeOffset Day2 = new(new DateTime(2026, 10, 23, 12, 0, 0, DateTimeKind.Local));

    // robocopy は /FFT (2 秒単位) で時刻を比べるので、書き換えの判定を時刻の近さに任せず、更新日時をはっきり離す。
    static readonly DateTime OldWrite = new(2026, 10, 20, 10, 0, 0, DateTimeKind.Local);
    static readonly DateTime NewWrite = new(2026, 10, 21, 10, 0, 0, DateTimeKind.Local);

    sealed class Env
    {
        public string Root { get; } = TestDir.New();
        public string Src => Path.Combine(Root, "src");
        public string Dest => Path.Combine(Root, "dest");
        public string Data => Path.Combine(Root, "data");
        public string Mirror => Path.Combine(Dest, Machine, "Docs");
        public string DeletedDocs(DateTimeOffset day)
            => Path.Combine(Dest, Machine, "_deleted", day.LocalDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "Docs");
        public BackupSettings Settings { get; }

        public Env(params string[] excludeDirNames)
        {
            Directory.CreateDirectory(Src);
            Directory.CreateDirectory(Dest);
            var marker = DestinationMarker.Create(Dest, Machine, "0.1.0");
            Settings = BackupSettings.Default with
            {
                Destination = new DestinationSettings(Dest, marker.Id),
                Sources = [new SourceSettings(Guid.NewGuid(), Src, "Docs", true, excludeDirNames, [])],
            };
        }

        public Task<RunReport> RunAsync(DateTimeOffset now, bool dryRun)
        {
            var runner = new BackupRunner(new AppPaths(Data), new RealFileSystemProbe(), new ProcessRobocopyRunner(),
                                          new NullLogger(), () => now);
            return runner.RunAsync(Settings, RunState.Empty, new RunOptions(dryRun, Force: true, OverrideGuard: false, Machine, "0.1.0"),
                                   null, CancellationToken.None);
        }

        public void WriteSource(string relative, string text, DateTime lastWrite)
        {
            var path = Path.Combine(Src, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            File.SetLastWriteTime(path, lastWrite);
        }

        /// <summary>保存先の全ファイルの相対パスと中身 (お試し実行で何も変わらないことの比較用)。</summary>
        public SortedDictionary<string, string> SnapshotDest()
        {
            var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(Dest, "*", SearchOption.AllDirectories))
                result[Path.GetRelativePath(Dest, file)] = File.ReadAllText(file);
            return result;
        }
    }

    [Fact]
    public async Task EndToEnd_FirstRun_ThenChange_ThenDelete_StagesPreviousVersions()
    {
        // 1) 元に a.txt と sub\b.txt
        var env = new Env();
        env.WriteSource("a.txt", "v1", OldWrite);
        env.WriteSource(Path.Combine("sub", "b.txt"), "v1", OldWrite);

        // 2) 初回: 全部が複製され、退避するものは無い
        var first = await env.RunAsync(Day1, dryRun: false);

        Assert.Equal(RunOutcome.Success, first.Outcome);
        var firstSource = Assert.Single(first.Sources);
        Assert.Equal(SkipReason.None, firstSource.Skip);
        Assert.True(RobocopyExitCode.IsSuccess(firstSource.RobocopyExitCode), $"終了コード {firstSource.RobocopyExitCode}");
        Assert.Equal(2, firstSource.Summary!.FilesCopied);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.Mirror, "a.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.Mirror, "sub", "b.txt")));
        Assert.False(Directory.Exists(Path.Combine(env.Dest, Machine, "_deleted")));

        // 3) 翌日: a.txt を書き換え、sub\b.txt を消し、c.txt を足す
        env.WriteSource("a.txt", "v2", NewWrite);
        File.Delete(Path.Combine(env.Src, "sub", "b.txt"));
        env.WriteSource("c.txt", "v1", NewWrite);

        // 4) 2 回目: 複製は新しい内容になり、消える旧版と書き換わる旧版は翌日の退避フォルダーへ
        var second = await env.RunAsync(Day2, dryRun: false);

        Assert.Equal(RunOutcome.Success, second.Outcome);
        var secondSource = Assert.Single(second.Sources);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(env.Mirror, "a.txt")));
        Assert.False(File.Exists(Path.Combine(env.Mirror, "sub", "b.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.Mirror, "c.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.DeletedDocs(Day2), "a.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(env.DeletedDocs(Day2), "sub", "b.txt")));
        Assert.Equal(1, secondSource.StagedOverwrites);
        Assert.Equal(1, secondSource.StagedExtras);
        Assert.Equal(0, secondSource.StagingFailures);
        Assert.Equal(2, secondSource.Summary!.FilesCopied);

        // 5) お試し実行: 保存先は何も変わらず、退避の見込みも無い
        var before = env.SnapshotDest();

        var dry = await env.RunAsync(Day2, dryRun: true);

        Assert.True(dry.DryRun);
        Assert.Equal(RunOutcome.Success, dry.Outcome);
        var drySource = Assert.Single(dry.Sources);
        Assert.Equal(0, drySource.StagedExtras);
        Assert.Equal(0, drySource.StagedOverwrites);
        Assert.Equal(0, drySource.Summary!.FilesCopied);
        Assert.Equal(before, env.SnapshotDest());
    }

    [Fact]
    public async Task EndToEnd_ExcludeDirName_IsNotMirrored()
    {
        var env = new Env(".venv");
        env.WriteSource("keep.txt", "keep", OldWrite);
        env.WriteSource(Path.Combine(".venv", "x.txt"), "x", OldWrite);

        var report = await env.RunAsync(Day1, dryRun: false);

        Assert.Equal(RunOutcome.Success, report.Outcome);
        var source = Assert.Single(report.Sources);
        Assert.Equal(1, source.Summary!.FilesCopied);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(env.Mirror, "keep.txt")));
        Assert.False(Directory.Exists(Path.Combine(env.Mirror, ".venv")));
    }
}
