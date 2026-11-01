using TNDBackup.Core.Notifications;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Headless;

/// <summary>通知 (Alert) をトーストの見出しと本文にする (I/O はしない)。理由の文は ReportText と同じ文を使う。</summary>
public static class ToastText
{
    /// <param name="report">SourcesSkipped の理由の文に使う (対象ごとの Skip)。SetupProblem の理由の補足 (SettingsIssue) にも使う。</param>
    /// <param name="settings">NoDestinationConfigured の「未設定」と「正しくない」の言い分けに使う。</param>
    // 既定の腕 (_) は書かない: AlertKind に値を足したら、文言の書き忘れをビルドで止める (CS8509)。
    public static (string Title, string Body) For(Alert a, RunReport report, BackupSettings settings) => a.Kind switch
    {
        AlertKind.Failed => (
            "バックアップに失敗しました",
            $"{Names(a)} が失敗しました。アプリを開いて結果を確認してください"),
        AlertKind.GuardBlocked => (
            "変更が大きすぎるため止めました",
            $"{Names(a)} の変更が大きすぎます。元フォルダーを確かめてから、状態画面の『このまま実行』で続けてください"),
        AlertKind.SetupProblem => (
            "バックアップを実行できません",
            ReportText.NotRunText(a.Reason, report.SettingsIssue, settings)),
        AlertKind.DestinationMissing => (
            "保存先が見つかりません",
            $"{a.Days} 日間、保存先に届いていません。外付けドライブや NAS の接続を確かめてください"),
        AlertKind.SourcesSkipped => (
            "バックアップされていない対象があります",
            $"{Names(a)} は {a.Days} 回続けてバックアップされていません ({SkipReasons(a, report)})"),
    };

    private static string Names(Alert a) => string.Join("、", a.DisplayNames);

    // 通知に入れた対象の、この実行での飛ばした理由。理由が違う対象が混ざれば、重複を除いて並べる。
    private static string SkipReasons(Alert a, RunReport report)
        => string.Join("、", report.Sources
            .Where(s => a.DisplayNames.Contains(s.DisplayName, StringComparer.OrdinalIgnoreCase))
            .Select(s => s.Skip)
            .Distinct()
            .Select(ReportText.SkipText));
}
