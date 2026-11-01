using Windows.Storage.Pickers;
using WinRT.Interop;

namespace TNDBackup.App.Services;

/// <summary>
/// フォルダーの選択ダイアログ。パッケージなしのデスクトップ アプリでは、WinRT のピッカーに親ウインドウ (hwnd) を
/// 結び付けないと開けない (InitializeWithWindow)。開始位置はデスクトップ (既知の場所しか指定できない)。
/// </summary>
internal static class FolderPickers
{
    /// <summary>
    /// フォルダーを 1 つ選ばせる。やめたら null。選んだものにファイル システムのパスが無い (ライブラリなどの仮想フォルダー)
    /// ときは空文字。開けないとき (管理者として実行しているなど) は例外のまま投げる (呼び出し側がログと案内を出す)。
    /// </summary>
    public static async Task<string?> PickFolderAsync(IntPtr ownerWindow)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, ownerWindow);

        var folder = await picker.PickSingleFolderAsync();
        return folder is null ? null : folder.Path ?? string.Empty;
    }
}
