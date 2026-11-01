using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Views;

/// <summary>
/// 初回の案内。中身は状態画面と同じ <see cref="StatusViewModel"/> (お試し実行) と、その <see cref="StatusViewModel.Settings"/>
/// (設定画面と同じ保存先・対象・予約の部品)。settings.json ができた後の起動では出ない (<c>AppServices.IsFirstRun</c>)。
/// </summary>
public sealed partial class FirstRunPage : Page
{
    public FirstRunPage()
    {
        InitializeComponent();
    }

    public StatusViewModel? ViewModel { get; private set; }

    public SettingsViewModel? Settings => ViewModel?.Settings;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = e.Parameter as StatusViewModel;
        Bindings.Update();
    }

    /// <summary>画面を離れたら、共有の ViewModel の変更を追うのをやめる (状態の画面と同じ形)。</summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        base.OnNavigatedFrom(e);
    }

    private void OnDryRunClick(object sender, RoutedEventArgs e) => _ = ViewModel?.DryRunAsync();

    private void OnLaterClick(object sender, RoutedEventArgs e) => ViewModel?.OpenStatus();
}
