namespace TNDBackup.Core.Restore;

/// <summary>
/// 復元の画面の絞り込み。
/// Text: ファイル名か相対パスの部分一致 (OrdinalIgnoreCase)。null・空・空白だけなら絞り込まない。
/// IncludeCurrent: false なら現在の複製を外す。現在の複製は IncludeCurrent だけで決まり、Day には左右されない。
/// Day: 非 null なら旧版はその日だけ。DisplayName: 非 null ならその表示名だけ (OrdinalIgnoreCase)。
/// </summary>
public sealed record RestoreQuery(string? Text, bool IncludeCurrent, DateOnly? Day, string? DisplayName);

public static class RestoreFilter
{
    public static IReadOnlyList<RestoreEntry> Apply(IReadOnlyList<RestoreEntry> all, RestoreQuery q)
    {
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(q);
        var text = string.IsNullOrWhiteSpace(q.Text) ? null : q.Text;
        return all.Where(Matches).ToList();

        bool Matches(RestoreEntry e)
        {
            if (e.IsCurrent)
            {
                if (!q.IncludeCurrent)
                    return false;
            }
            else if (q.Day is { } day && e.Version != day)
            {
                return false;
            }
            if (q.DisplayName is not null && !string.Equals(e.DisplayName, q.DisplayName, StringComparison.OrdinalIgnoreCase))
                return false;
            if (text is not null
                && !e.FileName.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !e.RelativePath.Contains(text, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }
    }

    /// <summary>旧版の日付 (重複なし、新しい順)。</summary>
    public static IReadOnlyList<DateOnly> Days(IReadOnlyList<RestoreEntry> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return all.Where(e => e.Version is not null).Select(e => e.Version!.Value).Distinct().OrderDescending().ToList();
    }
}
