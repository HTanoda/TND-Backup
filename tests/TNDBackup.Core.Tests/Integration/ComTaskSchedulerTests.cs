using TNDBackup.Core.Logging;
using TNDBackup.Core.Scheduling;

namespace TNDBackup.Core.Tests.Integration;

/// <summary>
/// 実際のタスク スケジューラ (Schedule.Service) に、名前の重ならない試験用のタスクを登録して読み戻し、解除する。
/// 中身は cmd.exe /c exit 0 なので実行されても害はない。finally で必ず消す。
/// </summary>
[Trait("Category", "Integration")]
public class ComTaskSchedulerTests
{
    [Fact]
    public void Register_Query_Unregister_RoundTrip()
    {
        var name = "TND Backup Test " + Guid.NewGuid().ToString("N");
        var s = new ComTaskScheduler(new NullLogger(), name);
        var d = new TaskDefinition(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0", new TimeOnly(4, 30), false);
        try
        {
            Assert.Equal(TaskStatusKind.NotRegistered, s.Query().Kind);
            var reg = s.Register(d);
            Assert.Equal(TaskStatusKind.Registered, reg.Kind);
            Assert.Equal(d, reg.Definition);
            Assert.NotNull(reg.NextRun);
            Assert.Equal(TaskStatusKind.NotRegistered, s.Unregister().Kind);
            Assert.Equal(TaskStatusKind.NotRegistered, s.Query().Kind);
            // 冪等: 無いタスクの解除は DeleteTask の「見つからない」を NotRegistered と読む (例外にしない)。
            Assert.Equal(TaskStatusKind.NotRegistered, s.Unregister().Kind);
        }
        finally { try { s.Unregister(); } catch { } }
    }
}
