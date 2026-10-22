namespace TNDBackup.Core.Settings;

public sealed record DestinationSettings(string Path, Guid MarkerId);

/// <summary>
/// バックアップ元 1 件分の設定。リスト項目を持つため、値としての等価性
/// (リストの中身で比較) を自前で定義する (record 既定の等価性は参照比較になる)。
/// </summary>
public sealed record SourceSettings(
    Guid Id,
    string Path,
    string DisplayName,
    bool Enabled,
    IReadOnlyList<string> ExcludeDirNames,
    IReadOnlyList<string> ExcludePaths)
{
    public bool Equals(SourceSettings? other)
        => other is not null
           && Id == other.Id
           && Path == other.Path
           && DisplayName == other.DisplayName
           && Enabled == other.Enabled
           && ListEquals(ExcludeDirNames, other.ExcludeDirNames)
           && ListEquals(ExcludePaths, other.ExcludePaths);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Id);
        h.Add(Path);
        h.Add(DisplayName);
        h.Add(Enabled);
        foreach (var d in ExcludeDirNames ?? []) h.Add(d);
        foreach (var p in ExcludePaths ?? []) h.Add(p);
        return h.ToHashCode();
    }

    internal static bool ListEquals(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        => (a ?? []).SequenceEqual(b ?? []);
}

public sealed record BigChangeGuardSettings(double Ratio, int MinFiles);

public sealed record ScheduleSettings(string DailyAt, bool RunAtLogon, int MinHoursBetweenRuns);

public sealed record NotificationSettings(bool OnFailure, int OnDestinationMissingDays);

/// <summary>settings.json の中身。JSON のキーは camelCase。</summary>
public sealed record BackupSettings(
    int SchemaVersion,
    string Language,
    string Theme,
    DestinationSettings? Destination,
    IReadOnlyList<SourceSettings> Sources,
    int RetentionDays,
    int LogRetentionDays,
    BigChangeGuardSettings BigChangeGuard,
    ScheduleSettings Schedule,
    NotificationSettings Notifications)
{
    public static BackupSettings Default => new(
        SchemaVersion: 1,
        Language: "ja",
        Theme: "system",
        Destination: null,
        Sources: [],
        RetentionDays: 30,
        LogRetentionDays: 30,
        BigChangeGuard: new BigChangeGuardSettings(0.5, 100),
        Schedule: new ScheduleSettings("12:00", true, 20),
        Notifications: new NotificationSettings(true, 3));

    // Sources はリストなので、record 既定の参照比較ではなく中身で比較する。
    public bool Equals(BackupSettings? other)
        => other is not null
           && SchemaVersion == other.SchemaVersion
           && Language == other.Language
           && Theme == other.Theme
           && Equals(Destination, other.Destination)
           && (Sources ?? []).SequenceEqual(other.Sources ?? [])
           && RetentionDays == other.RetentionDays
           && LogRetentionDays == other.LogRetentionDays
           && Equals(BigChangeGuard, other.BigChangeGuard)
           && Equals(Schedule, other.Schedule)
           && Equals(Notifications, other.Notifications);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(SchemaVersion);
        h.Add(Language);
        h.Add(Theme);
        h.Add(Destination);
        foreach (var s in Sources ?? []) h.Add(s);
        h.Add(RetentionDays);
        h.Add(LogRetentionDays);
        h.Add(BigChangeGuard);
        h.Add(Schedule);
        h.Add(Notifications);
        return h.ToHashCode();
    }
}
