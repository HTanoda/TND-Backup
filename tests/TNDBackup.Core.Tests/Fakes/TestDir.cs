namespace TNDBackup.Core.Tests.Fakes;

/// <summary>%TEMP%\TNDBackup.Tests\&lt;GUID&gt; を作って返すテスト用ヘルパー。</summary>
public static class TestDir
{
    public static string New()
    {
        var path = Path.Combine(Path.GetTempPath(), "TNDBackup.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
