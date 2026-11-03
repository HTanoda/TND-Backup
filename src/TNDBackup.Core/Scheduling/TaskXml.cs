using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace TNDBackup.Core.Scheduling;

/// <summary>
/// 予約 (タスク スケジューラ) の定義 XML (タスク スキーマ 1.2) の組み立てと読み戻し。I/O はしない。
/// </summary>
public static class TaskXml
{
    /// <summary>タスク名の先頭 (ルート フォルダー直下に「TND Backup (利用者名)」で登録する)。</summary>
    public const string TaskNamePrefix = "TND Backup";

    static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// 利用者ごとのタスク名「TND Backup (利用者名)」。タスク スケジューラのルート フォルダーの名前空間は PC で 1 つだが、
    /// インストールと設定は利用者ごとなので、同じ PC の別の利用者と名前が衝突しないようにする。
    /// 利用者名にファイル名に使えない文字があれば _ に置き換える (Windows の利用者名に \ は入らないが念のため)。
    /// </summary>
    public static string TaskNameFor(string userName)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        var safe = string.Concat(userName.Select(c => Array.IndexOf(InvalidNameChars, c) >= 0 ? '_' : c));
        return $"{TaskNamePrefix} ({safe})";
    }

    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>
    /// 定義 XML を組み立てる。毎日の開始は固定日付 2026-01-01 に時刻を付けたもの
    /// (過去の開始でも毎日の予定は次回から効く)。時刻は InvariantCulture で整形する (和暦の PC 対策)。
    /// </summary>
    /// <param name="userId">実行するユーザー (SID)。</param>
    /// <exception cref="ArgumentException">DailyAt に秒 (または秒未満) がある (開始は分までしか書かないので、登録後の読み戻しが一致しなくなる)。</exception>
    public static string Build(TaskDefinition d, string userId)
    {
        if (d.DailyAt.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException($"予約の時刻は分単位で指定してください: {d.DailyAt.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture)}", nameof(d));

        var startBoundary = "2026-01-01T" + d.DailyAt.ToString("HH:mm", CultureInfo.InvariantCulture) + ":00";

        var triggers = new XElement(Ns + "Triggers",
            new XElement(Ns + "CalendarTrigger",
                new XElement(Ns + "StartBoundary", startBoundary),
                new XElement(Ns + "ScheduleByDay",
                    new XElement(Ns + "DaysInterval", 1))));
        if (d.RunAtLogon)
            triggers.Add(new XElement(Ns + "LogonTrigger",
                new XElement(Ns + "UserId", userId)));

        var exec = new XElement(Ns + "Exec", new XElement(Ns + "Command", d.ExePath));
        // 空の引数は要素ごと省く (読み戻しでは「無い」を空文字として読むので同じ定義になる)。
        if (d.Arguments.Length > 0)
            exec.Add(new XElement(Ns + "Arguments", d.Arguments));

        var doc = new XDocument(
            new XElement(Ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(Ns + "RegistrationInfo",
                    new XElement(Ns + "Description", "TND Backup の毎日のバックアップ")),
                triggers,
                new XElement(Ns + "Principals",
                    new XElement(Ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(Ns + "UserId", userId),
                        new XElement(Ns + "LogonType", "InteractiveToken"),
                        new XElement(Ns + "RunLevel", "LeastPrivilege"))),
                new XElement(Ns + "Settings",
                    new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(Ns + "DisallowStartIfOnBatteries", false),
                    new XElement(Ns + "StopIfGoingOnBatteries", false),
                    new XElement(Ns + "StartWhenAvailable", true),
                    new XElement(Ns + "RunOnlyIfNetworkAvailable", false),
                    new XElement(Ns + "WakeToRun", false),
                    new XElement(Ns + "Enabled", true),
                    new XElement(Ns + "Hidden", false),
                    new XElement(Ns + "ExecutionTimeLimit", "PT6H")),
                new XElement(Ns + "Actions",
                    new XAttribute("Context", "Author"),
                    exec)));

        return doc.ToString();
    }

    /// <summary>
    /// 定義 XML を読み戻す。XML として読めない、CalendarTrigger が無い、その開始時刻が読めない、
    /// Exec/Command が無いときは null。有効な LogonTrigger (Enabled が省略または true) の有無で RunAtLogon を決める。
    /// Build と同じ働きをしない定義も null (= 定義として一致しない): タスクが無効 (Settings/Enabled が true でない)、
    /// 毎日でない (ScheduleByDay が無い、DaysInterval が 1 でない)、CalendarTrigger が無効 (Enabled が false)。
    /// Enabled と DaysInterval の省略はスキーマの既定 (有効・1) として読む。
    /// </summary>
    public static TaskDefinition? TryParse(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (XmlException) { return null; }

        var settingsEnabled = doc.Root?.Element(Ns + "Settings")?.Element(Ns + "Enabled");
        if (settingsEnabled is not null && ReadBoolean(settingsEnabled.Value) != true)
            return null;

        var calendar = doc.Descendants(Ns + "CalendarTrigger").FirstOrDefault();
        if (calendar is null)
            return null;
        var triggerEnabled = calendar.Element(Ns + "Enabled");
        if (triggerEnabled is not null && ReadBoolean(triggerEnabled.Value) != true)
            return null;
        var byDay = calendar.Element(Ns + "ScheduleByDay");
        if (byDay is null)
            return null;
        var interval = byDay.Element(Ns + "DaysInterval");
        if (interval is not null && interval.Value.Trim() != "1")
            return null;
        if (!TryParseTimeOfDay(calendar.Element(Ns + "StartBoundary")?.Value, out var dailyAt))
            return null;

        var exec = doc.Descendants(Ns + "Exec").FirstOrDefault();
        var command = exec?.Element(Ns + "Command")?.Value;
        if (string.IsNullOrWhiteSpace(command))
            return null;
        var arguments = exec!.Element(Ns + "Arguments")?.Value ?? "";

        // 無効にされた LogonTrigger (Enabled が true でない) はサインイン時に動かないので数えない。省略は有効 (スキーマの既定)。
        var runAtLogon = doc.Descendants(Ns + "LogonTrigger").Any(t =>
            t.Element(Ns + "Enabled") is not { } enabled || ReadBoolean(enabled.Value) == true);
        return new TaskDefinition(command, arguments, dailyAt, runAtLogon);
    }

    /// <summary>xs:boolean ("true" / "false" / "1" / "0") を読む。それ以外は null。</summary>
    static bool? ReadBoolean(string value)
        => value.Trim() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => null,
        };

    /// <summary>
    /// StartBoundary (例: 2026-01-01T12:00:00) の時刻の部分だけを読む。日付・時差の表記は見ない
    /// (毎日の予定にとって意味があるのは時刻だけで、時差付きの表記を現地時刻へ換算させないため)。
    /// </summary>
    static bool TryParseTimeOfDay(string? startBoundary, out TimeOnly time)
    {
        time = default;
        if (startBoundary is null)
            return false;
        var t = startBoundary.IndexOf('T');
        if (t < 0)
            return false;
        var rest = startBoundary[(t + 1)..];
        if (rest.Length >= 8 && TimeOnly.TryParseExact(rest[..8], "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return true;
        return rest.Length >= 5 && TimeOnly.TryParseExact(rest[..5], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
}
