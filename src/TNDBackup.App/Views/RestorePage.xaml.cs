using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TNDBackup.App.ViewModels;
using TNDBackup.Core.Restore;

namespace TNDBackup.App.Views;

/// <summary>
/// 復元の画面。中身は <see cref="RestoreViewModel"/> (メインウインドウが 1 つ持ち、ナビゲーションの引数で渡す)。
/// 画面に出るたびに、設定の保存先が変わっていれば一覧を作り直す。
/// 選んだ項目は ListView から操作のときにだけ集める (数万件の選択を選択のたびに写さない)。
/// </summary>
public sealed partial class RestorePage : Page
{
    public RestorePage()
    {
        InitializeComponent();
    }

    public RestoreViewModel? ViewModel { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel = e.Parameter as RestoreViewModel;
        Bindings.Update();
        ViewModel?.SetSelectionCount(EntryList.SelectedItems.Count);
        ViewModel?.OnPageShown();
    }

    /// <summary>画面を離れたら、共有の ViewModel の変更を追うのをやめる (状態の画面と同じ形)。</summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Bindings.StopTracking();
        base.OnNavigatedFrom(e);
    }

    private IReadOnlyList<RestoreEntry> SelectedEntries()
        => EntryList.SelectedItems.OfType<RestoreEntryViewModel>().Select(row => row.Entry).ToList();

    private void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e)
        => ViewModel?.SetSelectionCount(EntryList.SelectedItems.Count);

    private void OnRescanClick(object sender, RoutedEventArgs e) => _ = ViewModel?.RescanAsync();

    private void OnOpenOtherClick(object sender, RoutedEventArgs e) => _ = ViewModel?.OpenOtherAsync();

    private void OnUseSettingsClick(object sender, RoutedEventArgs e) => _ = ViewModel?.UseSettingsDestinationAsync();

    private void OnCancelScanClick(object sender, RoutedEventArgs e) => ViewModel?.CancelScan();

    private void OnCancelRestoreClick(object sender, RoutedEventArgs e) => ViewModel?.CancelRestore();

    private void OnExtractClick(object sender, RoutedEventArgs e) => _ = ViewModel?.ExtractAsync(SelectedEntries());

    private void OnToOriginalClick(object sender, RoutedEventArgs e) => _ = ViewModel?.RestoreToOriginalAsync(SelectedEntries());
}
