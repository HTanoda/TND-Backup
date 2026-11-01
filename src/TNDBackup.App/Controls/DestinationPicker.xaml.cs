using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Controls;

/// <summary>保存先の選択 (今の保存先、「保存先を選ぶ」、結果の InfoBar)。設定画面と初回の案内で同じ <see cref="SettingsViewModel"/> を渡して使う。</summary>
public sealed partial class DestinationPicker : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SettingsViewModel), typeof(DestinationPicker),
        new PropertyMetadata(null, (d, _) => ((DestinationPicker)d).Bindings.Update()));

    public DestinationPicker()
    {
        InitializeComponent();
    }

    public SettingsViewModel? ViewModel
    {
        get => (SettingsViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private void OnPickClick(object sender, RoutedEventArgs e) => _ = ViewModel?.PickDestinationAsync();
}
