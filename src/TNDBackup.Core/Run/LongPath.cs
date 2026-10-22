namespace TNDBackup.Core.Run;

/// <summary>拡張パス表記 (\\?\) の付与。末尾の空白・ピリオドを持つ名前と 260 文字を超えるパスは、この表記でしか開けない。</summary>
internal static class LongPath
{
    /// <summary>
    /// 完全修飾のパスに \\?\ (UNC は \\?\UNC\server\share\...) を前置する。前置済み (\\?\ / \\.\) と、
    /// 完全修飾でないパスはそのまま返す (二重に付けない)。
    /// \\?\ を付けたパスは Win32 の正規化を受けない (区切りの / も . / .. も解釈されない) ので、
    /// ルートは呼び出し前に正規化しておくこと。
    /// </summary>
    public static string Extend(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return path;
        if (!Path.IsPathFullyQualified(path))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }
}
