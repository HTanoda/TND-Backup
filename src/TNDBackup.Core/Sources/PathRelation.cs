namespace TNDBackup.Core.Sources;

/// <summary>2 つのパスの包含関係。バックアップ元と保存先の入れ子を拒否するために使う。</summary>
public static class PathRelation
{
    /// <summary>
    /// a と b が同じフォルダーか、どちらかがもう一方の中にあれば true。
    /// 拡張パス表記 (\\?\X:\..., \\?\UNC\server\share\...、\\.\ も同様) を通常の表記に直してから
    /// Path.GetFullPath で正規化し (区切りの / も \ に揃い、.. も解決される)、末尾の区切りを 1 つに揃えて
    /// 大文字小文字を区別せずに前方一致で比べる。末尾に \ を付けるので D:\Backup と D:\Backup2 は別物になる。
    /// 完全修飾でないパス (相対パス、ドライブ相対の D: や \Backup) はカレントディレクトリで意味が変わるので ArgumentException。
    /// </summary>
    public static bool IsSameOrNested(string a, string b)
    {
        var na = Normalize(a, nameof(a));
        var nb = Normalize(b, nameof(b));
        return na.StartsWith(nb, StringComparison.OrdinalIgnoreCase)
            || nb.StartsWith(na, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path, string paramName)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException($"完全修飾のパスではありません: {path}", paramName);

        var p = StripDevicePrefix(path.Replace('/', '\\'), paramName);
        // GetFullPath は \\?\ 表記を正規化しないので、前置きを外したあとで呼ぶ。
        return Path.GetFullPath(p).TrimEnd('\\') + "\\";
    }

    /// <summary>
    /// \\?\UNC\server\share → \\server\share、\\?\X:\ → X:\ (\\.\ も同じ)。
    /// \\?\X: (末尾の区切りなし) は X:\ に補う (X: のままだとドライブのカレントディレクトリに解決されるため)。
    /// \\?\X:Backup のように X: の直後が区切りでないものは ArgumentException。
    /// それ以外のデバイス表記 (\\?\Volume{...} など) はそのまま返す。
    /// </summary>
    private static string StripDevicePrefix(string p, string paramName)
    {
        foreach (var prefix in new[] { @"\\?\", @"\\.\" })
        {
            if (!p.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = p[prefix.Length..];
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + rest[4..];
            if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':')
            {
                if (rest.Length == 2) return rest + "\\";
                if (rest[2] != '\\') throw new ArgumentException($"ドライブの直後に区切りがありません: {p}", paramName);
                return rest;
            }
        }
        return p;
    }
}
