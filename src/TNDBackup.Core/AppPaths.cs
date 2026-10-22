using System.Globalization;

namespace TNDBackup.Core;

/// <summary>アプリのデータ置き場 (設定・状態・ログ) のパスを一か所で決める。</summary>
public sealed class AppPaths
{
    public AppPaths(string dataRoot)
    {
        DataRoot = dataRoot;
    }

    /// <summary>%LOCALAPPDATA%\TND\TNDBackup</summary>
    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TND", "TNDBackup"));

    public string DataRoot { get; }
    public string SettingsPath => Path.Combine(DataRoot, "settings.json");
    public string StatePath => Path.Combine(DataRoot, "state.json");
    public string LogDir => Path.Combine(DataRoot, LogDirName);

    /// <summary>ログフォルダーの名前 (Retention.PurgeLogs はこの名前のフォルダーしか整理しない)。</summary>
    internal const string LogDirName = "logs";
    public string RobocopyLogDir => Path.Combine(LogDir, RobocopyLogDirName);

    /// <summary>ログフォルダー内の robocopy ログの置き場の名前 (Retention.PurgeLogs も同じ名前を見る)。</summary>
    internal const string RobocopyLogDirName = "robocopy";

    /// <summary>日次ログのファイル名 (app-yyyyMMdd.log)。和暦などの現在のカルチャに左右されない。</summary>
    public static string LogFileName(DateTime localNow)
        => $"app-{localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log";
}
