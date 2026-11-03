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
/// <item>引数なし、または Windows がトーストのクリックで付ける <c>----AppNotificationActivated:…</c> (と COM の
/// <c>-Embedding</c>) だけ (<see cref="HeadlessArguments.IsNotificationLaunch"/>): 画面を出す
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

    /// <summary>2 つ目の起動が、閉じかけの 1 つ目の終わりを待つ上限。</summary>
    private static readonly TimeSpan SecondInstanceWait = TimeSpan.FromSeconds(3);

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
            using var log = CreateUninstallLog();
            return NotificationRegistration.UnregisterAll(log);
        }

        // アプリが閉じているときにトーストがクリックされると、Windows は exe を通知の引数 (と COM の -Embedding) で起動する。
        // 使い方の誤りとして弾くと、クリックで画面が開かない。
        if (args.Length > 0 && !HeadlessArguments.IsNotificationLaunch(args))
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

        // 観測者 (トースト) は HeadlessRun と同じデータの置き場のログに書く。DailyFileLogger は 1 行ごとに開いて閉じるので、
        // HeadlessRun のロガーと同時に生きていても同じファイルへ順に書ける。
        using var observerLog = CreateObserverLog(args);
        var observer = new ToastObserver(new ToastSender(), (ILogger?)observerLog ?? new NullLogger());
        return HeadlessRun.RunAsync(args, Console.Out, observer).GetAwaiter().GetResult();
    }

    /// <summary>
    /// 観測者のロガー。置き場は HeadlessRun と同じ規則で決める (<c>--data-root</c> があればそのフルパス、無ければ既定)。
    /// 引数を読めない・置き場を作れないときは null (HeadlessRun が使い方か置き場の失敗を案内し、観測者は呼ばれない)。
    /// </summary>
    private static DailyFileLogger? CreateObserverLog(string[] args)
    {
        var parsed = HeadlessArguments.Parse(args);
        if (parsed is null)
        {
            return null;
        }

        try
        {
            var paths = parsed.DataRoot is null ? AppPaths.Default : new AppPaths(Path.GetFullPath(parsed.DataRoot));
            return new DailyFileLogger(paths.LogDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine("[toast-log] " + ex.Message);
            return null;
        }
    }

    private static int UnregisterTask()
    {
        using var log = CreateUninstallLog();
        try
        {
            new ComTaskScheduler((ILogger?)log ?? new NullLogger()).Unregister();
        }
        catch (Exception ex)
        {
            // 解除できなくてもアンインストールを止めない (終了コードは 0 のまま)。理由はログに残す (README の案内)。
            Debug.WriteLine("[unregister-task] " + ex.Message);
            log?.TryError(UninstallModule,
                $"予約「{TaskXml.TaskNameFor(Environment.UserName)}」を解除できませんでした。タスク スケジューラに残っていたら手で削除してください。", ex);
        }

        return 0;
    }

    private const string UninstallModule = "uninstall";

    /// <summary>
    /// アンインストーラーから呼ばれる解除 (<c>--unregister-task</c> / <c>--unregister-notifications</c>) のログ。
    /// 既定のデータの置き場のログに書く (アンインストールでも置き場は消さない)。作れなければ null (Debug 出力だけ)。
    /// 置き場がまだ無い (一度も起動していない) ときは作らずに null を返す。ロガーはログのフォルダーを作るので、
    /// アンインストールのあとに置き場が新しく残ってしまう。置き場はこのアプリが持つローカルのフォルダーなので、在るかの判定でよい。
    /// </summary>
    private static DailyFileLogger? CreateUninstallLog()
    {
        try
        {
            var paths = AppPaths.Default;
            if (!Directory.Exists(paths.DataRoot))
            {
                Debug.WriteLine("[uninstall-log] データの置き場が無いのでログを書きません: " + paths.DataRoot);
                return null;
            }

            return new DailyFileLogger(paths.LogDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine("[uninstall-log] " + ex.Message);
            return null;
        }
    }

    private static int RunWindow()
    {
        // 単独起動の錠は、この Main のスレッド (= UI スレッド。プロセスと同じだけ生きる) で取る。
        // 2 つ目は XAML もログも設定も触らずに、1 つ目に「前に出て」と頼んで終わる。
        var guard = SingleInstance.TryAcquire(out var alreadyRunning, out var waiter);
        if (alreadyRunning)
        {
            SingleInstance.RequestActivation();

            // 1 つ目が閉じかけ (ウインドウは閉じたがプロセスはまだ) だと、頼んでも何も開かない。錠を持ったまま少しだけ待ち、
            // 1 つ目が終わって錠が取れたら、こちらが 1 つ目として画面を出す。取れなければ 2 つ目として終わる (1 つ目が前に出ている)。
            guard = waiter?.WaitForTurn(SecondInstanceWait);
            if (guard is null)
            {
                return 0;
            }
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
