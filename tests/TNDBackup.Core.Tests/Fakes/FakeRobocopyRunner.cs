using System.Text;
using TNDBackup.Core.Robocopy;

namespace TNDBackup.Core.Tests.Fakes;

/// <summary>
/// robocopy の偽物。積んだ順に (終了コード, ログ行) を返す。
/// 呼ばれた引数を Calls に控え、/UNILOG: の先へログ行を UTF-16 LE (BOM 付き) で書く。
/// ログ行が null のときはファイルを書かない (ログが無い場合の確認用)。
/// </summary>
public sealed class FakeRobocopyRunner : IRobocopyRunner
{
    public Queue<(int ExitCode, string[]? LogLines)> Results { get; } = new();

    public List<IReadOnlyList<string>> Calls { get; } = new();

    public Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        Calls.Add(args.ToArray());
        if (Results.Count == 0)
            throw new InvalidOperationException("FakeRobocopyRunner: 積まれた結果がありません。");

        var (exitCode, logLines) = Results.Dequeue();
        if (logLines is not null)
        {
            var log = args.FirstOrDefault(a => a.StartsWith("/UNILOG:", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("FakeRobocopyRunner: /UNILOG: が引数にありません。");
            File.WriteAllLines(log["/UNILOG:".Length..], logLines, Encoding.Unicode);
        }
        return Task.FromResult(exitCode);
    }
}
