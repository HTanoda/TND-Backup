using System.Globalization;
using System.Text.Json;

namespace TNDBackup.Core.Settings;

/// <summary>settings.json が壊れていて読めないときに投げる。InnerException に元の例外。</summary>
public sealed class SettingsLoadException : Exception
{
    public SettingsLoadException(string message, Exception? inner) : base(message, inner) { }
}

public static class SettingsStore
{
    /// <summary>
    /// 読み込んで Clamp を通して返す。ファイルが無ければ Default。
    /// 壊れていれば SettingsLoadException (InnerException = 元の例外)。
    /// </summary>
    public static BackupSettings Load(string path)
    {
        BackupSettings? s;
        try
        {
            s = JsonFile.Read<BackupSettings>(path);
        }
        catch (JsonException e)
        {
            throw new SettingsLoadException($"設定ファイルを読み込めませんでした: {path}", e);
        }
        // ファイルが無い (Read が default を返す) ときと、中身が JSON の null のときは既定値。
        return Clamp(s ?? BackupSettings.Default);
    }

    public static void Save(string path, BackupSettings s)
        => JsonFile.WriteAtomic(path, s);

    /// <summary>どこから来た値でも、読み手が範囲内だけを見られるように直す。</summary>
    public static BackupSettings Clamp(BackupSettings s)
    {
        var d = BackupSettings.Default;
        var guard = s.BigChangeGuard ?? d.BigChangeGuard;
        var schedule = s.Schedule ?? d.Schedule;
        var notifications = s.Notifications ?? d.Notifications;

        var ratio = double.IsNaN(guard.Ratio) ? d.BigChangeGuard.Ratio : Math.Clamp(guard.Ratio, 0.0, 1.0);

        var sources = (s.Sources ?? [])
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.Path) && !string.IsNullOrWhiteSpace(x.DisplayName))
            .Select(x => x with
            {
                ExcludeDirNames = x.ExcludeDirNames ?? [],
                ExcludePaths = x.ExcludePaths ?? [],
            })
            .ToList();

        return s with
        {
            SchemaVersion = s.SchemaVersion <= 0 ? d.SchemaVersion : s.SchemaVersion,
            Language = string.IsNullOrWhiteSpace(s.Language) ? d.Language : s.Language,
            Theme = string.IsNullOrWhiteSpace(s.Theme) ? d.Theme : s.Theme,
            Sources = sources,
            RetentionDays = Math.Clamp(s.RetentionDays, 1, 365),
            LogRetentionDays = Math.Clamp(s.LogRetentionDays, 1, 365),
            BigChangeGuard = new BigChangeGuardSettings(ratio, Math.Max(0, guard.MinFiles)),
            Schedule = schedule with
            {
                DailyAt = IsValidTime(schedule.DailyAt) ? schedule.DailyAt : d.Schedule.DailyAt,
                MinHoursBetweenRuns = Math.Clamp(schedule.MinHoursBetweenRuns, 0, 168),
            },
            Notifications = notifications with
            {
                OnDestinationMissingDays = Math.Clamp(notifications.OnDestinationMissingDays, 1, 30),   // 画面と同じ範囲
            },
        };
    }

    private static bool IsValidTime(string? text)
        => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
