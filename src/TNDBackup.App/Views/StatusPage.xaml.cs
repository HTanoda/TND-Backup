using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Views;

/// <summary>
/// 状態の画面。中身は <see cref="StatusViewModel"/> (メインウインドウが 1 つ持ち、ナビゲーションの引数で渡す)。
/// 画面に出るたびに予約・保存先・状態ファイルを確かめ直す。
/// </summary>
public sealed partial class StatusPage : Page
{
    public StatusPage()
    {
        InitializeComponent();
    }

    public StatusViewModel? ViewModel { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = e.Parameter as StatusViewModel;
        Bindings.Update();
        ViewModel?.OnPageShown();
    }

    /// <summary>
    /// 画面を離れたら、共有の ViewModel の変更を追うのをやめる (ページはナビゲーションのたびに作られるので、
    /// 離れたページを ViewModel の PropertyChanged につないだままにしない)。4 つの画面で同じ形。
    /// </summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        base.OnNavigatedFrom(e);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => ViewModel?.OpenSettings();

    private void OnRunNowClick(object sender, RoutedEventArgs e) => _ = ViewModel?.RunNowAsync();

    private void OnDryRunClick(object sender, RoutedEventArgs e) => _ = ViewModel?.DryRunAsync();

    private void OnOpenDestinationClick(object sender, RoutedEventArgs e) => _ = ViewModel?.OpenDestinationAsync();

    private void OnOpenLogsClick(object sender, RoutedEventArgs e) => ViewModel?.OpenLogs();

    private void OnDeleteOrphansClick(object sender, RoutedEventArgs e) => _ = ViewModel?.DeleteOrphansAsync();

    private void OnScanRemnantsClick(object sender, RoutedEventArgs e) => _ = ViewModel?.ScanRemnantsAsync();

    private void OnDeleteRemnantsClick(object sender, RoutedEventArgs e) => _ = ViewModel?.DeleteRemnantsAsync();
}
