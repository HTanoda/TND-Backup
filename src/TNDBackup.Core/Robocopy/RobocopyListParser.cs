using System.Globalization;
using System.Text.RegularExpressions;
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
/// 無ければ新規。分類できない行 (どちらの配下でもない、大きさが読めない、複製側の同名がフォルダー) は
/// Unclassified に、robocopy のエラー行は Errors に数え、黙って捨てない。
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

    /// <summary>
    /// robocopy のエラー行 ("ERROR 3 (0x00000003) ..." / "エラー 3 (0x00000003) ...")。語は言語で変わるので、
    /// 括弧付きの 16 進 8 桁の部分だけで見分ける。
    /// </summary>
    static readonly Regex ErrorCode = new(@"\(0x[0-9A-Fa-f]{8}\)", RegexOptions.CultureInvariant);

    enum MirrorEntry { Missing, File, Directory }

    public static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot)
        => Parse(logLines, sourceRoot, mirrorRoot, p => File.GetAttributes(ToExtendedPath(p)));

    /// <param name="getAttributes">
    /// 複製側の対応パスを見に行く関数 (テストの差し込み口)。FileNotFound / DirectoryNotFound だけを「無い」とする。
    /// </param>
    internal static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot, Func<string, FileAttributes> getAttributes)
    {
        var src = NormalizeRoot(sourceRoot);
        var mir = NormalizeRoot(mirrorRoot);
        var extras = new List<ChangeItem>();
        var overwrites = new List<ChangeItem>();
        int newFiles = 0, unclassified = 0, errors = 0;
        long newBytes = 0;

        foreach (var line in logLines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 2)
            {
                // \t の無い行: 空行、区切り線、集計、エラー行とその説明
                if (ErrorCode.IsMatch(line))
                    errors++;
                continue;
            }

            // パスは空白を削らない (末尾が空白のファイル名がある。robocopy はパス欄を空白で埋めない)
            var path = parts[^1].TrimEnd('\r', '\n');
            if (path.Length == 0 || path.EndsWith('\\'))
                continue; // フォルダーの行 (*EXTRA Dir / New Dir / フォルダーの見出し)

            if (!long.TryParse(parts[^2].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bytes))
            {
                unclassified++; // ファイルの行なのに大きさが読めない
                continue;
            }

            if (TryRelative(path, mir, out var relToMirror))
            {
                extras.Add(new ChangeItem(path, relToMirror, bytes, ChangeKind.Extra));
            }
            else if (TryRelative(path, src, out var relToSource))
            {
                switch (ProbeMirror(mir + "\\" + relToSource, getAttributes))
                {
                    case MirrorEntry.Missing:
                        newFiles++;
                        newBytes += bytes;
                        break;
                    case MirrorEntry.Directory:
                        unclassified++; // 元はファイル、複製は同名のフォルダー。ファイルとして退避できないので失敗させる
                        break;
                    default:
                        var kind = parts.Length >= 3 && KnownOverwriteLabels.TryGetValue(parts[1].Trim(), out var k) ? k : ChangeKind.Changed;
                        overwrites.Add(new ChangeItem(path, relToSource, bytes, kind));
                        break;
                }
            }
            else
            {
                unclassified++;
            }
        }

        return new ChangeSet(extras, overwrites, newFiles, newBytes, unclassified, errors);
    }

    /// <summary>
    /// 複製側に旧版が在るか。「無い」と言われたとき (FileNotFound / DirectoryNotFound) だけ Missing。
    /// 見に行けなかったとき (権限、切断など) は「上書きされるかもしれない」側に倒して File
    /// (退避を試み、無ければ退避側で失敗として数える)。
    /// </summary>
    static MirrorEntry ProbeMirror(string mirrorPath, Func<string, FileAttributes> getAttributes)
    {
        try
        {
            return (getAttributes(mirrorPath) & FileAttributes.Directory) != 0 ? MirrorEntry.Directory : MirrorEntry.File;
        }
        catch (FileNotFoundException)
        {
            return MirrorEntry.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return MirrorEntry.Missing;
        }
        catch (Exception)
        {
            return MirrorEntry.File;
        }
    }

    /// <summary>
    /// \\?\ を前置して、末尾の空白やピリオドを Win32 の正規化で削らせない
    /// ("report.txt " が "report.txt" として照会されると、無い扱いになって退避されない)。
    /// 完全修飾でない、または . / .. を含むパスは前置せずに返す (\\?\ は正規化しないため)。
    /// </summary>
    internal static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        if (!Path.IsPathFullyQualified(path) || path.Contains(@"\.\", StringComparison.Ordinal) || path.Contains(@"\..\", StringComparison.Ordinal))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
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
