namespace TNDBackup.Core.Run;

/// <summary>
/// フォルダーを中身ごと消す実体 (Retention と MirrorCleanup が共有する)。何を消してよいかの判断は呼び出し側が持つ。
/// 全操作は \\?\ 付きのパスで行う (260 文字を超えるパスや末尾が空白・ドットの名前がある)。
/// 再解析ポイント (ジャンクション・シンボリックリンク) はたどらない: 実体が保存先の外にありうるため。
/// path 自体が再解析ポイントならリンクだけを消し、配下の再解析ポイントもリンクとして消す (先には入らない)。
/// 戻っても消えたとは限らない (削除保留など)。消えたことの確認は呼び出し側で行う。
/// </summary>
internal static class SafeDelete
{
    /// <summary>
    /// path (完全修飾。\\?\ 付きでもよい) のフォルダーを消す。\\?\ を付けたパスは正規化を受けないので、
    /// 呼び出し側は検証に使った文字列そのものを渡すこと。
    /// 読み取り専用の属性で 1 回目が失敗したら、配下の読み取り専用を外してからもう 1 回だけ消す。
    /// </summary>
    /// <exception cref="IOException">path がフォルダーではない、または消せなかった (無いときは FileNotFound / DirectoryNotFound)。</exception>
    /// <exception cref="UnauthorizedAccessException">消せなかった。</exception>
    /// <exception cref="OperationCanceledException">取り消された (消し始める前、または再試行の前)。</exception>
    public static void Directory(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ext = LongPath.Extend(path);
        var attributes = File.GetAttributes(ext);
        if ((attributes & FileAttributes.Directory) == 0)
            throw new IOException($"フォルダーではありません: {path}");
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            // リンク自体だけを消す (再帰しないので先の中身には触れない)
            System.IO.Directory.Delete(ext, recursive: false);
            return;
        }
        try
        {
            // 再帰削除は配下の再解析ポイントをリンクとして消し、先には入らない
            System.IO.Directory.Delete(ext, recursive: true);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // 読み取り専用の属性が付いたファイルは消せない (複製・退避した旧版は元の属性のまま)。外してからもう 1 回だけ。
            ct.ThrowIfCancellationRequested();
            ClearReadOnly(ext);
            System.IO.Directory.Delete(ext, recursive: true);
        }
    }

    /// <summary>
    /// フォルダーと配下の読み取り専用を外す。再解析ポイントは入らず、属性も変えない (リンク先は保存先の外のことがある)。
    /// </summary>
    internal static void ClearReadOnly(string extendedDir)
    {
        var root = new DirectoryInfo(extendedDir);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        foreach (var entry in root.EnumerateFileSystemInfos("*", options).Prepend(root))
        {
            if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
