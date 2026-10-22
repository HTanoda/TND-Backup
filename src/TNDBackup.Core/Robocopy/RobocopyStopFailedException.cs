namespace TNDBackup.Core.Robocopy;

/// <summary>
/// 取り消しで robocopy を止めようとしたが、待ち時間内に終了を確かめられなかった。
/// robocopy がまだ動いている可能性があるので、取り消しが済んだ (OperationCanceledException) とは扱わない。
/// </summary>
public sealed class RobocopyStopFailedException : Exception
{
    public RobocopyStopFailedException(string message, Exception? inner)
        : base(message, inner)
    {
    }
}
