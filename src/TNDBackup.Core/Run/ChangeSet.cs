namespace TNDBackup.Core.Run;

/// <summary>一覧 robocopy が報告した、本番の複製で失われる旧版の種類。</summary>
public enum ChangeKind
{
    /// <summary>元に無く複製側だけに在る (本番で消される)。</summary>
    Extra,

    /// <summary>元のほうが新しい (本番で上書きされる)。</summary>
    Newer,

    /// <summary>元のほうが古い (本番で上書きされる)。</summary>
    Older,

    /// <summary>時刻は同じで大きさなどが違う (本番で上書きされる)。</summary>
    Changed,
}

/// <param name="FullPath">robocopy が出した完全パス (Extra は複製側、それ以外は元)。</param>
/// <param name="RelativePath">Extra は複製のルートから、それ以外は元のルートからの相対パス。</param>
/// <param name="Bytes">robocopy が出した大きさ。</param>
public sealed record ChangeItem(string FullPath, string RelativePath, long Bytes, ChangeKind Kind);

/// <param name="Extras">本番で複製側から消されるファイル。</param>
/// <param name="Overwrites">本番で複製側が上書きされるファイル (複製側を見に行けなかったものも含む)。</param>
/// <param name="NewFiles">新しく複製されるファイルの数 (旧版は無いので退避しない)。</param>
/// <param name="NewBytes">新しく複製されるファイルの合計の大きさ。</param>
/// <param name="Unclassified">
/// 元・複製のどちらのルート配下でもないファイル行の数。0 より大きければ一覧を読み違えているので、
/// その対象は失敗として扱う (黙って 0 件にしない)。
/// </param>
public sealed record ChangeSet(IReadOnlyList<ChangeItem> Extras, IReadOnlyList<ChangeItem> Overwrites, int NewFiles, long NewBytes, int Unclassified = 0);
