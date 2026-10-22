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
    bool Enabled = true,
    IReadOnlyList<string> ExcludeDirNames = null!,
    IReadOnlyList<string> ExcludePaths = null!)
{
    // 既定値付きなのは、手書き JSON でキーを省いたときに型既定値 (false / null) ではなく
    // 仕様の既定値で読むため (System.Text.Json は ctor の既定値を使う)。
    // リストの null! は「省略」の目印で、SettingsStore.Clamp が空リストにする。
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

// 以下の既定値付き引数は、省略されたキーを仕様の既定値で読むためのもの (SourceSettings と同じ理由)。
public sealed record BigChangeGuardSettings(double Ratio = 0.5, int MinFiles = 100);

public sealed record ScheduleSettings(string DailyAt = "12:00", bool RunAtLogon = true, int MinHoursBetweenRuns = 20);

public sealed record NotificationSettings(bool OnFailure = true, int OnDestinationMissingDays = 3);

/// <summary>
/// settings.json の中身。JSON のキーは camelCase。
/// Sources / BigChangeGuard / Schedule / Notifications の null! は「省略」の目印で、
/// SettingsStore.Clamp が空リスト・既定値に置き換える。
/// </summary>
public sealed record BackupSettings(
    int SchemaVersion = 1,
    string Language = "ja",
    string Theme = "system",
    DestinationSettings? Destination = null,
    IReadOnlyList<SourceSettings> Sources = null!,
    int RetentionDays = 30,
    int LogRetentionDays = 30,
    BigChangeGuardSettings BigChangeGuard = null!,
    ScheduleSettings Schedule = null!,
    NotificationSettings Notifications = null!)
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
