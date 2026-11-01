using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using TNDBackup.App.Services;
using TNDBackup.App.ViewModels;
using TNDBackup.App.Views;
using TNDBackup.Core.Scheduling;
using Windows.Graphics;
using WinRT.Interop;

namespace TNDBackup.App;

/// <summary>
/// アプリのメインウインドウ。Mica 背景、拡張タイトルバー、左のナビゲーション (状態 / 設定 / 復元) を持つ
/// (構成は TND Shuttle の MainWindow と同じ)。
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int DefaultWidth = 1040;
    private const int DefaultHeight = 720;
    private const int MinimumWidth = 900;
    private const int MinimumHeight = 600;

    /// <summary>
    /// ウインドウが閉じ切ったあとは真。<see cref="RootGrid"/> はアンロード中にもテーマが変わることがあり、
    /// その時点では AppWindow やそのタイトルバーがすでに破棄されていることがある。
    /// </summary>
    private bool _closed;

    public MainWindow(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        InitializeComponent();

        // 設定画面と初回の案内が共有する中身 (ページを行き来しても概算サイズや予約の状態を保つ)。
        SettingsViewModel = new SettingsViewModel(
            services, new UiHost(this, services.Theme, services.Log), new ComTaskScheduler(services.Log));

        Title = Strings.Get("Main_WindowTitle");
        SystemBackdrop = new MicaBackdrop();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var handle = WindowNative.GetWindowHandle(this);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
            TitleBarIcon.Source = new BitmapImage(new Uri(iconPath));
        }

        WindowSizeLimits.SetMinimumSize(handle, MinimumWidth, MinimumHeight);
        AppWindow.Resize(new SizeInt32(
            WindowSizeLimits.Scale(handle, DefaultWidth),
            WindowSizeLimits.Scale(handle, DefaultHeight)));
        CenterOnScreen();

        // 配色: settings.json の theme を RootGrid に写す (system は OS の設定に追従)。
        // キャプション ボタンは実際に効いている配色 (ActualTheme) から塗り直す。生きた木に乗る前の変化を
        // 取りこぼしたときのために、Loaded でもう一度塗る (同じ値を入れ直すだけで副作用はない)。
        services.Theme.Attach(RootGrid);
        RootGrid.ActualThemeChanged += OnRootActualThemeChanged;
        RootGrid.Loaded += (_, _) => ApplyCaptionButtonColors();
        ApplyCaptionButtonColors();
        Closed += OnClosed;

        // 最初のページ。Task 13 で services.IsFirstRun なら FirstRunPage を先に出す。
        ContentFrame.Navigate(typeof(StatusPage), null, new SuppressNavigationTransitionInfo());
    }

    /// <summary>設定画面と初回の案内が共有する中身。</summary>
    internal SettingsViewModel SettingsViewModel { get; }

    /// <summary>ウインドウの内容が描かれてから 1 回だけ action を呼ぶ (ダイアログは内容が描かれてから出せる)。</summary>
    internal void WhenContentLoaded(Action action)
    {
        if (RootGrid.IsLoaded)
        {
            action();
            return;
        }

        RoutedEventHandler? onLoaded = null;
        onLoaded = (_, _) =>
        {
            RootGrid.Loaded -= onLoaded;
            action();
        };
        RootGrid.Loaded += onLoaded;
    }

    /// <summary>状態画面に移る (すでに状態画面なら何もしない)。左のナビの選択は OnFrameNavigated が合わせる。</summary>
    internal void ShowStatusPage()
    {
        if (ContentFrame.CurrentSourcePageType != typeof(StatusPage))
        {
            ContentFrame.Navigate(typeof(StatusPage), null, PageTransition());
        }
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args) => ApplyCaptionButtonColors();

    private void ApplyCaptionButtonColors()
    {
        if (_closed)
        {
            return;
        }

        ThemeService.ApplyCaptionButtonColors(AppWindow, RootGrid.ActualTheme);
    }

    /// <summary>閉じ切ったあとは、アンロード中のテーマ変化で破棄済みのタイトルバーを触りに行かせない。</summary>
    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        RootGrid.ActualThemeChanged -= OnRootActualThemeChanged;
    }

    private void CenterOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (area is null)
        {
            return;
        }

        AppWindow.Move(new PointInt32(
            area.WorkArea.X + ((area.WorkArea.Width - AppWindow.Size.Width) / 2),
            area.WorkArea.Y + ((area.WorkArea.Height - AppWindow.Size.Height) / 2)));
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item)
        {
            return;
        }

        var target = PageTypeFor(item.Tag as string);
        if (target is not null && ContentFrame.CurrentSourcePageType != target)
        {
            ContentFrame.Navigate(target, ParameterFor(target), PageTransition());
        }
    }

    /// <summary>ページに渡す中身 (設定画面だけが共有の ViewModel を受け取る)。</summary>
    private object? ParameterFor(Type page) => page == typeof(SettingsPage) ? SettingsViewModel : null;

    /// <summary>
    /// ページの切り替えの動き。Windows の「アニメーション効果」が切ってあれば動かさずに切り替える
    /// (動きを減らすはアプリ側の設定を持たず OS に従う)。
    /// </summary>
    private static NavigationTransitionInfo PageTransition() =>
        new Windows.UI.ViewManagement.UISettings().AnimationsEnabled
            ? new EntranceNavigationTransitionInfo()
            : new SuppressNavigationTransitionInfo();

    private void OnFrameNavigated(object sender, NavigationEventArgs e)
    {
        // 状態 / 設定 / 復元はタブと同じ扱いで、行き来しても戻る履歴を作らない。
        ContentFrame.BackStack.Clear();

        NavigationViewItem? item = e.SourcePageType == typeof(StatusPage) ? StatusItem
            : e.SourcePageType == typeof(SettingsPage) ? SettingsItem
            : e.SourcePageType == typeof(RestorePage) ? RestoreItem
            : null;

        if (item is not null && !ReferenceEquals(Nav.SelectedItem, item))
        {
            Nav.SelectedItem = item;
        }
    }

    private static Type? PageTypeFor(string? tag) => tag switch
    {
        "status" => typeof(StatusPage),
        "settings" => typeof(SettingsPage),
        "restore" => typeof(RestorePage),
        _ => null,
    };
}
