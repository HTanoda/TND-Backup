using System.Globalization;

namespace TNDBackup.Core.Tests;

public class AppPathsTests
{
    [Fact]
    public void LogFileName_UsesInvariantGregorianDate()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            var jaJp = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
            CultureInfo.CurrentCulture = jaJp;
            Assert.Equal("app-20261022.log", AppPaths.LogFileName(new DateTime(2026, 10, 22, 9, 0, 0)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Paths_AreUnderDataRoot()
    {
        var p = new AppPaths(@"C:\x\data");
        Assert.Equal(@"C:\x\data\settings.json", p.SettingsPath);
        Assert.Equal(@"C:\x\data\state.json", p.StatePath);
        Assert.Equal(@"C:\x\data\logs", p.LogDir);
        Assert.Equal(@"C:\x\data\logs\robocopy", p.RobocopyLogDir);
    }
}
