using System.Globalization;
using TNDBackup.Core.Sources;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 画面に出すサイズと日時の書式。サイズは画面なし実行の報告 (<see cref="ReportText.Size"/>) と同じ書式。
/// 日時は表示だけなので利用者のカルチャ (CurrentCulture) で書く (ファイル名・ログの日付は InvariantCulture、ここでは扱わない)。
/// UI スレッドで呼ぶこと (文言を resw から引く)。
/// </summary>
internal static class Formatters
{
    public static string Size(long bytes) => ReportText.Size(bytes);

    /// <summary>概算サイズ。時間切れで数え切れなかったときは「X 以上」。</summary>
    public static string SizeEstimate(FolderSizeEstimate estimate) => estimate.Truncated
        ? string.Format(CultureInfo.CurrentCulture, Strings.Get("Size_AtLeast"), Size(estimate.Bytes))
        : Size(estimate.Bytes);

    /// <summary>日時 (年月日と時分)。</summary>
    public static string DateTime(DateTimeOffset value)
        => value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>毎日の時刻 (24 時間制の HH:mm)。</summary>
    public static string TimeOfDay(TimeOnly value)
        => value.ToString("HH:mm", CultureInfo.InvariantCulture);
}
