namespace TNDBackup.Core.Robocopy;

/// <summary>robocopy を 1 回実行して終了コードを返す。Core でプロセスを起動するのはここだけ。</summary>
public interface IRobocopyRunner
{
    Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct);
}
