using System.Text;
using TNDBackup.Headless;

namespace TNDBackup.Cli;

/// <summary>
/// TNDBackup.Cli.exe [--run [--force] [--override-guard] | --dry-run] [--data-root &lt;dir&gt;]。開発用の入口 (配布物には入れない)。
/// 終了コードは RunReport.ExitCode (0 成功 / 1 失敗あり / 2 実行せず)。中身は TNDBackup.Headless の HeadlessRun。
/// </summary>
public static class Program
{
    public static Task<int> Main(string[] args)
    {
        // Windows のコンソールの既定は cp932。日本語と記号を化けさせないため、最初に UTF-8 にする。
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // コンソールが割り当てられていない起動 (出力の切り替えだけの環境など)。表示だけの問題なので続ける。
        }
        return HeadlessRun.RunAsync(args, Console.Out);
    }
}
