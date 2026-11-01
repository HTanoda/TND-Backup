using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TNDBackup.App.Services;
using TNDBackup.App.Services.Notifications;
using TNDBackup.Core;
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
/// <item><c>--unregister-notifications</c> (アンインストーラー): 通知の登録を消して 0 (<see cref="NotificationRegistration"/>)。
/// 失敗してもアンインストールを止めない。</item>
/// <item>引数なし、または Windows がトーストのクリックで付ける <c>----AppNotificationActivated:…</c> だけ: 画面を出す
/// (2 つ目の起動は 1 つ目を前に出して 0 で終わる)。</item>
/// <item>それ以外の引数: 使い方を出して 2。</item>
/// </list>
/// WinExe なのでコンソールを持たない。標準出力が見えるのは、起動側が出力をリダイレクトしたとき
/// (パイプ・ファイル) だけ。AttachConsole / AllocConsole はしない
/// (予約は画面を出さずに走らせる。結果はどのみちログに書かれる)。
/// </summary>
public static class Program
{
    private const string ExeName = "TNDBackup.exe";

    /// <summary>
    /// アプリが閉じているときにトーストがクリックされると、Windows は exe をこの頭の引数 (中身は通知の識別情報) で起動する。
    /// 使い方の誤りとして弾くと、クリックで画面が開かない。
    /// </summary>
    private const string NotificationActivatedPrefix = "----AppNotificationActivated:";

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
            return NotificationRegistration.UnregisterAll();
        }

        if (!args.All(a => a.StartsWith(NotificationActivatedPrefix, StringComparison.Ordinal)))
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

        // 観測者のログは実行中はためておき、HeadlessRun が日次ログを閉じてから同じ置き場へ写す (DeferredLogger の説明)。
        var deferred = new DeferredLogger();
        var observer = new ToastObserver(new ToastSender(), deferred);
        var exitCode = HeadlessRun.RunAsync(args, Console.Out, observer).GetAwaiter().GetResult();
        WriteDeferredLog(args, deferred);
        return exitCode;
    }

    /// <summary>
    /// 観測者がためた行を、HeadlessRun と同じデータの置き場のログへ書く。置き場は HeadlessRun と同じ規則で決める
    /// (<c>--data-root</c> があればそのフルパス、無ければ既定)。書けなくても終了コードは変えない。
    /// </summary>
    private static void WriteDeferredLog(string[] args, DeferredLogger deferred)
    {
        if (deferred.IsEmpty)
        {
            return;
        }

        var parsed = HeadlessArguments.Parse(args);
        if (parsed is null)
        {
            return;
        }

        try
        {
            var paths = parsed.DataRoot is null ? AppPaths.Default : new AppPaths(Path.GetFullPath(parsed.DataRoot));
            using var log = new DailyFileLogger(paths.LogDir);
            deferred.FlushTo(log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine("[toast-log] " + ex.Message);
        }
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
