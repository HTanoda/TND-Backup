using Microsoft.UI;
using Microsoft.Windows.Storage.Pickers;

namespace TNDBackup.App.Services;

/// <summary>フォルダーの選択の結果の種類。</summary>
public enum PickOutcomeKind
{
    /// <summary>選べた (<see cref="PickOutcome.Path"/> にファイル システムのパス)。</summary>
    Picked,

    /// <summary>利用者がやめた。</summary>
    Cancelled,

    /// <summary>選んだものにファイル システムのパスが無い (ライブラリなどの仮想フォルダー)。</summary>
    NoPath,

    /// <summary>
    /// 選択の画面を開けなかった、または選んだフォルダーを受け取れなかった (どちらかは推測で言い分けない。理由はログ)。
    /// </summary>
    Failed,
}

/// <summary>フォルダーの選択の結果。Path は Picked のときだけ。</summary>
public sealed record PickOutcome(PickOutcomeKind Kind, string? Path = null)
{
    public static PickOutcome Picked(string path) => new(PickOutcomeKind.Picked, path);

    public static PickOutcome Cancelled { get; } = new(PickOutcomeKind.Cancelled);

    public static PickOutcome NoPath { get; } = new(PickOutcomeKind.NoPath);

    public static PickOutcome Failed { get; } = new(PickOutcomeKind.Failed);
}

/// <summary>
/// フォルダーの選択ダイアログ。Windows App SDK のピッカー (<see cref="FolderPicker"/>) を使う: 親ウインドウを WindowId で渡し、
/// 結果は StorageFolder でなく文字列のパスで返る (WinRT の Windows.Storage.Pickers.FolderPicker は、選んだあとに StorageFolder を
/// 作れず E_FAIL を投げる場所があった。%TEMP% の中で実測。受け入れ確認 5-5)。開始位置はデスクトップ。
/// </summary>
internal static class FolderPickers
{
    /// <summary>
    /// フォルダーを 1 つ選ばせる。やめたら null。選んだものにファイル システムのパスが無いときは空文字。
    /// 開けない・受け取れないときは例外のまま投げる (呼び出し側の <see cref="UiHost"/> が 1 つの catch で Failed にしてログに書く)。
    /// </summary>
    public static async Task<string?> PickFolderAsync(WindowId owner)
    {
        var picker = new FolderPicker(owner)
        {
            SuggestedStartLocation = PickerLocationId.Desktop,
        };

        var result = await picker.PickSingleFolderAsync();
        return result is null ? null : result.Path ?? string.Empty;
    }
}
