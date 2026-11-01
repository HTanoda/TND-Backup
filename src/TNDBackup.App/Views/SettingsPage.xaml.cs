using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Views;

/// <summary>
/// 設定の画面。中身は <see cref="SettingsViewModel"/> (メインウインドウが 1 つ持ち、ナビゲーションの引数で渡す) と、
/// 初回の案内と共有する部品 (DestinationPicker / SourceList / SchedulePanel)。
/// </summary>
public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel? ViewModel { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = e.Parameter as SettingsViewModel;
        Bindings.Update();
    }

    /// <summary>画面を離れたら、共有の ViewModel の変更を追うのをやめる (状態の画面と同じ形)。</summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        base.OnNavigatedFrom(e);
    }
}
