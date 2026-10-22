using TNDBackup.Core.Logging;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DailyFileLoggerTests
{
    [Fact]
    public void Info_WritesFixedFormatLine_Utf8NoBom()
    {
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 12, 34, 56);
        using (var log = new DailyFileLogger(dir, clock))
        {
            log.Info("run", "開始");
        }

        var path = Path.Combine(dir, "app-20261022.log");
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("2026-10-22 12:34:56 [INFO] run: 開始", File.ReadAllLines(path)[0]);
    }
}
