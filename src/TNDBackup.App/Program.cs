using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TNDBackup.App.Services;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Scheduling;
using TNDBackup.Headless;

namespace TNDBackup.App;

/// <summary>
/// 配布物の入口 (TNDBackup.exe)。XAML が生成する Main は使わない (DISABLE_XAML_GENERATED_MAIN)。
/// <list type="bullet">
/// <item><c>--run</c> / <c>--dry-run</c> (予約の実行など): XAML を起動せず HeadlessRun に渡し、その終了コードを返す
/// (0 成功 / 1 失敗あり / 2 実行せず)。</item>
/// <item><c>--unregister-task</c> (アンインストーラー): 予約を解除して 0。失敗してもアンインストールを止めない。</item>
/// <item><c>--unregister-notifications</c> (アンインストーラー): Task 11 で実装する。今は何もせず 0。</item>
/// <item>それ以外の引数: 使い方を出して 2。</item>
/// <item>引数なし: 画面を出す (2 つ目の起動は 1 つ目を前に出して 0 で終わる)。</item>
/// </list>
/// WinExe なので、エクスプローラーから起動したときはコンソールが無い (出力はどこにも出ない)。
/// コンソールから起動したときは標準出力を引き継ぐ。AttachConsole / AllocConsole はしない
/// (予約は画面を出さずに走らせる。結果はどのみちログに書かれる)。
/// </summary>
public static class Program
{
    private const string ExeName = "TNDBackup.exe";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--run") || args.Contains("--dry-run"))
        {
            return RunHeadless(args);
        }

        if (args.Contains("--unregister-task"))
        {
            return UnregisterTask();
        }

        if (args.Contains("--unregister-notifications"))
        {
            // Task 11 で通知の登録を消す処理を入れる。
            return 0;
        }

        if (args.Length > 0)
        {
            UseUtf8Console();
            Console.Out.WriteLine(HeadlessArguments.Usage(ExeName));
            return 2;
        }

        return RunWindow();
    }

    private static int RunHeadless(string[] args)
    {
        using var headlessLock = HeadlessLock.TryAcquire();
        UseUtf8Console();
        // Task 11 で observer を ToastObserver に差し替える。
        return HeadlessRun.RunAsync(args, Console.Out, observer: null).GetAwaiter().GetResult();
    }

    private static int UnregisterTask()
    {
        try
        {
            new ComTaskScheduler(new NullLogger()).Unregister();
        }
        catch (Exception ex)
        {
            // この時点ではログを持たない。解除できなくてもアンインストールを止めない (終了コードは 0 のまま)。
            Debug.WriteLine("[unregister-task] " + ex.Message);
        }

        return 0;
    }

    private static int RunWindow()
    {
        // 単独起動の錠は、この Main のスレッド (= UI スレッド。プロセスと同じだけ生きる) で取る。
        // 2 つ目は XAML もログも設定も触らずに、1 つ目に「前に出て」と頼んで終わる。
        var guard = SingleInstance.TryAcquire(out var alreadyRunning);
        if (alreadyRunning)
        {
            SingleInstance.RequestActivation();
            return 0;
        }

        if (guard is not null)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => guard.Release();
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(guard);
        });

        GC.KeepAlive(guard);
        return 0;
    }

    /// <summary>
    /// Windows のコンソールの既定は cp932。日本語と記号を化けさせないため UTF-8 にする。
    /// コンソールが無い起動では切り替えられないことがあるが、表示だけの問題なので続ける。
    /// </summary>
    private static void UseUtf8Console()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
        }
    }
}
