using System.Diagnostics;
using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Robocopy;

/// <summary>
/// %SystemRoot%\System32\robocopy.exe を起動する。結果はログ (/UNILOG:) から読むので標準出力は読み捨てる
/// (読まずに放置するとパイプが詰まって robocopy が止まりうる)。
/// 起動直後に、閉じると中を終わらせる Job (KillOnCloseJob) に入れる。この exe が強制終了されると robocopy も終わる。
/// </summary>
public sealed class ProcessRobocopyRunner : IRobocopyRunner
{
    static readonly TimeSpan DefaultStopWait = TimeSpan.FromSeconds(5);

    readonly Action<Process> _kill;
    readonly TimeSpan _stopWait;
    readonly ILogger _log;
    readonly Func<ProcessStartInfo, Process?> _start;

    /// <summary>ログなしで起動する (計画 1 の公開シグネチャ)。</summary>
    public ProcessRobocopyRunner()
        : this(log: null)
    {
    }

    /// <param name="log">起動できなかった理由の書き出し先。null なら何も書かない。</param>
    public ProcessRobocopyRunner(ILogger? log)
        : this(p => p.Kill(entireProcessTree: true), DefaultStopWait, log, Process.Start)
    {
    }

    /// <param name="kill">取り消し時にプロセスを止める処理 (テストの差し込み口)。</param>
    /// <param name="stopWait">止めたあと終了を待つ時間と、標準出力の読み捨ての終わりを待つ時間。</param>
    internal ProcessRobocopyRunner(Action<Process> kill, TimeSpan stopWait)
        : this(kill, stopWait, null, Process.Start)
    {
    }

    /// <param name="start">プロセスを起動する処理 (テストの差し込み口)。</param>
    internal ProcessRobocopyRunner(Action<Process> kill, TimeSpan stopWait, ILogger? log, Func<ProcessStartInfo, Process?> start)
    {
        _kill = kill;
        _stopWait = stopWait;
        _log = log ?? new NullLogger();
        _start = start;
    }

    /// <exception cref="OperationCanceledException">取り消され、robocopy の終了を確かめた (または起動していない)。</exception>
    /// <exception cref="RobocopyStopFailedException">取り消されたが、robocopy の終了を確かめられなかった。</exception>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        // 取り消し済みなら起動しない (起動してから止めると、一覧や複製が途中まで進みうる)
        ct.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "robocopy.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        Process? p;
        try
        {
            p = _start(psi);
        }
        catch (Exception e)
        {
            // 起動できなかった (robocopy.exe が無い・開けない等)。呼び出し側は 16 を失敗として扱う。
            _log.Error("robocopy", "robocopy.exe を起動できませんでした。", e);
            return RobocopyExitCode.Fatal;
        }
        if (p is null)
        {
            _log.Error("robocopy", "robocopy.exe を起動できませんでした (プロセスが作られませんでした)。");
            return RobocopyExitCode.Fatal;
        }

        // TNDBackup.exe が強制終了されても robocopy が残らないよう、閉じると中を終わらせる Job に入れる。
        // ハンドルは robocopy の終了まで持つ。入れられなくても実行は止めない。
        var job = TryAssignJob(p);
        var jobHandedOff = false;
        try
        {
            using (p)
            {
                var drain = p.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
                try
                {
                    await p.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        await StopAsync(p, drain).ConfigureAwait(false);
                    }
                    catch (RobocopyStopFailedException)
                    {
                        // 終わったと確かめられないまま Job を閉じると、ここで robocopy を終わらせることになり
                        // (確かめていない停止)、「止められなかった」の案内と食い違う。終わるまで Job を持ち続ける。
                        jobHandedOff = KeepUntilExit(job, p.Id);
                        throw;
                    }
                    throw;
                }
                await drain.ConfigureAwait(false);
                return p.ExitCode;
            }
        }
        finally
        {
            if (!jobHandedOff)
                job?.Dispose();
        }
    }

    KillOnCloseJob? TryAssignJob(Process p)
    {
        try
        {
            return KillOnCloseJob.Assign(p);
        }
        catch (Exception e)
        {
            _log.Warn("robocopy", $"robocopy を Job に入れられませんでした (強制終了時に残ることがあります): {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// 止められなかった robocopy が終わるまで Job を持ち続け、終わったら閉じる (この exe が先に終われば OS が閉じ、robocopy も終わる)。
    /// 受け渡せたら true。job が無い・プロセスが既に無いときは false (呼び出し側がすぐ閉じる)。
    /// </summary>
    static bool KeepUntilExit(KillOnCloseJob? job, int pid)
    {
        if (job is null)
            return false;
        Process watcher;
        try
        {
            watcher = Process.GetProcessById(pid);
        }
        catch (Exception)
        {
            return false;   // もう終わっている
        }
        _ = watcher.WaitForExitAsync(CancellationToken.None).ContinueWith(_ =>
        {
            job.Dispose();
            watcher.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return true;
    }

    /// <summary>
    /// robocopy を止め、終了を確かめる。止める処理の例外はすべて握ったうえで必ず終了を待つ。
    /// 待ち時間内に終わらなければ RobocopyStopFailedException (止める処理の例外を Inner に)。
    /// 終わったら標準出力の読み捨てを待つが、待ち時間で打ち切る。
    /// </summary>
    async Task StopAsync(Process p, Task drain)
    {
        Exception? killError = null;
        try
        {
            _kill(p);
        }
        catch (Exception e)
        {
            killError = e;
        }

        if (!p.WaitForExit(_stopWait))
            throw new RobocopyStopFailedException($"robocopy (PID {p.Id}) を止められませんでした。", killError);

        // 読み捨ての例外 (パイプが閉じられた等) は観測だけして捨てる
        _ = drain.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        await Task.WhenAny(drain, Task.Delay(_stopWait)).ConfigureAwait(false);
    }
}
