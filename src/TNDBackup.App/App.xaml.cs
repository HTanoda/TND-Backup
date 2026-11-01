using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.App.Services;

namespace TNDBackup.App;

/// <summary>
/// 画面を出す起動のアプリ本体。<see cref="Program.Main"/> が単独起動の錠を取ってから作る。
/// <see cref="AppServices"/> を組み立ててから MainWindow を出す。
/// 未処理例外はログに残し、利用者には日本語の 1 行とログの場所だけを見せて終了コード 1 で終わる。
/// </summary>
public partial class App : Application
{
    private const string Module = "app";

    /// <summary>単独起動の見張り。名前付きの錠を作れない環境では null。</summary>
    private readonly SingleInstance? _singleInstance;

    private int _fatalReported;

    internal App(SingleInstance? singleInstance)
    {
        _singleInstance = singleInstance;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppServices services;
        try
        {
            services = AppServices.Create();
        }
        catch (Exception ex)
        {
            // データの置き場かログを作れない。ログに書けないので、理由の文は出さずに案内だけ出す。
            Debug.WriteLine("[startup] " + ex);
            ShowMessage(string.Format(CultureInfo.CurrentCulture, Strings.Get("App_StartFailed"),
                Core.AppPaths.Default.DataRoot));
            Environment.Exit(1);
            return;
        }

        InstallFatalHandlers(services);

        var window = new MainWindow(services);
        window.Closed += (_, _) =>
        {
            _singleInstance?.StopListening();
            services.Log.Info(Module, "ウインドウを閉じました。");
            services.Dispose();
        };

        // 2 つ目の起動からの「前に出して」を待ち受ける。閉じたら受け付けをやめる。
        _singleInstance?.StartListening(window.DispatcherQueue, () => BringWindowToForeground(services, window));

        window.Activate();

        if (services.SettingsOutcome == SettingsLoadOutcome.Corrupt)
        {
            window.WhenContentLoaded(() => _ = ShowSettingsCorruptAsync(services, window));
        }
    }

    /// <summary>「前に出して」と頼まれたときの受け口 (UI スレッド)。最小化されていれば戻して前面に出す。ほかには何もしない。</summary>
    private static void BringWindowToForeground(AppServices services, Window window)
    {
        services.Log.Info(Module, "別の起動要求を受け取りました。ウインドウを前面に出します。");
        try
        {
            SingleInstance.BringToForeground(window);
        }
        catch (Exception ex)
        {
            services.Log.Warn(Module, "ウインドウを前面に出せませんでした: " + ex.Message);
        }
    }

    /// <summary>
    /// 設定ファイルが壊れていたことを 1 回だけ知らせる。既定の設定で続けていて、ファイルは書き換えていない。
    /// 「設定ファイルを開く」はメモ帳で開くだけ (関連付けの無い .json で「開き方」を尋ねさせない)。
    /// </summary>
    private static async Task ShowSettingsCorruptAsync(AppServices services, MainWindow window)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                RequestedTheme = services.Theme.Theme,
                Title = Strings.Get("Startup_SettingsCorruptTitle"),
                Content = Strings.Get("Startup_SettingsCorruptMessage"),
                PrimaryButtonText = Strings.Get("Startup_SettingsCorruptOpen"),
                CloseButtonText = Strings.Get("Startup_SettingsCorruptClose"),
                DefaultButton = ContentDialogButton.Close,
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                Process.Start(new ProcessStartInfo("notepad.exe")
                {
                    ArgumentList = { services.Paths.SettingsPath },
                    UseShellExecute = false,
                });
            }
        }
        catch (Exception ex)
        {
            services.Log.Warn(Module, "設定ファイルの案内を表示できませんでした: " + ex.Message);
        }
    }

    private void InstallFatalHandlers(AppServices services)
    {
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            ReportFatal(services, e.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportFatal(services, e.ExceptionObject as Exception);

        // 誰も待っていない Task の失敗は、既に誰も結果を必要としていない。記録だけしてアプリは落とさない。
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            try
            {
                services.Log.Warn(Module, "待たれていない処理が失敗しました: " + e.Exception.GetBaseException().Message);
            }
            catch (Exception)
            {
                // 記録できなくても落とさない。
            }
        };
    }

    /// <summary>どこにも捕まえられなかった例外。詳細はログにだけ書き、利用者には 1 行とログの場所を見せて 1 で終わる。</summary>
    private void ReportFatal(AppServices services, Exception? ex)
    {
        if (Interlocked.Exchange(ref _fatalReported, 1) != 0)
        {
            return;
        }

        try
        {
            services.Log.Error(Module, "予期しないエラーで終了します。", ex);
        }
        catch (Exception)
        {
            // ログが閉じていても、案内と終了は続ける。
        }

        ShowMessage(string.Format(CultureInfo.CurrentCulture, Strings.Get("App_Fatal"), services.Paths.LogDir));
        Environment.Exit(1);
    }

    private static void ShowMessage(string text)
    {
        try
        {
            MessageBoxW(IntPtr.Zero, text, Strings.Get("App_ErrorCaption"), MbOk | MbIconError);
        }
        catch (Exception)
        {
            // 案内を出せない環境。終了だけは続ける。
        }
    }

    private const uint MbOk = 0x0;
    private const uint MbIconError = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
