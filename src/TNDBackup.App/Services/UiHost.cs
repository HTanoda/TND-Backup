using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TNDBackup.Core.Logging;

namespace TNDBackup.App.Services;

/// <summary>
/// 画面の部品 (ViewModel) が使う、ウインドウに結び付いた操作 (フォルダーの選択と確認のダイアログ)。
/// ViewModel が XamlRoot や hwnd を直接持たないための口。
/// </summary>
public interface IUiHost
{
    /// <summary>
    /// フォルダーを選ばせる。選べた / やめた / パスの無い仮想フォルダー / 失敗 (開けない・受け取れない) のどれか。
    /// 例外は投げない (失敗の理由はログに書く)。
    /// </summary>
    Task<PickOutcome> PickFolderAsync();

    /// <summary>
    /// 確認のダイアログ。主ボタンなら Primary、閉じる (やめる) なら Close。出せなかったときは Failed (ログに残す。呼び出し側が
    /// 「出せなかった」と案内する。やめると同じく何もしない)。Secondary は返さない。
    /// destructive のときは既定のボタン (Enter) を「やめる」側にする (削除の確認)。
    /// </summary>
    Task<DialogChoice> ConfirmAsync(string title, string message, string primaryText, string closeText, bool destructive = false);

    /// <summary>
    /// 3 択のダイアログ (主 / 副 / 閉じる)。既定のボタン (Enter) は「閉じる」(やめる側)。
    /// 出せなかったときは Failed を返す (ログに残す。呼び出し側が「出せなかった」と案内する。何も書き込まない)。
    /// </summary>
    Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText, string closeText);
}

/// <summary><see cref="IUiHost.ChooseAsync"/> で押されたボタン。</summary>
public enum DialogChoice
{
    Primary,
    Secondary,
    Close,

    /// <summary>ダイアログを出せなかった (別のダイアログが開いているなど)。やめると同じく何もしないが、利用者には案内する。</summary>
    Failed,
}

/// <summary><see cref="IUiHost"/> のメインウインドウ版。UI スレッドから呼ぶ。</summary>
internal sealed class UiHost(Window window, ThemeService theme, ILogger log) : IUiHost
{
    private const string Module = "ui";

    public async Task<PickOutcome> PickFolderAsync()
    {
        try
        {
            var path = await FolderPickers.PickFolderAsync(window.AppWindow.Id);
            return path is null ? PickOutcome.Cancelled
                : path.Length == 0 ? PickOutcome.NoPath
                : PickOutcome.Picked(path);
        }
        catch (Exception ex)
        {
            // 開けなかったのか、選んだあとに受け取れなかったのかは例外からは確かに分けられないので、1 つにまとめる。
            log.Error(Module, "フォルダーを選択できませんでした。", ex);
            return PickOutcome.Failed;
        }
    }

    public async Task<DialogChoice> ConfirmAsync(string title, string message, string primaryText, string closeText, bool destructive = false)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                // ダイアログはルート要素の外 (ポップアップ層) に乗るので、配色を自分で合わせる。
                RequestedTheme = theme.Theme,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primaryText,
                CloseButtonText = closeText,
                DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? DialogChoice.Primary : DialogChoice.Close;
        }
        catch (Exception ex)
        {
            // 別のダイアログが開いているなど。確かめられなかったので何も書き込まない。呼び出し側が「出せなかった」と案内する。
            log.Warn(Module, $"確認のダイアログを出せませんでした: {ex.GetType().Name}: {ex.Message}");
            return DialogChoice.Failed;
        }
    }

    public async Task<DialogChoice> ChooseAsync(string title, string message, string primaryText, string secondaryText, string closeText)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = window.Content.XamlRoot,
                RequestedTheme = theme.Theme,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primaryText,
                SecondaryButtonText = secondaryText,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() switch
            {
                ContentDialogResult.Primary => DialogChoice.Primary,
                ContentDialogResult.Secondary => DialogChoice.Secondary,
                ContentDialogResult.None => DialogChoice.Close,
            };
        }
        catch (Exception ex)
        {
            // 確かめられなかったので何も書き込まない。呼び出し側が「出せなかった」と案内する。
            log.Warn(Module, $"確認のダイアログを出せませんでした: {ex.GetType().Name}: {ex.Message}");
            return DialogChoice.Failed;
        }
    }
}
