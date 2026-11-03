using System.ComponentModel;
using System.Diagnostics;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

/// <summary>実 robocopy を起動する。止める処理だけを差し込み口で入れ替える。</summary>
public class ProcessRobocopyRunnerTests
{
    [Fact]
    public async Task PreCancelledToken_Throws_WithoutStartingRobocopy()
    {
        var dir = TestDir.New();
        var src = Path.Combine(dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        var log = Path.Combine(dir, "r.log");
        int kills = 0;
        var runner = new ProcessRobocopyRunner(_ => kills++, TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runner.RunAsync(new[] { src, Path.Combine(dir, "dst"), "/L", "/UNILOG:" + log }, cts.Token));

        Assert.Equal(0, kills);           // 起動していないので止める処理も呼ばれない
        Assert.False(File.Exists(log));   // robocopy は走っていない
    }

    [Fact]
    public async Task Cancel_KillThrowsButProcessExited_RethrowsCancellation()
    {
        using var busy = BusyRobocopy();
        int pid = 0;
        var runner = new ProcessRobocopyRunner(p =>
        {
            pid = p.Id;
            p.Kill(entireProcessTree: true);
            throw new Win32Exception(5, "注入: Kill が投げた");
        }, TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        var ex = await Record.ExceptionAsync(() => runner.RunAsync(busy.Args, cts.Token).WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.NotEqual(0, pid); // 取り消しの経路で止める処理が呼ばれた
        Assert.True(HasExited(pid));
    }

    [Fact]
    public async Task Cancel_KillThrowsAndProcessStillRunning_ThrowsStopFailed()
    {
        using var busy = BusyRobocopy();
        int pid = 0;
        var runner = new ProcessRobocopyRunner(p =>
        {
            pid = p.Id;
            throw new Win32Exception(5, "注入: Kill が投げた");
        }, TimeSpan.FromMilliseconds(300));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            var sw = Stopwatch.StartNew();
            var ex = await Record.ExceptionAsync(() => runner.RunAsync(busy.Args, cts.Token).WaitAsync(TimeSpan.FromSeconds(30)));

            var stop = Assert.IsType<RobocopyStopFailedException>(ex);
            Assert.IsType<Win32Exception>(stop.InnerException);
            Assert.False(HasExited(pid)); // 本当にまだ動いている (止めたとは言わない)
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"読み捨ての待ちで止まった: {sw.Elapsed}");
        }
        finally
        {
            if (pid != 0 && !HasExited(pid))
                Process.GetProcessById(pid).Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public async Task RunAsync_StartThrows_LogsReason_AndReturnsFatal()
    {
        var log = new RecordingLogger();
        var r = new ProcessRobocopyRunner(p => p.Kill(true), TimeSpan.FromSeconds(1), log,
                                          _ => throw new Win32Exception(2, "見つかりません"));
        Assert.Equal(16, await r.RunAsync([@"C:\a", @"C:\b", "/L"], CancellationToken.None));
        Assert.Contains(log.Entries, e => e.Level == "ERROR" && e.Module == "robocopy" && e.Exception is Win32Exception);
    }

    [Fact]
    public async Task RunAsync_StartReturnsNull_LogsReason_AndReturnsFatal()
    {
        var log = new RecordingLogger();
        var r = new ProcessRobocopyRunner(p => p.Kill(true), TimeSpan.FromSeconds(1), log, _ => null);
        Assert.Equal(16, await r.RunAsync([@"C:\a", @"C:\b", "/L"], CancellationToken.None));
        Assert.Contains(log.Entries, e => e.Level == "ERROR" && e.Module == "robocopy" && e.Exception is null);
    }

    [Fact]
    public async Task RunAsync_ProcessAlreadyExitedBeforeJob_DoesNotWarn()
    {
        // 起動の差し込み口で、すぐ終わるプロセスを終わってから返す (Job に入れる時点で既に終わっている)
        var log = new RecordingLogger();
        var r = new ProcessRobocopyRunner(p => p.Kill(true), TimeSpan.FromSeconds(1), log, _ =>
        {
            var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            p.WaitForExit();
            return p;
        });

        Assert.Equal(0, await r.RunAsync([@"C:\a", @"C:\b", "/L"], CancellationToken.None));

        Assert.DoesNotContain(log.Entries, e => e.Level == "WARN");
    }

    [Fact]
    public async Task RunAsync_JobAssignFails_WarnsOnlyOncePerRunner()
    {
        // プロセスに結び付いていない Process を返すと、Job への割り当て (process.Handle) が失敗し、
        // 終わったかどうかも確かめられない (= 警告する側)。その後の標準出力の読み捨てで RunAsync 自体は投げる。
        var log = new RecordingLogger();
        var r = new ProcessRobocopyRunner(p => p.Kill(true), TimeSpan.FromSeconds(1), log, _ => new Process());

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<InvalidOperationException>(() => r.RunAsync([@"C:\a", @"C:\b", "/L"], CancellationToken.None));

        var warns = log.Entries.Where(e => e.Level == "WARN").ToList();
        Assert.Single(warns);
        Assert.Equal("robocopy", warns[0].Module);
        Assert.Contains("Job に入れられませんでした", warns[0].Message);
    }

    static bool HasExited(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException)
        {
            return true; // もう居ない
        }
    }

    /// <summary>
    /// 元のファイルを FileShare.None で開いたまま robocopy にコピーさせる。共有違反 (32) で 1 秒ごとに再試行し続けるので、
    /// 取り消すまで終わらない。
    /// </summary>
    static BusyJob BusyRobocopy()
    {
        var dir = TestDir.New();
        var src = Path.Combine(dir, "src");
        Directory.CreateDirectory(src);
        var file = Path.Combine(src, "locked.txt");
        File.WriteAllText(file, "x");
        var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return new BusyJob(hold, new[] { src, Path.Combine(dir, "dst"), "locked.txt", "/R:1000", "/W:1", "/UNILOG:" + Path.Combine(dir, "busy.log") });
    }

    sealed record BusyJob(FileStream Hold, string[] Args) : IDisposable
    {
        public void Dispose() => Hold.Dispose();
    }
}
