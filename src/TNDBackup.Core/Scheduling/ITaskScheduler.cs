namespace TNDBackup.Core.Scheduling;

/// <summary>予約の状態の種類。</summary>
public enum TaskStatusKind
{
    /// <summary>登録されている (内容は Definition。読めない形なら Definition は null)。</summary>
    Registered,

    /// <summary>登録されていない (スケジューラが「見つからない」と答えたときだけ)。</summary>
    NotRegistered,

    /// <summary>スケジューラに問い合わせられなかった (サービス停止など)。登録の有無は分からない。</summary>
    Unavailable,
}

/// <summary>
/// 予約の状態。
/// </summary>
/// <param name="Definition">Registered のとき、読み戻した定義。読めない形なら null。</param>
/// <param name="NextRun">次回の起動予定。予定が無いとき・Registered 以外では null。</param>
/// <param name="Error">Unavailable のときの理由 (例外のメッセージ)。</param>
public sealed record TaskStatus(TaskStatusKind Kind, TaskDefinition? Definition, DateTimeOffset? NextRun, string? Error);

/// <summary>予約 (タスク スケジューラ) の登録・読み戻し・解除。</summary>
public interface ITaskScheduler
{
    /// <summary>今の予約の状態を読む。例外は投げず、問い合わせられなければ Unavailable を返す。</summary>
    TaskStatus Query();

    /// <summary>
    /// 予約を登録 (または上書き) し、読み戻して内容が一致したときだけ Registered を返す。
    /// 登録に失敗したとき、読み戻した内容が一致しないときは TaskSchedulerException。
    /// </summary>
    TaskStatus Register(TaskDefinition d);

    /// <summary>
    /// 予約を解除し、読み戻した状態を返す。もともと無ければそのまま NotRegistered (冪等)。
    /// 解除に失敗したとき、解除を求めたのにまだ登録されているときは TaskSchedulerException。
    /// </summary>
    TaskStatus Unregister();
}
