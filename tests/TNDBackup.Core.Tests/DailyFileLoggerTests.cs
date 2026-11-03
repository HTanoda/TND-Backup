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

    // 画面を出す起動のロガーが開いている間に、予約の実行 (別のプロセス) が同じ日次ログへ書けること。
    // 同じプロセスの 2 つのインスタンスで、ファイルを握り続けないことを確かめる。
    [Fact]
    public void TwoLoggers_SameDirectory_InterleavedWrites_AllLinesInOrder()
    {
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 8, 0, 0);
        using var a = new DailyFileLogger(dir, clock);
        using var b = new DailyFileLogger(dir, clock);

        a.Info("app", "A1");
        b.Info("headless", "B1");
        a.Info("app", "A2");
        b.Info("headless", "B2");

        var lines = File.ReadAllLines(Path.Combine(dir, "app-20261022.log"));
        Assert.Equal(
            [
                "2026-10-22 08:00:00 [INFO] app: A1",
                "2026-10-22 08:00:00 [INFO] headless: B1",
                "2026-10-22 08:00:00 [INFO] app: A2",
                "2026-10-22 08:00:00 [INFO] headless: B2",
            ],
            lines);
    }

    [Fact]
    public void LiveLoggerThatHasWritten_DoesNotHoldTheFile()
    {
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 8, 0, 0);
        var path = Path.Combine(dir, "app-20261022.log");
        using var a = new DailyFileLogger(dir, clock);
        a.Info("app", "A1");

        // a は生きていて書いたあと。誰とも共有しない開き方が通るなら、a はハンドルを持っていない。
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
        }

        using var b = new DailyFileLogger(dir, clock);
        Assert.Equal(path, b.TryError("headless", "B1"));

        Assert.Equal(
            ["2026-10-22 08:00:00 [INFO] app: A1", "2026-10-22 08:00:00 [ERROR] headless: B1"],
            File.ReadAllLines(path));
    }

    [Fact]
    public void FileHeldExclusivelyByOthers_GivesUpAndReturnsNull()
    {
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 8, 0, 0);
        var path = Path.Combine(dir, "app-20261022.log");
        File.WriteAllText(path, "");
        using var log = new DailyFileLogger(dir, clock);

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(log.TryError("headless", "書けない"));
        }

        // 握りが外れたら次の行は書ける (失敗で書けなくならない)。
        Assert.Equal(path, log.TryError("headless", "書ける"));
        Assert.Equal(["2026-10-22 08:00:00 [ERROR] headless: 書ける"], File.ReadAllLines(path));
    }

    [Fact]
    public void Error_WithException_WritesDetailLines_AndRollsOverByDate()
    {
        var dir = TestDir.New();
        var now = new DateTime(2026, 10, 22, 23, 59, 59);
        using var log = new DailyFileLogger(dir, () => now);

        log.Error("run", "失敗", new InvalidOperationException("中身"));
        now = new DateTime(2026, 10, 23, 0, 0, 1);
        log.Info("run", "翌日");

        var first = File.ReadAllLines(Path.Combine(dir, "app-20261022.log"));
        Assert.Equal("2026-10-22 23:59:59 [ERROR] run: 失敗", first[0]);
        Assert.Equal($"    HResult: 0x{new InvalidOperationException().HResult:X8}", first[1]);
        Assert.Contains(first, l => l.Contains("InvalidOperationException: 中身", StringComparison.Ordinal));
        Assert.Equal(["2026-10-23 00:00:01 [INFO] run: 翌日"], File.ReadAllLines(Path.Combine(dir, "app-20261023.log")));
    }

    [Fact]
    public void AfterDispose_WriteThrowsObjectDisposed()
    {
        var log = new DailyFileLogger(TestDir.New(), () => new DateTime(2026, 10, 22, 8, 0, 0));
        log.Dispose();
        Assert.Throws<ObjectDisposedException>(() => log.TryError("run", "閉じたあと"));
    }

    // 画面を出す起動と予約の実行 (別のプロセス) が同時に追記しても、行が欠けたり重なって壊れたりしないこと。
    // 別のインスタンスはロックを共有しないので、プロセスをまたぐ場合と同じ形になる。
    [Fact]
    public void ConcurrentWriters_LoseNoLines()
    {
        const int PerWriter = 200;
        var dir = TestDir.New();
        var clock = () => new DateTime(2026, 10, 22, 8, 0, 0);
        using var a = new DailyFileLogger(dir, clock);
        using var b = new DailyFileLogger(dir, clock);
        using var start = new Barrier(2);
        void Run(DailyFileLogger log, string module)
        {
            start.SignalAndWait();
            for (var i = 0; i < PerWriter; i++)
                log.Info(module, $"line {i:D3} " + new string('x', 80));
        }

        var ta = new Thread(() => Run(a, "app"));
        var tb = new Thread(() => Run(b, "headless"));
        ta.Start();
        tb.Start();
        ta.Join();
        tb.Join();

        var lines = File.ReadAllLines(Path.Combine(dir, "app-20261022.log"));
        var expected = new[] { "app", "headless" }
            .SelectMany(m => Enumerable.Range(0, PerWriter).Select(i => $"2026-10-22 08:00:00 [INFO] {m}: line {i:D3} " + new string('x', 80)))
            .Order(StringComparer.Ordinal);
        Assert.Equal(expected, lines.Order(StringComparer.Ordinal));
    }
}
