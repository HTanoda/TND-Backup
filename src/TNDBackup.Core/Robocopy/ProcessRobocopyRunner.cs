using System.Diagnostics;

namespace TNDBackup.Core.Robocopy;

/// <summary>
/// %SystemRoot%\System32\robocopy.exe を起動する。結果はログ (/UNILOG:) から読むので標準出力は読み捨てる
/// (読まずに放置するとパイプが詰まって robocopy が止まりうる)。
/// </summary>
public sealed class ProcessRobocopyRunner : IRobocopyRunner
{
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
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
                // 取り消しの例外を失わないよう、後始末の失敗はここで握る。
                try
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit();
                }
                catch (InvalidOperationException) { } // 既に終わっていた
                catch (System.ComponentModel.Win32Exception) { } // 終わらせられなかった (終了中など)
                try { await drain.ConfigureAwait(false); } catch (IOException) { } catch (ObjectDisposedException) { }
                throw;
            }
            await drain.ConfigureAwait(false);
            return p.ExitCode;
        }
    }
}
