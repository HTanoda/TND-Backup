using Microsoft.Windows.ApplicationModel.Resources;

namespace TNDBackup.App;

/// <summary>
/// 画面の文字列をコードから引く入口 (XAML は x:Uid で同じ resw を引く)。
/// 正は <c>Strings/ja/Resources.resw</c>。<c>Strings/en/Resources.resw</c> は同じキーで値は日本語のコピー。
/// キーの名前は <c>&lt;画面&gt;_&lt;要素&gt;</c> (例: <c>Main_WindowTitle</c>)。
/// キーの書き忘れは <c>StringsReswParityTests</c> が止める (ここに渡すのは文字列リテラルにすること。
/// 変数で渡すとテストが見つけられない)。
/// </summary>
internal static class Strings
{
    private static readonly Lazy<ResourceLoader> Loader = new(() => new ResourceLoader());

    /// <summary>
    /// キーの文字列を返す。引けなかったときは (画面を空白にしないよう) キーそのものを返す。
    /// UI スレッドで呼ぶこと (XAML を起動していない画面なしの実行では使わない)。
    /// </summary>
    public static string Get(string key)
    {
        try
        {
            var value = Loader.Value.GetString(key);
            return string.IsNullOrEmpty(value) ? key : value;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[strings] " + key + ": " + ex.Message);
            return key;
        }
    }
}
