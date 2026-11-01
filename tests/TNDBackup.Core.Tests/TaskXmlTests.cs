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
}
