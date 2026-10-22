namespace TNDBackup.Core.Sources;

/// <summary>2 つのパスの包含関係。バックアップ元と保存先の入れ子を拒否するために使う。</summary>
public static class PathRelation
{
    /// <summary>
    /// a と b が同じフォルダーか、どちらかがもう一方の中にあれば true。
    /// Path.GetFullPath で正規化し (区切りの / も \ に揃う)、末尾の区切りを 1 つに揃えてから
    /// 大文字小文字を区別せずに前方一致で比べる。末尾に \ を付けるので D:\Backup と D:\Backup2 は別物になる。
    /// UNC パス (\\server\share\...) も同じ規則で比べる。
    /// </summary>
    public static bool IsSameOrNested(string a, string b)
    {
        var na = Normalize(a);
        var nb = Normalize(b);
        return na.StartsWith(nb, StringComparison.OrdinalIgnoreCase)
            || nb.StartsWith(na, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path)
        => Path.GetFullPath(path).TrimEnd('\\') + "\\";
}
