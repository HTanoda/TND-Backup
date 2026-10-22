using System.Globalization;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Robocopy;

/// <summary>
/// 一覧 robocopy (RobocopyArgs.ForList) の /UNILOG: の行を読み、本番で失われる旧版を集める。
/// ファイルの行は "\t&lt;class&gt;\t\t&lt;bytes&gt;\t&lt;fullpath&gt;"。空白の幅は当てにせず \t で区切る。
/// class の語は日本語版 Windows でも英語 (実機 robocopy 10.0.26100 で確認)。
/// </summary>
public static class RobocopyListParser
{
    const string ExtraFile = "*EXTRA File";
    const string NewFile = "New File";

    static readonly (string Label, ChangeKind Kind)[] OverwriteLabels =
    {
        ("Newer", ChangeKind.Newer),
        ("Older", ChangeKind.Older),
        ("Changed", ChangeKind.Changed),
    };

    public static ChangeSet Parse(IEnumerable<string> logLines, string sourceRoot, string mirrorRoot)
    {
        var extras = new List<ChangeItem>();
        var overwrites = new List<ChangeItem>();
        int newFiles = 0;
        long newBytes = 0;

        foreach (var line in logLines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3)
                continue; // 空行、区切り線、集計、\t の無い行

            var path = parts[^1].Trim();
            if (path.Length == 0 || path.EndsWith('\\'))
                continue; // フォルダーの行 (*EXTRA Dir / New Dir / フォルダーの見出し)

            var label = ClassOf(parts[1]);
            var bytes = BytesOf(parts);

            if (label == ExtraFile)
            {
                extras.Add(new ChangeItem(path, Relative(path, mirrorRoot), bytes, ChangeKind.Extra));
            }
            else if (label == NewFile)
            {
                newFiles++;
                newBytes += bytes;
            }
            else
            {
                foreach (var (l, kind) in OverwriteLabels)
                {
                    if (label == l)
                    {
                        overwrites.Add(new ChangeItem(path, Relative(path, sourceRoot), bytes, kind));
                        break;
                    }
                }
                // それ以外 (same / Lonely / Tweaked / 未知の語) は旧版を失わないので無視する
            }
        }

        return new ChangeSet(extras, overwrites, newFiles, newBytes);
    }

    /// <summary>
    /// class の欄を取り出す。大きさが同じ欄に詰まって来た場合 ("New File  123") は末尾の数を落とす。
    /// </summary>
    static string ClassOf(string field)
    {
        var s = field.Trim();
        var lastSpace = s.LastIndexOf(' ');
        if (lastSpace > 0 && long.TryParse(s.AsSpan(lastSpace + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            s = s[..lastSpace].TrimEnd();
        return s;
    }

    /// <summary>パスの直前の欄から大きさを読む。読めなければ class の欄の末尾を試し、それも無ければ 0。</summary>
    static long BytesOf(string[] parts)
    {
        for (int i = parts.Length - 2; i >= 1; i--)
        {
            var f = parts[i].Trim();
            if (f.Length == 0)
                continue;
            var lastSpace = f.LastIndexOf(' ');
            var tail = lastSpace >= 0 ? f[(lastSpace + 1)..] : f;
            return long.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        }
        return 0;
    }

    /// <summary>
    /// root からの相対パス (大文字小文字は区別しない)。root の外のパスは、ルート (ドライブや \\server\share) を
    /// 落とした相対パスにする。例外にはしないし、ルート付きのパスも返さない (退避先の外を指さないため)。
    /// </summary>
    static string Relative(string fullPath, string root)
    {
        var r = root.TrimEnd('\\');
        if (r.Length > 0
            && fullPath.Length > r.Length + 1
            && fullPath.StartsWith(r, StringComparison.OrdinalIgnoreCase)
            && fullPath[r.Length] == '\\')
        {
            return fullPath[(r.Length + 1)..];
        }

        var pathRoot = Path.GetPathRoot(fullPath) ?? "";
        return fullPath[pathRoot.Length..].TrimStart('\\');
    }
}
