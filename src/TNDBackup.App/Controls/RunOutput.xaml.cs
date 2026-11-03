using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.App.ViewModels;

namespace TNDBackup.App.Controls;

/// <summary>
/// 実行の進捗と中止、今回の結果 (「このまま実行」を含む)。状態画面と初回の案内で同じ <see cref="StatusViewModel"/> を渡して使う。
/// 進捗の行が増えたら最後の行まで送る。
/// </summary>
public sealed partial class RunOutput : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(StatusViewModel), typeof(RunOutput),
        new PropertyMetadata(null, OnViewModelChanged));

    /// <summary>進捗の行の変化を購読している相手 (外すときに同じ相手から外す)。</summary>
    private StatusViewModel? _subscribed;

    public RunOutput()
    {
        InitializeComponent();
        Loaded += (_, _) => Subscribe();
    }

    public StatusViewModel? ViewModel
    {
        get => (StatusViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var output = (RunOutput)d;
        output.Bindings.Update();
        output.Unsubscribe();
        if (output.IsLoaded)
        {
            output.Subscribe();
        }
    }

    private void Subscribe()
    {
        if (_subscribed is not null || ViewModel is not { } vm)
        {
            return;
        }

        _subscribed = vm;
        vm.ProgressLines.CollectionChanged += OnProgressChanged;
    }

    private void Unsubscribe()
    {
        if (_subscribed is not null)
        {
            _subscribed.ProgressLines.CollectionChanged -= OnProgressChanged;
            _subscribed = null;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

    private void OnProgressChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && ProgressList.Items.Count > 0)
        {
            ProgressList.ScrollIntoView(ProgressList.Items[^1]);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => ViewModel?.Cancel();

    private void OnGuardOverrideClick(object sender, RoutedEventArgs e) => _ = ViewModel?.ContinueDespiteGuardAsync();
}
