namespace TNDBackup.Core.Restore;

/// <summary>
/// 保存先にある 1 ファイル (復元の候補)。
/// Version が null なら現在の複製 (&lt;PC名&gt;\&lt;表示名&gt;\…)、それ以外は退避された旧版 (&lt;PC名&gt;\_deleted\yyyyMMdd\&lt;表示名&gt;\…) の日付。
/// RelativePath は表示名のフォルダーからの相対 (\ 区切り)。FullPath は \\?\ なしの完全パス。
/// </summary>
public sealed record RestoreEntry(DateOnly? Version, string DisplayName, string RelativePath, long Bytes, DateTimeOffset Modified, string FullPath)
{
    public string FileName => Path.GetFileName(RelativePath);

    public bool IsCurrent => Version is null;
}
