using System.Diagnostics;

namespace TNDBackup.Core.Robocopy;

/// <summary>
/// %SystemRoot%\System32\robocopy.exe を起動する。結果はログ (/UNILOG:) から読むので標準出力は読み捨てる
/// (読まずに放置するとパイプが詰まって robocopy が止まりうる)。
/// </summary>
public sealed class ProcessRobocopyRunner : IRobocopyRunner
{
    static readonly TimeSpan DefaultStopWait = TimeSpan.FromSeconds(5);

    readonly Action<Process> _kill;
    readonly TimeSpan _stopWait;

    public ProcessRobocopyRunner()
        : this(p => p.Kill(entireProcessTree: true), DefaultStopWait)
    {
    }

    /// <param name="kill">取り消し時にプロセスを止める処理 (テストの差し込み口)。</param>
    /// <param name="stopWait">止めたあと終了を待つ時間と、標準出力の読み捨ての終わりを待つ時間。</param>
    internal ProcessRobocopyRunner(Action<Process> kill, TimeSpan stopWait)
    {
        _kill = kill;
        _stopWait = stopWait;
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
            p = Process.Start(psi);
        }
        catch (Exception)
        {
            // 起動できなかった (robocopy.exe が無い・開けない等)。呼び出し側は 16 を失敗として扱う。
            return RobocopyExitCode.Fatal;
        }
        if (p is null)
            return RobocopyExitCode.Fatal;

        using (p)
        {
            var drain = p.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            try
            {
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await StopAsync(p, drain).ConfigureAwait(false); // 止められなければ RobocopyStopFailedException
                throw;
            }
            await drain.ConfigureAwait(false);
            return p.ExitCode;
        }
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
