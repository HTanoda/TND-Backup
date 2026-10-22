using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Tests.Fakes;

/// <summary>
/// パスごとに ProbeDirectory の答えを決められる IFileSystemProbe。
/// 未設定のパスは実ファイルシステムの有無で Exists / Missing を返す (Unreachable は返さない)。
/// </summary>
public sealed class FakeFileSystemProbe : IFileSystemProbe
{
    private readonly Dictionary<string, DirectoryProbe> _answers = new(StringComparer.OrdinalIgnoreCase);

    public DirectoryProbe this[string path]
    {
        get => _answers[path];
        set => _answers[path] = value;
    }

    public DirectoryProbe ProbeDirectory(string path)
    {
        if (_answers.TryGetValue(path, out var answer)) return answer;
        // テスト用の二値の既定動作。製品コード (Core) では Directory.Exists を使わない。
        return Directory.Exists(path) ? DirectoryProbe.Exists : DirectoryProbe.Missing;
    }
}
