using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Controls;

/// <summary>
/// 毎日の予約 (実行時刻、サインイン時にも実行、予約の状態、登録 / 解除)。設定画面と初回の案内で同じ
/// <see cref="SettingsViewModel"/> を渡して使う。画面に出るたびに予約の状態を読み直す。
/// </summary>
public sealed partial class SchedulePanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SettingsViewModel), typeof(SchedulePanel),
        new PropertyMetadata(null, OnViewModelChanged));

    public SchedulePanel()
    {
        InitializeComponent();
    }

    public SettingsViewModel? ViewModel
    {
        get => (SettingsViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var panel = (SchedulePanel)d;
        panel.Bindings.Update();
        if (panel.IsLoaded)
        {
            _ = panel.ViewModel?.RefreshScheduleAsync();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => _ = ViewModel?.RefreshScheduleAsync();

    private void OnRegisterClick(object sender, RoutedEventArgs e) => _ = ViewModel?.RegisterAsync();

    private void OnUnregisterClick(object sender, RoutedEventArgs e) => _ = ViewModel?.UnregisterAsync();
}
