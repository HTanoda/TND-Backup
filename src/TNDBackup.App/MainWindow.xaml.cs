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
using TNDBackup.Headless;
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

    /// <summary>
    /// 閉じるのを拒否した (robocopy を止められなかった・閉じる前の保存に失敗した)。拒否側が立て、閉じるボタンが押されるたびに
    /// (<see cref="OnAppWindowClosing"/> の先頭で) 下ろす。立っている間は、ほかの待ちが終わっても <see cref="CloseWhenIdle"/> は閉じない
    /// (「閉じずに残しました」の案内を出したまま、別の待ちの終わりで閉じてしまわないため)。
    /// </summary>
    private bool _closeVetoed;

    /// <summary>
    /// 設定の保存・予約の操作の待ちが上限 (10 秒) で時間切れになった。以後の <see cref="DeferCloseWhileBusy"/> は設定の待ちを見ない
    /// (見ると、終わらない操作のために待ちを始め直して永久に閉じないため)。実行・復元・整理の削除の待ちはこれまでどおり見る。
    /// 閉じるボタンが押されるたびに (<see cref="OnAppWindowClosing"/> の先頭で) <see cref="_closeVetoed"/> と一緒に下ろす。
    /// </summary>
    private bool _forceClose;

    /// <summary>閉じると判断してアプリ自身が <see cref="Window.Close"/> を呼んだ (その後の閉じる通知では待ちを見直さない)。</summary>
    private bool _closingByApp;

    public MainWindow(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        InitializeComponent();

        // 設定画面と初回の案内が共有する中身 (ページを行き来しても概算サイズや予約の状態を保つ)。
        var ui = new UiHost(this, services.Theme, services.Log);
        var scheduler = new ComTaskScheduler(services.Log);
        SettingsViewModel = new SettingsViewModel(services, ui, scheduler);

        // 状態画面と初回の案内のお試し実行が共有する中身 (ページを行き来しても実行と結果を保つ)。
        StatusViewModel = new StatusViewModel(services, SettingsViewModel, ui, scheduler,
            openSettings: () => Navigate(typeof(SettingsPage)),
            openStatus: ShowStatusPage);

        // 復元の画面の中身 (ページを行き来しても一覧と実行中の復元を保つ)。
        RestoreViewModel = new RestoreViewModel(services, SettingsViewModel, ui);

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

        // 最小の大きさと初めの大きさは、表示モニターの作業領域 (DPI 倍のあと) を上限にする (高 DPI の小さい画面で下が外に出ないため)。
        // 最小の大きさは WM_GETMINMAXINFO のたびに今のモニターで計算し直し、DPI が変わったときも作業領域に収め直す。
        WindowSizeLimits.SetMinimumSize(handle, MinimumWidth, MinimumHeight);
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)?.WorkArea;
        var (width, height) = StatusPageRules.FitWindowSize(DefaultWidth, DefaultHeight, WindowSizeLimits.ScaleFactor(handle),
            work?.Width ?? 0, work?.Height ?? 0);
        AppWindow.Resize(new SizeInt32(width, height));
        CenterOnScreen();

        // 配色: settings.json の theme を RootGrid に写す (system は OS の設定に追従)。
        // キャプション ボタンは実際に効いている配色 (ActualTheme) から塗り直す。生きた木に乗る前の変化を
        // 取りこぼしたときのために、Loaded でもう一度塗る (同じ値を入れ直すだけで副作用はない)。
        services.Theme.Attach(RootGrid);
        RootGrid.ActualThemeChanged += OnRootActualThemeChanged;
        RootGrid.Loaded += (_, _) => ApplyCaptionButtonColors();
        ApplyCaptionButtonColors();
        Closed += OnClosed;
        Activated += OnActivated;
        AppWindow.Closing += OnAppWindowClosing;

        // 最初のページ。settings.json が「無い」と言われた起動 (初回) だけ案内を出す。settings.json ができたら次の起動からは状態画面。
        var first = services.IsFirstRun ? typeof(FirstRunPage) : typeof(StatusPage);
        ContentFrame.Navigate(first, ParameterFor(first), new SuppressNavigationTransitionInfo());
    }

    /// <summary>設定画面と初回の案内が共有する中身。</summary>
    internal SettingsViewModel SettingsViewModel { get; }

    /// <summary>状態画面と初回の案内が共有する中身。</summary>
    internal StatusViewModel StatusViewModel { get; }

    /// <summary>復元の画面の中身。</summary>
    internal RestoreViewModel RestoreViewModel { get; }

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
    internal void ShowStatusPage() => Navigate(typeof(StatusPage));

    /// <summary>page に移る (すでにそのページなら何もしない)。</summary>
    private void Navigate(Type page)
    {
        if (_closed || ContentFrame.CurrentSourcePageType == page)
        {
            return;
        }

        ContentFrame.Navigate(page, ParameterFor(page), PageTransition());
    }

    /// <summary>ウインドウが前面に来たら、状態ファイルを読み直す (予約の実行が終わっていれば画面が変わる)。</summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (!_closed && args.WindowActivationState != WindowActivationState.Deactivated)
        {
            StatusViewModel.OnWindowActivated();
        }
    }

    /// <summary>
    /// 閉じるボタン。実行中・復元中なら閉じずに取り消しを出し、robocopy が止まって実行が終わってから
    /// (復元は項目の境目で止まってから) 閉じる (robocopy やコピーの途中でアプリを終わらせない)。
    /// </summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // アプリ自身の Close() (CloseWhenIdle) は判断済み: ここで印を下ろして待ちを始め直さない
        // (Close() がこの通知を出すかに頼らない。出すなら、時間切れの印を下ろしたせいで同じ待ちを繰り返し閉じなくなる)。
        if (_closingByApp)
        {
            return;
        }

        // 利用者がもう一度閉じるを押した: 前の拒否と時間切れの印は下ろす (案内を見たうえでの閉じる)。
        // 時間切れの印は、その閉じる要求の中だけで効かせる。残すと、後で設定を変えた直後の閉じるが保存の待ちを見ずに閉じ、
        // 変更が案内なしに失われる (停止失敗の拒否の後に設定の待ちが時間切れになった場合)。
        _closeVetoed = false;
        _forceClose = false;
        if (!_closed && DeferCloseWhileBusy())
        {
            args.Cancel = true;
        }
    }

    /// <summary>
    /// 実行・整理の削除・復元・設定の保存 (と予約の操作) のどれかが進んでいれば、取り消しを出す (保存は待つだけ)。終わったら
    /// <see cref="CloseWhenIdle"/> を呼ばせる (待たせたら true)。全部に頼む (| で短絡させない): 待っている間に始まったほかのものも、
    /// 終わってから閉じる。保存に失敗したとき・robocopy を止められなかったときは閉じずに拒否する (<see cref="_closeVetoed"/>。
    /// 案内を見せる。もう一度閉じれば閉じる)。設定の待ちが時間切れになった後は、設定の待ちを見ない (<see cref="_forceClose"/>)。
    /// </summary>
    private bool DeferCloseWhileBusy()
        => StatusViewModel.DeferCloseWhileRunning(CloseWhenIdle, VetoClose)
           | RestoreViewModel.DeferCloseWhileBusy(CloseWhenIdle)
           | (!_forceClose && SettingsViewModel.DeferCloseWhilePending(CloseWhenIdle, ShowSettingsAfterSaveFailure, ForceCloseAfterTimeout));

    /// <summary>閉じるのを拒否する (robocopy を止められなかった)。次に閉じるが押されるまで、ほかの待ちの終わりでも閉じない。</summary>
    private void VetoClose() => _closeVetoed = true;

    /// <summary>設定の保存・予約の操作の待ちが時間切れになった。以後は設定の待ちを見ずに閉じる。</summary>
    private void ForceCloseAfterTimeout() => _forceClose = true;

    /// <summary>閉じる前の保存に失敗した: 閉じるのを拒否し、各欄の案内が見える設定の画面に移す。</summary>
    private void ShowSettingsAfterSaveFailure()
    {
        _closeVetoed = true;
        if (!_closed)
        {
            Navigate(typeof(SettingsPage));
        }
    }

    /// <summary>取り消しが終わったあと。もう一方がまだ進んでいれば、それが終わるのを待つ。拒否されていれば閉じない。</summary>
    private void CloseWhenIdle()
    {
        if (!_closed && !_closeVetoed && !DeferCloseWhileBusy())
        {
            _closingByApp = true;
            Close();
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
        Activated -= OnActivated;
        AppWindow.Closing -= OnAppWindowClosing;

        // 状態ファイルの見張り・時計・保存先の確認を止める (ログを閉じる前に。App の Closed がこの後でログを閉じる)。
        StatusViewModel.Dispose();
        RestoreViewModel.Dispose();
    }

    private void CenterOnScreen()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (area is null)
        {
            return;
        }

        // 作業領域より大きくても、左上を作業領域の外 (負の側) に出さない (タイトルバーをつかめなくなるため)。
        var (x, y) = StatusPageRules.CenterInWorkArea(area.WorkArea.X, area.WorkArea.Y, area.WorkArea.Width, area.WorkArea.Height,
            AppWindow.Size.Width, AppWindow.Size.Height);
        AppWindow.Move(new PointInt32(x, y));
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

    /// <summary>ページに渡す中身 (設定画面は設定の、状態画面と初回の案内は状態の、復元の画面は復元の、共有の ViewModel を受け取る)。</summary>
    private object? ParameterFor(Type page)
        => page == typeof(SettingsPage) ? SettingsViewModel
            : page == typeof(StatusPage) || page == typeof(FirstRunPage) ? StatusViewModel
            : page == typeof(RestorePage) ? RestoreViewModel
            : null;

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
