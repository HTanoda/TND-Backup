using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Scheduling;

/// <summary>
/// Windows のタスク スケジューラ (Schedule.Service) を COM の遅延バインド (dynamic) で操作する。
/// NuGet の追加なしで動かすため、dynamic の使用はこのクラスの中だけに閉じる。
/// タスクはルート フォルダー (\) 直下に、現在のユーザーの対話トークン (権限昇格なし) で登録する。
/// タスク名の既定は TaskXml.TaskNameFor(Environment.UserName) (利用者ごと。同じ PC の別の利用者の予約と衝突しない)。
/// </summary>
/// <param name="taskName">タスク名。null なら利用者ごとの既定の名前 (統合テストは専用の名前を渡す)。</param>
public sealed class ComTaskScheduler(ILogger log, string? taskName = null) : ITaskScheduler
{
    const string Module = "scheduler";

    readonly string _taskName = taskName ?? TaskXml.TaskNameFor(Environment.UserName);

    /// <summary>GetTask / DeleteTask が「そのタスクは無い」と答えるときの HRESULT (ERROR_FILE_NOT_FOUND)。</summary>
    const int ErrorFileNotFound = unchecked((int)0x80070002);

    const int TaskCreateOrUpdate = 6;        // TASK_CREATE_OR_UPDATE
    const int TaskLogonInteractiveToken = 3; // TASK_LOGON_INTERACTIVE_TOKEN

    public ScheduledTaskStatus Query()
    {
        object? service = null, folder = null, task = null;
        try
        {
            service = Connect();
            folder = GetRootFolder(service);
            try
            {
                task = ((dynamic)folder).GetTask(_taskName);
            }
            catch (Exception e) when (IsNotFound(e))
            {
                // 「無い」と読むのは、スケジューラが明示的に「見つからない」と答えたときだけ。
                return new ScheduledTaskStatus(TaskStatusKind.NotRegistered, null, null, null);
            }

            dynamic t = task;
            string xml = t.Xml;
            DateTime nextRunTime = t.NextRunTime;
            return new ScheduledTaskStatus(TaskStatusKind.Registered, TaskXml.TryParse(xml), ToNextRun(nextRunTime), null);
        }
        catch (Exception e)
        {
            // 見に行けなかったことを「無い」に潰さない。登録の有無は分からないとして返す。
            log.Warn(Module, $"予約の状態を読み取れませんでした: {e.GetType().Name}: {e.Message}");
            return new ScheduledTaskStatus(TaskStatusKind.Unavailable, null, null, e.Message);
        }
        finally
        {
            Release(task);
            Release(folder);
            Release(service);
        }
    }

    public ScheduledTaskStatus Register(TaskDefinition d)
    {
        object? service = null, folder = null, registered = null;
        try
        {
            var userId = WindowsIdentity.GetCurrent().User!.Value;
            var xml = TaskXml.Build(d, userId);
            service = Connect();
            folder = GetRootFolder(service);
            registered = ((dynamic)folder).RegisterTask(
                _taskName, xml, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
        }
        catch (Exception e)
        {
            log.Error(Module, $"予約を登録できませんでした: {e.GetType().Name}: {e.Message}", e);
            throw new TaskSchedulerException("予約を登録できませんでした", e);
        }
        finally
        {
            Release(registered);
            Release(folder);
            Release(service);
        }

        // 登録の成功は受理でしかない。読み戻して、求めた内容と一致したときだけ「登録しました」とする。
        var status = Query();
        if (status.Kind != TaskStatusKind.Registered || status.Definition != d)
        {
            log.Error(Module, $"予約を登録しましたが、読み戻した内容が一致しません (状態: {status.Kind}, 定義: {(status.Definition is null ? "読めない" : "異なる")})");
            throw new TaskSchedulerException("予約を登録しましたが、読み戻した内容が一致しません");
        }

        log.Info(Module, $"予約を登録しました (毎日 {d.DailyAt.ToString("HH:mm", CultureInfo.InvariantCulture)}、サインイン時: {(d.RunAtLogon ? "あり" : "なし")})");
        return status;
    }

    public ScheduledTaskStatus Unregister()
    {
        object? service = null, folder = null;
        try
        {
            service = Connect();
            folder = GetRootFolder(service);
            try
            {
                ((dynamic)folder).DeleteTask(_taskName, 0);
            }
            catch (Exception e) when (IsNotFound(e))
            {
                // もともと無い。解除は冪等。
                return new ScheduledTaskStatus(TaskStatusKind.NotRegistered, null, null, null);
            }
        }
        catch (Exception e)
        {
            log.Error(Module, $"予約を解除できませんでした: {e.GetType().Name}: {e.Message}", e);
            throw new TaskSchedulerException("予約を解除できませんでした", e);
        }
        finally
        {
            Release(folder);
            Release(service);
        }

        // 削除の成功も受理でしかない。読み戻して、まだ在れば解除できていない。
        var status = Query();
        if (status.Kind == TaskStatusKind.Registered)
        {
            log.Error(Module, "予約の解除を要求しましたが、まだ登録されています");
            throw new TaskSchedulerException("予約の解除を要求しましたが、まだ登録されています");
        }

        if (status.Kind == TaskStatusKind.NotRegistered)
            log.Info(Module, "予約を解除しました");
        else
            log.Warn(Module, "予約の解除を要求しました (確認できず)");
        return status;
    }

    /// <summary>Schedule.Service を作って接続する。サービスが無い・止まっているときは例外 (呼び出し側で分類する)。</summary>
    static object Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        var service = Activator.CreateInstance(type)!;
        try
        {
            ((dynamic)service).Connect();
            return service;
        }
        catch
        {
            Release(service);
            throw;
        }
    }

    /// <summary>
    /// GetTask / DeleteTask の例外が「そのタスクは無い」(HRESULT 0x80070002) か。
    /// 実行時は COM の HRESULT を対応する .NET の例外に置き換えるので、0x80070002 は COMException ではなく
    /// FileNotFoundException として届く (.NET 10 で GetTask・DeleteTask の両方を実測)。型はその 2 つに限り、判定は HRESULT で行う。
    /// それ以外 (権限・サービス停止など) は「無い」と読まない。
    /// </summary>
    static bool IsNotFound(Exception e)
        => e is (COMException or FileNotFoundException) && e.HResult == ErrorFileNotFound;

    static object GetRootFolder(object service) => ((dynamic)service).GetFolder("\\");

    /// <summary>次回の起動予定。スケジューラは予定が無いとき 1899-12-30 を返すので、1900 年より前は null。</summary>
    static DateTimeOffset? ToNextRun(DateTime nextRunTime)
        => nextRunTime.Year < 1900
            ? null
            : new DateTimeOffset(DateTime.SpecifyKind(nextRunTime, DateTimeKind.Local));

    static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
            Marshal.FinalReleaseComObject(comObject);
    }
}
