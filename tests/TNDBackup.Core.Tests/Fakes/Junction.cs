using System.Diagnostics;

namespace TNDBackup.Core.Tests.Fakes;

/// <summary>テスト用のジャンクション (mklink /J。管理者権限は要らない)。</summary>
public static class Junction
{
    public static void Create(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "/c", "mklink", "/J", link, target })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || (File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
            throw new InvalidOperationException($"ジャンクションを作れませんでした (exit {p.ExitCode}): {link} -> {target}");
    }

    /// <summary>ジャンクション自体だけを消す (リンク先には触れない)。</summary>
    public static void Remove(string link) => Directory.Delete(link);
}
