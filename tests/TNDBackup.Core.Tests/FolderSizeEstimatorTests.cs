using TNDBackup.Core.Sources;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class FolderSizeEstimatorTests
{
    private static void Write(string path, int bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void Estimate_SumsFiles_SkipsExcludedNames_AndReparsePoints()
    {
        var root = TestDir.New();
        var outside = TestDir.New();
        var link = Path.Combine(root, "link");
        var junctionCreated = false;
        try
        {
            Write(Path.Combine(root, "a.txt"), 10);
            Write(Path.Combine(root, "sub", "b.txt"), 20);
            Write(Path.Combine(root, "sub", "deeper", "c.txt"), 30);
            Write(Path.Combine(root, ".venv", "lib", "skipped.txt"), 1000);       // excludeDirNames
            Write(Path.Combine(root, "$RECYCLE.BIN", "skipped2.txt"), 2000);       // VolumeSystemDirNames
            Write(Path.Combine(outside, "target.txt"), 4000);                      // ジャンクション先
            Junction.Create(link, outside);
            junctionCreated = true;

            var result = FolderSizeEstimator.Estimate(root, [".VENV"], TimeSpan.FromMinutes(1));

            Assert.Equal(3, result.Files);
            Assert.Equal(60, result.Bytes);
            Assert.False(result.Truncated);
        }
        finally
        {
            if (junctionCreated) Junction.Remove(link);
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void Estimate_ZeroBudget_IsTruncated()
    {
        var root = TestDir.New();
        try
        {
            // 空のフォルダーでも、仕事をする前に予算を見るので打ち切り扱いになる。
            var empty = FolderSizeEstimator.Estimate(root, [], TimeSpan.Zero);
            Assert.True(empty.Truncated);

            Write(Path.Combine(root, "a.txt"), 10);
            var withFile = FolderSizeEstimator.Estimate(root, [], TimeSpan.Zero);
            Assert.True(withFile.Truncated);
            Assert.Equal(0, withFile.Files);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Estimate_Cancelled_Throws()
    {
        var root = TestDir.New();
        try
        {
            Write(Path.Combine(root, "a.txt"), 10);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.Throws<OperationCanceledException>(
                () => FolderSizeEstimator.Estimate(root, [], TimeSpan.FromMinutes(1), cts.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // OneDrive のプレースホルダー (再解析ポイント属性あり・LinkTarget なし) は数える。実物は一時フォルダーに作れないので、判定の核で固定する。
    [Theory]
    [InlineData(FileAttributes.ReparsePoint, null, false)]                                   // ファイルのプレースホルダー
    [InlineData(FileAttributes.ReparsePoint, @"C:\x", true)]                                  // ファイルのシンボリックリンク (作るには管理者権限が要る)
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Directory, null, false)]        // フォルダーのプレースホルダー
    [InlineData(FileAttributes.ReparsePoint | FileAttributes.Directory, @"C:\x", true)]      // ジャンクション・シンボリックリンク
    [InlineData(FileAttributes.Normal, null, false)]
    [InlineData(FileAttributes.Directory, null, false)]
    [InlineData(FileAttributes.Directory, @"C:\x", false)]                                   // 再解析ポイント属性が無ければリンクではない
    public void IsRealLink_Core_RequiresReparsePointAndLinkTarget(FileAttributes attributes, string? linkTarget, bool expected)
        => Assert.Equal(expected, FolderSizeEstimator.IsRealLink(attributes, linkTarget));

    /// <summary>ListDirectory を拒否した ACL を path に付けて action を実行し、必ず外す。</summary>
    private static void WithListDenied(string path, Action action)
    {
        var info = new DirectoryInfo(path);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var acl = info.GetAccessControl();
        acl.AddAccessRule(deny);
        info.SetAccessControl(acl);
        try
        {
            action();
        }
        finally
        {
            var restore = info.GetAccessControl();
            restore.RemoveAccessRule(deny);
            info.SetAccessControl(restore);
        }
    }

    // 根を一覧できない (アクセス拒否) のを握りつぶすと 0 件 (空) に見える。根だけは例外のまま出す。
    [Fact]
    public void Estimate_RootUnlistable_ThrowsUnauthorizedAccess()
    {
        var root = TestDir.New();
        try
        {
            Write(Path.Combine(root, "a.txt"), 10);
            Exception? thrown = null;

            WithListDenied(root, () =>
                thrown = Record.Exception(() => FolderSizeEstimator.Estimate(root, [], TimeSpan.FromMinutes(1))));

            Assert.IsType<UnauthorizedAccessException>(thrown);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // 根の中のサブフォルダーを一覧できないときは、そのサブフォルダーだけを概算から外す (根の分は数える)。
    [Fact]
    public void Estimate_SubfolderUnlistable_IsSkipped_RestIsCounted()
    {
        var root = TestDir.New();
        try
        {
            Write(Path.Combine(root, "a.txt"), 10);
            Write(Path.Combine(root, "locked", "b.txt"), 20);
            FolderSizeEstimate? result = null;

            WithListDenied(Path.Combine(root, "locked"), () =>
                result = FolderSizeEstimator.Estimate(root, [], TimeSpan.FromMinutes(1)));

            Assert.Equal(new FolderSizeEstimate(10, 1, false), result);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void IsRealLink_Junction_IsTrue_PlainDirectoryAndFile_AreFalse()
    {
        var root = TestDir.New();
        var outside = TestDir.New();
        var link = Path.Combine(root, "link");
        var junctionCreated = false;
        try
        {
            Write(Path.Combine(root, "plain", "a.txt"), 1);
            Junction.Create(link, outside);
            junctionCreated = true;

            Assert.True(FolderSizeEstimator.IsRealLink(new DirectoryInfo(link)));
            Assert.False(FolderSizeEstimator.IsRealLink(new DirectoryInfo(Path.Combine(root, "plain"))));
            Assert.False(FolderSizeEstimator.IsRealLink(new FileInfo(Path.Combine(root, "plain", "a.txt"))));
        }
        finally
        {
            if (junctionCreated) Junction.Remove(link);
            Directory.Delete(root, recursive: true);
            Directory.Delete(outside, recursive: true);
        }
    }
}
