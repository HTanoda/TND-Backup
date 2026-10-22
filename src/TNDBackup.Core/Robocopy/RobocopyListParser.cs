using System.Globalization;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Robocopy;

/// <summary>
/// 一覧 robocopy (RobocopyArgs.ForList) の /UNILOG: の行を読み、本番で失われる旧版を集める。
/// ファイルの行は "\t&lt;class&gt;\t\t&lt;bytes&gt;\t&lt;fullpath&gt;"。空白の幅は当てにせず \t で区切る。
/// <para>
/// 分類はクラス名 (言語) に頼らない。robocopy のクラス名はコンソールのコードページで言語が変わる
/// (既定の 932 では "新しい" / "古い" / "変更済み" / "新しいファイル"、437 / 65001 では英語。
/// "*EXTRA File" だけはどちらでも英語。実機 robocopy 10.0.26100 で確認)。
/// 代わりにパスで分ける: 複製のルート配下は Extras、元のルート配下は複製側の同じ相対パスが在れば Overwrites、
/// 無ければ新規。どちらの配下でもないファイル行は Unclassified に数え、黙って捨てない。
/// </para>
/// </summary>
public static class RobocopyListParser
{
    /// <summary>上書きの種類を知るためだけに使う既知のクラス名 (英語と日本語)。分類には使わない。</summary>
    static readonly Dictionary<string, ChangeKind> KnownOverwriteLabels = new(StringComparer.Ordinal)
    {
        ["Newer"] = ChangeKind.Newer,
        ["新しい"] = ChangeKind.Newer,
        ["Older"] = ChangeKind.Older,
        ["古い"] = ChangeKind.Older,
        ["Changed"] = ChangeKind.Changed,
        ["変更済み"] = ChangeKind.Changed,
    };

    public static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot)
        => Parse(logLines, sourceRoot, mirrorRoot, File.GetAttributes);

    /// <param name="getAttributes">
    /// 複製側の対応パスを見に行く関数 (テストの差し込み口)。FileNotFound / DirectoryNotFound だけを「無い」とする。
    /// </param>
    internal static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot, Func<string, FileAttributes> getAttributes)
    {
        var src = NormalizeRoot(sourceRoot);
        var mir = NormalizeRoot(mirrorRoot);
        var extras = new List<ChangeItem>();
        var overwrites = new List<ChangeItem>();
        int newFiles = 0, unclassified = 0;
        long newBytes = 0;

        foreach (var line in logLines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2)
                continue; // 空行、区切り線、集計など \t の無い行

            if (!long.TryParse(parts[^2].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bytes))
                continue; // 大きさの欄が無い行 (*EXTRA Dir / New Dir はクラス名と数が同じ欄に入る)

            var path = parts[^1].Trim();
            if (path.Length == 0 || path.EndsWith('\\'))
                continue; // フォルダーの行

            if (TryRelative(path, mir, out var relToMirror))
            {
                extras.Add(new ChangeItem(path, relToMirror, bytes, ChangeKind.Extra));
            }
            else if (TryRelative(path, src, out var relToSource))
            {
                if (ExistsInMirror(mir + "\\" + relToSource, getAttributes))
                {
                    var kind = parts.Length >= 3 && KnownOverwriteLabels.TryGetValue(parts[1].Trim(), out var k) ? k : ChangeKind.Changed;
                    overwrites.Add(new ChangeItem(path, relToSource, bytes, kind));
                }
                else
                {
                    newFiles++;
                    newBytes += bytes;
                }
            }
            else
            {
                unclassified++;
            }
        }

        return new ChangeSet(extras, overwrites, newFiles, newBytes, unclassified);
    }

    /// <summary>
    /// 複製側に旧版が在るか。「無い」と言われたとき (FileNotFound / DirectoryNotFound) だけ false。
    /// 見に行けなかったとき (権限、切断など) は「上書きされるかもしれない」側に倒して true
    /// (退避を試み、無ければ退避側で失敗として数える)。
    /// </summary>
    static bool ExistsInMirror(string mirrorPath, Func<string, FileAttributes> getAttributes)
    {
        try
        {
            getAttributes(mirrorPath);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    static string NormalizeRoot(string root) => root.Replace('/', '\\').TrimEnd('\\');

    /// <summary>root 配下なら root と区切りを除いた相対パス (大文字小文字は区別しない)。</summary>
    static bool TryRelative(string fullPath, string normalizedRoot, out string relative)
    {
        relative = "";
        var p = fullPath.Replace('/', '\\');
        if (normalizedRoot.Length == 0
            || p.Length <= normalizedRoot.Length + 1
            || p[normalizedRoot.Length] != '\\'
            || !p.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        relative = p[(normalizedRoot.Length + 1)..];
        return true;
    }
}
