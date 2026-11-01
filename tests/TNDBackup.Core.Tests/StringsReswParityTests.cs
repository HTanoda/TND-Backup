using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TNDBackup.Core.Tests;

/// <summary>
/// 画面の文字列 (src/TNDBackup.App/Strings/ja と en の Resources.resw) の食い違いを止める。
/// resw はビルドで PRI に畳まれ、実行時の ResourceLoader は「キー X が在るか」にしか答えないので、
/// 元の XML をディスクから直接読む (TNDrop の StringsResxParityTests と同じ方式)。
/// <list type="bullet">
/// <item>ja と en の &lt;data name&gt; の集合が一致する (en は最初の版では日本語のコピー)。</item>
/// <item>XAML の x:Uid="X" ごとに、"X." で始まるキーが ja に 1 つ以上ある (無いと画面に空の文字が出る)。</item>
/// <item>C# の Strings.Get("K") の K が ja にある (無いと実行時に空文字が返る)。</item>
/// </list>
/// XAML は Views / Controls に加えて MainWindow.xaml など App のすべての .xaml を見る (bin / obj は除く)。
/// </summary>
public class StringsReswParityTests
{
    [Fact]
    public void Ja_and_en_resw_have_the_same_key_set()
    {
        var ja = ReadReswKeys(ReswPath("ja"));
        var en = ReadReswKeys(ReswPath("en"));

        AssertSameKeySet(ja, en, "Strings/ja/Resources.resw", "Strings/en/Resources.resw");
    }

    [Fact]
    public void Every_xaml_xUid_has_at_least_one_key_in_ja()
    {
        var ja = ReadReswKeys(ReswPath("ja"));

        var missing = new List<string>();
        var uidCount = 0;
        foreach (var file in SourceFiles("*.xaml"))
        {
            foreach (Match m in XUid.Matches(File.ReadAllText(file)))
            {
                uidCount++;
                var uid = m.Groups[1].Value;
                if (!ja.Any(k => k.StartsWith(uid + ".", StringComparison.Ordinal)))
                    missing.Add($"{Path.GetRelativePath(AppDir(), file)}: x:Uid=\"{uid}\"");
            }
        }

        Assert.True(uidCount > 0, "x:Uid が 1 つも見つかりません (走査の対象を確かめてください)");
        Assert.True(missing.Count == 0, "ja に該当するキーが無い x:Uid: " + string.Join(", ", missing));
    }

    [Fact]
    public void Every_Strings_Get_key_exists_in_ja()
    {
        var ja = ReadReswKeys(ReswPath("ja"));

        var missing = new List<string>();
        var getCount = 0;
        foreach (var file in SourceFiles("*.cs"))
        {
            foreach (Match m in StringsGet.Matches(File.ReadAllText(file)))
            {
                getCount++;
                var key = m.Groups[1].Value;
                if (!ja.Contains(key))
                    missing.Add($"{Path.GetRelativePath(AppDir(), file)}: Strings.Get(\"{key}\")");
            }
        }

        Assert.True(getCount > 0, "Strings.Get(\"…\") が 1 つも見つかりません (走査の対象を確かめてください)");
        Assert.True(missing.Count == 0, "ja に無いキー: " + string.Join(", ", missing));
    }

    /// <summary>
    /// 比較が本当に差を見つけることを、実ファイルに頼らない合成データで確かめる
    /// (どんな resw でも通ってしまう比較になっていないこと)。
    /// </summary>
    [Fact]
    public void AssertSameKeySet_detects_a_key_present_on_only_one_side()
    {
        var withExtraKey = new HashSet<string> { "Nav_Status.Content", "Status_Title.Text", "OnlyOnThisSide" };
        var baseline = new HashSet<string> { "Nav_Status.Content", "Status_Title.Text" };

        var ex = Record.Exception(() => AssertSameKeySet(withExtraKey, baseline, "a", "b"));

        Assert.NotNull(ex);
        Assert.Contains("OnlyOnThisSide", ex!.Message);
    }

    [Fact]
    public void AssertSameKeySet_passes_when_both_sides_agree()
    {
        var a = new HashSet<string> { "Nav_Status.Content", "Status_Title.Text" };
        var b = new HashSet<string> { "Status_Title.Text", "Nav_Status.Content" };

        AssertSameKeySet(a, b, "a", "b"); // 投げないこと
    }

    static readonly Regex XUid = new("x:Uid=\"([^\"]+)\"", RegexOptions.CultureInvariant);
    static readonly Regex StringsGet = new("Strings\\.Get\\(\"([^\"]+)\"\\)", RegexOptions.CultureInvariant);

    static HashSet<string> ReadReswKeys(string path)
    {
        Assert.True(File.Exists(path), $"resw が見つかりません: {path}");

        var doc = XDocument.Load(path);
        // <root> 直下の <data> だけが文字列。<resheader> も name を持つが resw の決まり文句なので数えない。
        var keys = doc.Root!.Elements("data")
            .Select(e => e.Attribute("name")?.Value)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(keys);
        return keys;
    }

    static void AssertSameKeySet(IReadOnlySet<string> a, IReadOnlySet<string> b, string aLabel, string bLabel)
    {
        var onlyInA = a.Except(b).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var onlyInB = b.Except(a).OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.True(onlyInA.Count == 0 && onlyInB.Count == 0,
            $"{aLabel} と {bLabel} のキーが一致しません。" +
            $"{aLabel} にだけある: [{string.Join(", ", onlyInA)}]。" +
            $"{bLabel} にだけある: [{string.Join(", ", onlyInB)}]。");
    }

    /// <summary>App のソース (bin / obj を除く) から pattern に合うファイルを集める。</summary>
    static IEnumerable<string> SourceFiles(string pattern)
    {
        var app = AppDir();
        var sep = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(app, pattern, SearchOption.AllDirectories)
            .Where(f =>
            {
                var rel = Path.GetRelativePath(app, f);
                return !rel.StartsWith("bin" + sep, StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("obj" + sep, StringComparison.OrdinalIgnoreCase);
            });
    }

    /// <summary>ja の resw のキーの集合 (SettingsPageRulesTests がコードで組み立てるキーの存在を確かめるのに使う)。</summary>
    internal static HashSet<string> JaKeys() => ReadReswKeys(ReswPath("ja"));

    /// <summary>resw のパス (StatusPageRulesTests が文の中身を確かめるのにも使う)。</summary>
    internal static string ReswPath(string language) => Path.Combine(AppDir(), "Strings", language, "Resources.resw");

    static string AppDir() => Path.Combine(FindRepoRoot(), "src", "TNDBackup.App");

    /// <summary>テストの出力フォルダーから TNDBackup.sln のあるフォルダーまで上る (Debug / Release や TFM の階層に左右されない)。</summary>
    static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TNDBackup.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException($"TNDBackup.sln が見つかりません ({AppContext.BaseDirectory} から上へ探しました)");
    }
}
