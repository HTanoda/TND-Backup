using Microsoft.Windows.ApplicationModel.Resources;

namespace TNDBackup.App;

/// <summary>
/// 画面の文字列をコードから引く入口 (XAML は x:Uid で同じ resw を引く)。
/// 正は <c>Strings/ja/Resources.resw</c>。<c>Strings/en/Resources.resw</c> は同じキーで値は日本語のコピー。
/// キーの名前は <c>&lt;画面&gt;_&lt;要素&gt;</c> (例: <c>Main_WindowTitle</c>)。
/// キーの書き忘れを止めるテストは 2 つ: <c>Get</c> に文字列リテラルを直接渡したキーは <c>StringsReswParityTests</c> が
/// ソースから拾って確かめる。画面の規則 (Headless の <c>*PageRules</c>) が選んで返すキーは、その規則のテスト (<c>*PageRulesTests</c>) が
/// resw に在ることを確かめる。それ以外の形 (三項演算子や変数) で渡したキーは、どちらのテストも見つけられないので避ける。
/// </summary>
internal static class Strings
{
    private static readonly Lazy<ResourceLoader> Loader = new(() => new ResourceLoader());

    /// <summary>
    /// キーの文字列を返す。引けなかったときは (画面を空白にしないよう) キーそのものを返す。
    /// MRT Core の ResourceLoader はスレッドに結び付かないので、どのスレッドから呼んでもよい (画面の部品は UI スレッドから呼ぶ)。
    /// 画面なしの実行 (--run / --dry-run) は resw を使わない (文言は Headless の ReportText / ToastText)。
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
