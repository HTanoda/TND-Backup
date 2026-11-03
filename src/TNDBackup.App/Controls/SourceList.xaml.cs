using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Controls;

/// <summary>
/// 対象の選択 (既知フォルダーのチェック、「フォルダーを追加」、対象ごとの行)。設定画面と初回の案内で同じ
/// <see cref="SettingsViewModel"/> を渡して使う。画面に出ている間だけ概算サイズを数える (Loaded / Unloaded)。
/// </summary>
public sealed partial class SourceList : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(SettingsViewModel), typeof(SourceList),
        new PropertyMetadata(null, OnViewModelChanged));

    /// <summary>ActivateSources を呼んだ相手 (Unloaded で同じ相手に Deactivate を返す)。</summary>
    private SettingsViewModel? _activated;

    public SourceList()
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
        var list = (SourceList)d;
        list.Bindings.Update();
        if (list.IsLoaded)
        {
            list.Deactivate();
            list.Activate();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => Activate();

    private void OnUnloaded(object sender, RoutedEventArgs e) => Deactivate();

    private void Activate()
    {
        if (_activated is not null || ViewModel is not { } vm)
        {
            return;
        }

        _activated = vm;
        vm.ActivateSources();
    }

    private void Deactivate()
    {
        _activated?.DeactivateSources();
        _activated = null;
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => _ = ViewModel?.AddSourceAsync();
}
