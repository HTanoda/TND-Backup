using TNDBackup.Core.Destination;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DestinationMarkerTests
{
    [Fact]
    public void Create_ThenVerify_Ok_AndAddMachine()
    {
        var root = TestDir.New();
        var m = DestinationMarker.Create(root, "PC-A", "0.1.0");
        Assert.True(File.Exists(Path.Combine(root, ".tndbackup", "marker.json")));
        Assert.Equal(MarkerVerification.Ok, DestinationMarker.Verify(root, m.Id));
        DestinationMarker.AddMachine(root, "PC-B");
        Assert.Equal(new[] { "PC-A", "PC-B" }, DestinationMarker.TryRead(root)!.Machines);
    }

    [Fact] public void Verify_NoMarker_Missing() => Assert.Equal(MarkerVerification.Missing, DestinationMarker.Verify(TestDir.New(), Guid.NewGuid()));

    [Fact]
    public void Verify_OtherId_Mismatch()
    {
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        Assert.Equal(MarkerVerification.Mismatch, DestinationMarker.Verify(root, Guid.NewGuid()));
    }

    [Fact]
    public void Create_WritesSpecFields_InCamelCase()
    {
        var root = TestDir.New();
        var m = DestinationMarker.Create(root, "PC-A", "0.1.0");
        var json = File.ReadAllText(DestinationMarker.PathFor(root));
        Assert.Contains($"\"id\": \"{m.Id}\"", json);
        Assert.Contains("\"createdAt\"", json);
        Assert.Contains("\"createdBy\": \"PC-A\"", json);
        Assert.Contains("\"appVersion\": \"0.1.0\"", json);
        Assert.Contains("\"machines\"", json);

        var read = DestinationMarker.TryRead(root)!;
        Assert.Equal(m.Id, read.Id);
        Assert.Equal(new[] { "PC-A" }, read.Machines);
    }

    [Fact]
    public void Create_RefusesToOverwriteExistingMarker()
    {
        // 他の PC がつないでいる保存先の目印を作り直すと、その PC の照合が不一致になる。
        var root = TestDir.New();
        var first = DestinationMarker.Create(root, "PC-A", "0.1.0");
        var before = File.ReadAllBytes(DestinationMarker.PathFor(root));
        Assert.Throws<MarkerExistsException>(() => DestinationMarker.Create(root, "PC-B", "0.1.0"));
        Assert.Equal(before, File.ReadAllBytes(DestinationMarker.PathFor(root)));
        Assert.Equal(first.Id, DestinationMarker.TryRead(root)!.Id);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    public void Create_RefusesToOverwriteCorruptMarker(string content)
    {
        // 照合できない目印でも上書きしない (排他作成)。
        var root = TestDir.New();
        WriteMarker(root, content);
        Assert.Throws<MarkerExistsException>(() => DestinationMarker.Create(root, "PC-A", "0.1.0"));
        Assert.Equal(content, File.ReadAllText(DestinationMarker.PathFor(root)));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ \"id\": \"00000000-0000-0000-0000-000000000000\", \"machines\": [\"PC-A\"] }")]
    public void TryRead_UncheckableMarker_ThrowsCorrupt_AndVerifyIsMismatch(string content)
    {
        var root = TestDir.New();
        WriteMarker(root, content);
        Assert.Throws<MarkerCorruptException>(() => DestinationMarker.TryRead(root));
        Assert.Equal(MarkerVerification.Mismatch, DestinationMarker.Verify(root, Guid.NewGuid()));
        Assert.Equal(MarkerVerification.Mismatch, DestinationMarker.Verify(root, Guid.Empty));
    }

    [Fact]
    public void Verify_EmptyExpectedId_Mismatch()
    {
        // markerId を省いた手書きの settings (Guid.Empty) では書き込みを許さない。
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        Assert.Equal(MarkerVerification.Mismatch, DestinationMarker.Verify(root, Guid.Empty));
    }

    [Fact]
    public void Matches_BothEmpty_False()
    {
        // TryRead が id の無い目印を弾くより手前の、照合そのものの規則を固定する。
        var empty = new MarkerFile(Guid.Empty, DateTimeOffset.Now, "PC-A", "0.1.0", ["PC-A"]);
        Assert.False(DestinationMarker.Matches(empty, Guid.Empty));
        var id = Guid.NewGuid();
        Assert.True(DestinationMarker.Matches(empty with { Id = id }, id));
    }

    private static void WriteMarker(string root, string content)
    {
        Directory.CreateDirectory(Path.Combine(root, DestinationMarker.DirName));
        File.WriteAllText(DestinationMarker.PathFor(root), content);
    }

    [Fact]
    public void AddMachine_IsIdempotent_IgnoringCase()
    {
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        DestinationMarker.AddMachine(root, "PC-B");
        DestinationMarker.AddMachine(root, "pc-b");
        DestinationMarker.AddMachine(root, "PC-A");
        Assert.Equal(new[] { "PC-A", "PC-B" }, DestinationMarker.TryRead(root)!.Machines);
    }

    [Fact]
    public void AddMachine_KeepsIdAndCreationFields()
    {
        var root = TestDir.New();
        var m = DestinationMarker.Create(root, "PC-A", "0.1.0");
        DestinationMarker.AddMachine(root, "PC-B");
        var read = DestinationMarker.TryRead(root)!;
        Assert.Equal(m.Id, read.Id);
        Assert.Equal(m.CreatedAt, read.CreatedAt);
        Assert.Equal("PC-A", read.CreatedBy);
        Assert.Equal("0.1.0", read.AppVersion);
    }

    [Fact]
    public void AddMachine_NoMarker_Throws()
        => Assert.Throws<InvalidOperationException>(() => DestinationMarker.AddMachine(TestDir.New(), "PC-A"));

    [Fact]
    public void TryRead_UnreadableMarker_Throws_NotNull()
    {
        // 「読めなかった」を「目印が無い」に潰さない。marker.json の位置にフォルダーを置くと
        // 読み取りは UnauthorizedAccessException になる。
        var root = TestDir.New();
        Directory.CreateDirectory(DestinationMarker.PathFor(root));
        Assert.Throws<UnauthorizedAccessException>(() => DestinationMarker.TryRead(root));
    }
}
