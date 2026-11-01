namespace TNDBackup.Core.Scheduling;

/// <summary>予約の登録・解除ができなかった、または読み戻した内容が求めたものと違ったことを表す。</summary>
public sealed class TaskSchedulerException(string message, Exception? inner = null) : Exception(message, inner);
