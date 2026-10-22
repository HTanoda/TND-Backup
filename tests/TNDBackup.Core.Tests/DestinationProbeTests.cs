using TNDBackup.Core.Destination;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class DestinationProbeTests
{
    [Fact]
    public void Check_Unreachable_WhenProbeSaysSo()
    {
        var fs = new FakeFileSystemProbe { [@"Z:\nas\TND Backup"] = DirectoryProbe.Unreachable };
        var c = new DestinationProbe(fs).Check(new DestinationSettings(@"Z:\nas\TND Backup", Guid.NewGuid()));
        Assert.Equal(DestinationStatus.Unreachable, c.Status);
    }

    [Fact]
    public void Check_MarkerMismatch_WhenIdDiffers()
    {
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.NewGuid()));
        Assert.Equal(DestinationStatus.MarkerMismatch, c.Status);
    }

    [Fact]
    public void Check_Ok_ReturnsMarkerAndFreeSpace()
    {
        var root = TestDir.New();
        var m = DestinationMarker.Create(root, "PC-A", "0.1.0");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, m.Id));
        Assert.Equal(DestinationStatus.Ok, c.Status);
        Assert.Equal(m.Id, c.Marker!.Id);
        Assert.True(c.FreeBytes > 0);
    }

    [Fact]
    public void Check_MarkerMissing_WhenFolderHasNoMarker()
    {
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(TestDir.New(), Guid.NewGuid()));
        Assert.Equal(DestinationStatus.MarkerMissing, c.Status);
        Assert.Null(c.Marker);
    }

    [Fact]
    public void Check_MissingFolder_IsUnreachable_NotCreated()
    {
        // 抜かれた外付けドライブは「無い」に見える。保存先を作り直してはいけない。
        var root = Path.Combine(TestDir.New(), "gone");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.NewGuid()));
        Assert.Equal(DestinationStatus.Unreachable, c.Status);
        Assert.Equal(DirectoryProbe.Missing, new RealFileSystemProbe().ProbeDirectory(root));
    }

    [Fact]
    public void Check_UnreadableMarker_IsUnreachable()
    {
        // 目印の場所はあるが読めない (ここではフォルダーを置いて読み取りを失敗させる)。
        var root = TestDir.New();
        Directory.CreateDirectory(DestinationMarker.PathFor(root));
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.NewGuid()));
        Assert.Equal(DestinationStatus.Unreachable, c.Status);
    }

    [Fact]
    public void Check_DisconnectedShare_ReachesTopAsUnreachable()
    {
        // 実プローブの分類が DestinationProbe の結果まで届くこと (ERROR_BAD_NETPATH を差し込む)。
        var fs = new RealFileSystemProbe(_ => throw new IOException("network path not found", unchecked((int)0x80070035)));
        var c = new DestinationProbe(fs).Check(new DestinationSettings(@"\\nas\share\TND Backup", Guid.NewGuid()));
        Assert.Equal(DestinationStatus.Unreachable, c.Status);
        Assert.Null(c.Marker);
        Assert.Equal(DestinationCheck.UnknownFreeBytes, c.FreeBytes);
    }

    [Fact]
    public void Check_EmptyMarkerIdInSettings_Mismatch()
    {
        // 手書きの settings で markerId を省くと Guid.Empty になる。書き込みを許してはいけない。
        var root = TestDir.New();
        DestinationMarker.Create(root, "PC-A", "0.1.0");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.Empty));
        Assert.Equal(DestinationStatus.MarkerMismatch, c.Status);
    }

    [Fact]
    public void Check_EmptyIdOnBothSides_Mismatch()
    {
        // 目印の id も Guid.Empty、settings も Guid.Empty の組み合わせ (一致に見えてしまう形)。
        var root = TestDir.New();
        Directory.CreateDirectory(Path.Combine(root, DestinationMarker.DirName));
        File.WriteAllText(DestinationMarker.PathFor(root),
            "{ \"id\": \"00000000-0000-0000-0000-000000000000\", \"machines\": [\"PC-A\"] }");
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.Empty));
        Assert.Equal(DestinationStatus.MarkerMismatch, c.Status);
        Assert.Null(c.Marker);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public void Check_UncheckableMarker_MismatchWithoutMarker(string content)
    {
        var root = TestDir.New();
        Directory.CreateDirectory(Path.Combine(root, DestinationMarker.DirName));
        File.WriteAllText(DestinationMarker.PathFor(root), content);
        var c = new DestinationProbe(new RealFileSystemProbe()).Check(new DestinationSettings(root, Guid.NewGuid()));
        Assert.Equal(DestinationStatus.MarkerMismatch, c.Status);
        Assert.Null(c.Marker);
    }

    [Fact]
    public void QueryFreeBytes_Unreachable_IsUnknown()
        => Assert.Equal(DestinationCheck.UnknownFreeBytes, DestinationProbe.QueryFreeBytes(@"\\127.0.0.1\nonexistent$\"));

    [Fact]
    public void QueryFreeBytes_LocalFolder_NonNegative()
        => Assert.True(DestinationProbe.QueryFreeBytes(TestDir.New()) >= 0);
}

public class RealFileSystemProbeTests
{
    [Theory]
    [InlineData("DirectoryNotFound", DirectoryProbe.Missing)]
    [InlineData("FileNotFound", DirectoryProbe.Missing)]
    [InlineData("BadNetPath", DirectoryProbe.Unreachable)]
    [InlineData("NotReady", DirectoryProbe.Unreachable)]
    [InlineData("AccessDenied", DirectoryProbe.Unreachable)]
    [InlineData("SharingViolation", DirectoryProbe.Unreachable)]
    public void ProbeDirectory_ClassifiesExceptions(string kind, DirectoryProbe expected)
    {
        Exception ex = kind switch
        {
            "DirectoryNotFound" => new DirectoryNotFoundException(),
            "FileNotFound" => new FileNotFoundException(),
            "BadNetPath" => new IOException("bad netpath", unchecked((int)0x80070035)),
            "NotReady" => new IOException("device not ready", unchecked((int)0x80070015)),
            "AccessDenied" => new UnauthorizedAccessException(),
            "SharingViolation" => new IOException("sharing violation", unchecked((int)0x80070020)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var probe = new RealFileSystemProbe(_ => throw ex);
        Assert.Equal(expected, probe.ProbeDirectory(@"Z:\any"));
    }

    [Fact]
    public void ProbeDirectory_ExistingDirectory_Exists()
        => Assert.Equal(DirectoryProbe.Exists, new RealFileSystemProbe().ProbeDirectory(TestDir.New()));

    [Fact]
    public void ProbeDirectory_NoSuchPath_Missing()
        => Assert.Equal(DirectoryProbe.Missing, new RealFileSystemProbe().ProbeDirectory(Path.Combine(TestDir.New(), "nope")));

    [Fact]
    public void ProbeDirectory_File_Missing()
    {
        var file = Path.Combine(TestDir.New(), "a.txt");
        File.WriteAllText(file, "x");
        Assert.Equal(DirectoryProbe.Missing, new RealFileSystemProbe().ProbeDirectory(file));
    }
}
