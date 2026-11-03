using System.Globalization;
using System.Xml.Linq;
using TNDBackup.Core.Scheduling;

namespace TNDBackup.Core.Tests;

/// <summary>予約 (タスク スケジューラ) の定義 XML の組み立てと読み戻し (TaskXml)。</summary>
public class TaskXmlTests
{
    static readonly TaskDefinition D = new(@"C:\Users\u\AppData\Local\Programs\TND Backup\TNDBackup.exe", "--run", new TimeOnly(12, 0), true);

    [Fact]
    public void Build_ThenTryParse_RoundTrips()
        => Assert.Equal(D, TaskXml.TryParse(TaskXml.Build(D, "S-1-5-21-1-2-3-1001")));

    [Fact]
    public void Build_HasRequiredSettings()
    {
        var x = XDocument.Parse(TaskXml.Build(D, "S-1-5-21-1-2-3-1001"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var s = x.Root!.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", s.Element(ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("false", s.Element(ns + "DisallowStartIfOnBatteries")!.Value);
        Assert.Equal("false", s.Element(ns + "StopIfGoingOnBatteries")!.Value);
        Assert.Equal("true", s.Element(ns + "StartWhenAvailable")!.Value);
        Assert.Equal("PT6H", s.Element(ns + "ExecutionTimeLimit")!.Value);
        var p = x.Root.Element(ns + "Principals")!.Element(ns + "Principal")!;
        Assert.Equal("InteractiveToken", p.Element(ns + "LogonType")!.Value);
        Assert.Equal("LeastPrivilege", p.Element(ns + "RunLevel")!.Value);
        Assert.Equal("2026-01-01T12:00:00", x.Descendants(ns + "CalendarTrigger").Single().Element(ns + "StartBoundary")!.Value);
    }

    [Fact]
    public void Build_WithoutRunAtLogon_HasNoLogonTrigger()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Empty(XDocument.Parse(TaskXml.Build(D with { RunAtLogon = false }, "S-1-5-21-1")).Descendants(ns + "LogonTrigger"));
    }

    [Fact]
    public void Build_UsesInvariantTime_UnderJapaneseCalendar()
    {
        // CurrentCulture はこのスレッドだけの値だが、他のテストに残さないよう必ず戻す。
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
            Assert.Contains("2026-01-01T03:05:00", TaskXml.Build(D with { DailyAt = new TimeOnly(3, 5) }, "S-1-5-21-1"));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Theory] [InlineData("<Task/>")] [InlineData("not xml")]
    public void TryParse_Garbage_ReturnsNull(string xml) => Assert.Null(TaskXml.TryParse(xml));

    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Build した XML を書き換えて読み戻す (タスク スケジューラ側で変えられた定義)。</summary>
    static TaskDefinition? ParseEdited(Action<XDocument> edit)
    {
        var x = XDocument.Parse(TaskXml.Build(D, "S-1-5-21-1"));
        edit(x);
        return TaskXml.TryParse(x.ToString());
    }

    // 利用者がタスク スケジューラで無効にした予約は、登録済みの定義と一致しない (実行されない)。
    [Fact]
    public void TryParse_DisabledTask_ReturnsNull()
        => Assert.Null(ParseEdited(x => x.Root!.Element(Ns + "Settings")!.Element(Ns + "Enabled")!.Value = "false"));

    [Fact]
    public void TryParse_DaysInterval2_ReturnsNull()
        => Assert.Null(ParseEdited(x => x.Descendants(Ns + "DaysInterval").Single().Value = "2"));

    [Fact]
    public void TryParse_DisabledCalendarTrigger_ReturnsNull()
        => Assert.Null(ParseEdited(x => x.Descendants(Ns + "CalendarTrigger").Single().Add(new XElement(Ns + "Enabled", "false"))));

    // スキーマの既定 (省略時) は有効・1 日ごと。省略された定義は一致として読む。
    [Fact]
    public void TryParse_EnabledAndDaysIntervalOmitted_ReadsAsDaily()
        => Assert.Equal(D, ParseEdited(x =>
        {
            x.Root!.Element(Ns + "Settings")!.Element(Ns + "Enabled")!.Remove();
            x.Descendants(Ns + "DaysInterval").Single().Remove();
        }));

    // サインイン時の起動をタスク スケジューラで無効にした予約は「サインイン時あり」と読まない。
    [Theory]
    [InlineData("false")]
    [InlineData("0")]
    public void TryParse_DisabledLogonTrigger_ReadsAsNoRunAtLogon(string enabled)
        => Assert.Equal(D with { RunAtLogon = false },
            ParseEdited(x => x.Descendants(Ns + "LogonTrigger").Single().Add(new XElement(Ns + "Enabled", enabled))));

    [Fact]
    public void TryParse_ExplicitlyEnabledLogonTrigger_ReadsAsRunAtLogon()
        => Assert.Equal(D, ParseEdited(x => x.Descendants(Ns + "LogonTrigger").Single().Add(new XElement(Ns + "Enabled", "true"))));

    // 無効なものと有効なものが混ざっていれば、有効なものがあるので「サインイン時あり」。
    [Fact]
    public void TryParse_OneDisabledAndOneEnabledLogonTrigger_ReadsAsRunAtLogon()
        => Assert.Equal(D, ParseEdited(x =>
        {
            var logon = x.Descendants(Ns + "LogonTrigger").Single();
            var disabled = new XElement(logon);
            disabled.Add(new XElement(Ns + "Enabled", "false"));
            logon.AddBeforeSelf(disabled);
        }));

    [Fact]
    public void Build_ThenTryParse_RoundTrips_WithoutRunAtLogon()
        => Assert.Equal(D with { RunAtLogon = false }, TaskXml.TryParse(TaskXml.Build(D with { RunAtLogon = false }, "S-1-5-21-1")));

    // 予約の名前は利用者ごと (同じ PC の別の利用者の予約を上書き・削除しない)。
    [Fact]
    public void TaskNameFor_IsPerUser()
    {
        Assert.Equal("TND Backup (taro)", TaskXml.TaskNameFor("taro"));
        Assert.NotEqual(TaskXml.TaskNameFor("taro"), TaskXml.TaskNameFor("hanako"));
    }

    [Theory]
    [InlineData(@"a\b", "TND Backup (a_b)")]
    [InlineData("a/b:c*d?e\"f<g>h|i", "TND Backup (a_b_c_d_e_f_g_h_i)")]
    [InlineData("山田 太郎", "TND Backup (山田 太郎)")]
    public void TaskNameFor_ReplacesInvalidFileNameChars(string userName, string expected)
        => Assert.Equal(expected, TaskXml.TaskNameFor(userName));

    // 予約の開始は分までしか書かない。秒のある時刻を受けると、登録してから読み戻しが一致しなくなる。
    [Fact]
    public void Build_DailyAtWithSeconds_Throws()
        => Assert.Throws<ArgumentException>(() => TaskXml.Build(D with { DailyAt = new TimeOnly(12, 0, 30) }, "S-1-5-21-1"));
}
