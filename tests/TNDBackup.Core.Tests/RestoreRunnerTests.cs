using System.Globalization;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Restore;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class RestoreRunnerTests
{
    /// <summary>同期で控える IProgress (Progress&lt;T&gt; は非同期に投げるので使わない)。</summary>
    sealed class RecordingProgress : IProgress<int>
    {
        public List<int> Reports { get; } = new();
        public void Report(int value) => Reports.Add(value);
    }

    private static readonly IReadOnlyDictionary<string, string> NoSources = new Dictionary<string, string>();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>保存先側の 1 ファイルを置いて、その RestoreEntry を返す。</summary>
    private static RestoreEntry Backup(string dest, string displayName, string relativePath, string text, DateOnly? version = null)
    {
        var full = Path.Combine(dest, "PC-A", displayName, relativePath);
        Write(full, text);
        return new RestoreEntry(version, displayName, relativePath, text.Length, DateTimeOffset.UtcNow, full);
    }

    private static void AssertAbsent(string path)
    {
        var e = Record.Exception(() => File.GetAttributes(@"\\?\" + path));
        Assert.True(e is FileNotFoundException or DirectoryNotFoundException, $"在る (または見に行けない): {path} ({e?.GetType().Name})");
    }

    [Fact]
    public async Task Extract_CopiesUnderDisplayNameAndRelativePath_AndVerifies()
    {
        var dest = TestDir.New();
        var desk = TestDir.New();
        var a = Backup(dest, "Documents", @"a\b.txt", "12345");
        var c = Backup(dest, "Pictures", "c.jpg", "xyz", new DateOnly(2026, 10, 20));
        var root = Path.Combine(desk, "restore-out", "20261101-090507");   // 呼び出し側は作っていない
        var progress = new RecordingProgress();
        var log = new RecordingLogger();

        var r = await new RestoreRunner(log).RestoreAsync([a, c], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, progress, CancellationToken.None);

        Assert.Equal(2, r.Restored);
        Assert.Equal(0, r.Skipped);
        Assert.Empty(r.Failures);
        Assert.Equal("12345", File.ReadAllText(Path.Combine(root, "Documents", "a", "b.txt")));
        Assert.Equal("xyz", File.ReadAllText(Path.Combine(root, "Pictures", "c.jpg")));
        Assert.Equal(new[] { 1, 2 }, progress.Reports);
        Assert.Contains(log.Entries, e => e.Level == "INFO" && e.Module == "restore");
        // 保存先側は読むだけ。
        Assert.Equal("12345", File.ReadAllText(a.FullPath));
    }

    [Fact]
    public async Task ToOriginal_Overwrite_ReplacesExisting()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        Write(Path.Combine(src, "sub", "a.txt"), "old");
        var a = Backup(dest, "Documents", @"sub\a.txt", "new content");
        var sources = new Dictionary<string, string> { ["Documents"] = src };

        var r = await new RestoreRunner(new NullLogger()).RestoreAsync([a], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        Assert.Equal(0, r.Skipped);
        Assert.Empty(r.Failures);
        Assert.Equal("new content", File.ReadAllText(Path.Combine(src, "sub", "a.txt")));
    }

    [Fact]
    public async Task ToOriginal_SkipExisting_CountsSkipped()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        Write(Path.Combine(src, "a.txt"), "old");
        var a = Backup(dest, "Documents", "a.txt", "new content");
        var b = Backup(dest, "Documents", @"deep\b.txt", "bb");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        var progress = new RecordingProgress();

        var r = await new RestoreRunner(new NullLogger()).RestoreAsync([a, b], RestoreMode.ToOriginal, null, sources, ConflictPolicy.SkipExisting, progress, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        Assert.Equal(1, r.Skipped);
        Assert.Empty(r.Failures);
        Assert.Equal("old", File.ReadAllText(Path.Combine(src, "a.txt")));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(src, "deep", "b.txt")));
        Assert.Equal(new[] { 1, 2 }, progress.Reports);
    }

    /// <summary>Review Focus 3: 元フォルダーの根が無い (外付けが外れている) → その表示名の項目はすべて失敗し、根を作らない。</summary>
    [Fact]
    public async Task ToOriginal_SourceRootMissing_FailsWithoutCreating()
    {
        var dest = TestDir.New();
        var parent = TestDir.New();
        var missingRoot = Path.Combine(parent, "no-such-drive", "Docs");
        var fileRoot = Path.Combine(parent, "not-a-folder.txt");          // 根がフォルダーでない
        File.WriteAllText(fileRoot, "x");
        var a = Backup(dest, "Documents", @"a\b.txt", "1");
        var c = Backup(dest, "Documents", "c.txt", "2");
        var p = Backup(dest, "Pictures", "p.jpg", "3");
        var sources = new Dictionary<string, string> { ["Documents"] = missingRoot, ["Pictures"] = fileRoot };
        var log = new RecordingLogger();

        var r = await new RestoreRunner(log).RestoreAsync([a, c, p], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(0, r.Restored);
        Assert.Equal(0, r.Skipped);
        Assert.Equal(3, r.Failures.Count);
        Assert.All(r.Failures, f => Assert.Equal("元フォルダーが見つかりません", f.Error));
        Assert.Equal(new[] { a, c, p }, r.Failures.Select(f => f.Entry));
        AssertAbsent(missingRoot);
        AssertAbsent(Path.Combine(parent, "no-such-drive"));
        Assert.Equal(new[] { fileRoot }, Directory.GetFileSystemEntries(parent));
        Assert.Equal("x", File.ReadAllText(fileRoot));
        Assert.Equal(3, log.Entries.Count(e => e.Level == "WARN" && e.Module == "restore"));
    }

    [Fact]
    public async Task ToOriginal_UnknownDisplayName_Fails()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var known = Backup(dest, "Documents", "a.txt", "aa");
        var unknown = Backup(dest, "Music", "m.mp3", "mm");
        var sources = new Dictionary<string, string> { ["Documents"] = src };

        var r = await new RestoreRunner(new NullLogger()).RestoreAsync([unknown, known], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        var f = Assert.Single(r.Failures);
        Assert.Same(unknown, f.Entry);
        Assert.Equal("元の場所が設定にありません", f.Error);
        Assert.Equal("aa", File.ReadAllText(Path.Combine(src, "a.txt")));
    }

    [Fact]
    public async Task Restore_ReparsePointInTargetChain_Fails()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var outside = TestDir.New();
        var desk = TestDir.New();
        var link = Path.Combine(src, "linked");
        var root = Path.Combine(desk, "out");
        var extractLink = Path.Combine(root, "Documents");
        var throughLink = Backup(dest, "Documents", @"linked\inner\b.txt", "bb");
        var fileLinkTarget = Path.Combine(outside, "target.txt");
        File.WriteAllText(fileLinkTarget, "keep");
        Directory.CreateDirectory(root);
        var created = new List<string>();
        try
        {
            foreach (var l in new[] { link, extractLink })
            {
                Junction.Create(l, outside);
                created.Add(l);
            }
            var sources = new Dictionary<string, string> { ["Documents"] = src };
            var runner = new RestoreRunner(new NullLogger());

            var toOriginal = await runner.RestoreAsync([throughLink], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);
            var extract = await runner.RestoreAsync([throughLink], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

            Assert.Equal(0, toOriginal.Restored);
            Assert.Equal("再解析ポイント", Assert.Single(toOriginal.Failures).Error);
            Assert.Equal(0, extract.Restored);
            Assert.Equal("再解析ポイント", Assert.Single(extract.Failures).Error);
            AssertAbsent(Path.Combine(outside, "inner"));
        }
        finally
        {
            foreach (var l in created)
                Junction.Remove(l);
        }

        Assert.Equal(new[] { fileLinkTarget }, Directory.GetFileSystemEntries(outside));
        Assert.Equal("keep", File.ReadAllText(fileLinkTarget));
    }

    /// <summary>
    /// 取り出し先の上位階層 (&lt;desktop&gt;\復元 と &lt;desktop&gt;) に実リンクがあれば、その実行の全項目を失敗にし、何も作らない。
    /// extractRoot 自身はまだ無いので、extractRoot から下だけを見る鎖ではリンクの先へ書いてしまう。
    /// </summary>
    [Fact]
    public async Task Extract_ReparsePointAboveExtractRoot_FailsAll_WithoutCreating()
    {
        var dest = TestDir.New();
        var parent = TestDir.New();
        var desk = Path.Combine(parent, "desk");
        Directory.CreateDirectory(desk);
        var deskLink = Path.Combine(parent, "deskLink");
        var a = Backup(dest, "Documents", @"a\b.txt", "1");
        var c = Backup(dest, "Pictures", "c.jpg", "2");
        var copies = 0;
        void Copy(string from, string to, bool overwrite)
        {
            copies++;
            File.Copy(from, to, overwrite);
        }
        Junction.Create(deskLink, desk);
        try
        {
            var root = Path.Combine(deskLink, "復元", "20260101-000000");

            var r = await new RestoreRunner(new NullLogger(), Copy)
                .RestoreAsync([a, c], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

            Assert.Equal(0, r.Restored);
            Assert.Equal(0, r.Skipped);
            Assert.Equal(new[] { a, c }, r.Failures.Select(f => f.Entry));
            Assert.All(r.Failures, f => Assert.Equal("再解析ポイント", f.Error));
            Assert.Equal(0, copies);
        }
        finally
        {
            Junction.Remove(deskLink);
        }

        Assert.Empty(Directory.GetFileSystemEntries(desk));
    }

    [Fact]
    public async Task Restore_LongPath_270Chars()
    {
        var dest = TestDir.New();
        var desk = TestDir.New();
        var rel = Path.Combine(new string('a', 120), new string('b', 120), "report.txt");
        var full = Path.Combine(dest, "PC-A", "Documents", rel);
        Directory.CreateDirectory(@"\\?\" + Path.GetDirectoryName(full));
        File.WriteAllText(@"\\?\" + full, "long");
        var entry = new RestoreEntry(null, "Documents", rel, 4, DateTimeOffset.UtcNow, full);
        var root = Path.Combine(desk, "out");
        var target = Path.Combine(root, "Documents", rel);
        Assert.True(target.Length > 270, $"パスの長さ: {target.Length}");

        var r = await new RestoreRunner(new NullLogger()).RestoreAsync([entry], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        Assert.Empty(r.Failures);
        Assert.Equal("long", File.ReadAllText(@"\\?\" + target));
    }

    [Fact]
    public async Task Restore_CopyProducesWrongSize_IsFailure_NotRestored()
    {
        var dest = TestDir.New();
        var desk = TestDir.New();
        var a = Backup(dest, "Documents", "a.txt", "12345");
        var root = Path.Combine(desk, "out");
        var copies = 0;
        void ShortCopy(string src, string dst, bool overwrite)
        {
            copies++;
            File.WriteAllBytes(dst, [1, 2]);   // 成功を返すが、元より短い
        }

        var r = await new RestoreRunner(new NullLogger(), ShortCopy).RestoreAsync([a], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, copies);
        Assert.Equal(0, r.Restored);
        var f = Assert.Single(r.Failures);
        Assert.Same(a, f.Entry);
        Assert.Equal("コピー後の確認で大きさが一致しません", f.Error);
    }

    /// <summary>
    /// 先のファイル本体を見に行けない (切断・アクセス拒否) ものは「飛ばした」(在ると確かめた) にせず失敗にし、書かない。
    /// 差し込みは先のファイル本体の属性の読み取りだけ (鎖と元の根は実際の File.GetAttributes)。
    /// </summary>
    [Fact]
    public async Task SkipExisting_UnreadableTarget_IsFailure_NotSkipped()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var unreadable = Backup(dest, "Documents", "cut.txt", "1");
        var exists = Backup(dest, "Documents", "there.txt", "2");
        var missing = Backup(dest, "Documents", "new.txt", "3");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        var copied = new List<string>();
        var probed = new List<string>();
        FileAttributes TargetAttributes(string path)
        {
            probed.Add(path);
            return Path.GetFileName(path) switch
            {
                "cut.txt" => throw new IOException("ネットワーク名が見つかりません (差し込み)"),
                "there.txt" => FileAttributes.Normal,
                _ => File.GetAttributes(path),
            };
        }
        void Copy(string from, string to, bool overwrite)
        {
            copied.Add(Path.GetFileName(to));
            File.Copy(from, to, overwrite);
        }

        var log = new RecordingLogger();

        var r = await new RestoreRunner(log, Copy, TargetAttributes)
            .RestoreAsync([unreadable, exists, missing], RestoreMode.ToOriginal, null, sources, ConflictPolicy.SkipExisting, null, CancellationToken.None);

        Assert.Equal(1, r.Skipped);                         // there.txt だけ (差し込みでも普通の経路は壊れない)
        Assert.Equal(1, r.Restored);
        var f = Assert.Single(r.Failures);
        Assert.Same(unreadable, f.Entry);
        Assert.Equal("復元先を見に行けません", f.Error);   // 利用者向けは固定文だけ。生の例外文はログへ
        Assert.Contains(log.Entries, e => e.Level == "WARN" && e.Message.Contains("cut.txt") && e.Message.Contains("差し込み"));
        Assert.Equal(new[] { "new.txt" }, copied);
        Assert.Equal(new[] { "cut.txt", "there.txt", "new.txt" }, probed.Select(Path.GetFileName));
        AssertAbsent(Path.Combine(src, "cut.txt"));
        AssertAbsent(Path.Combine(src, "there.txt"));
        Assert.Equal("3", File.ReadAllText(Path.Combine(src, "new.txt")));
    }

    /// <summary>
    /// SkipExisting: 確かめた時点では無かった先に、コピーまでの間にファイルが現れた。上書き禁止でコピーするので
    /// 「既に在る」で失敗し、それを飛ばした (在ると確かめた) に数える。現れたファイルの中身は変えない。
    /// </summary>
    [Fact]
    public async Task SkipExisting_FileAppearsAfterProbe_IsSkipped_NotOverwritten()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var a = Backup(dest, "Documents", "a.txt", "from backup");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        var overwrites = new List<bool>();
        static FileAttributes Missing(string path) => throw new FileNotFoundException("差し込み: 無い", path);
        void Copy(string from, string to, bool overwrite)
        {
            overwrites.Add(overwrite);
            File.WriteAllText(to, "appeared");                                  // 確かめた後に利用者が作った
            if (!overwrite)
                throw new IOException("ファイルが既に存在します (差し込み)", unchecked((int)0x80070050));
            File.Copy(from, to, overwrite);
        }

        var r = await new RestoreRunner(new NullLogger(), Copy, Missing)
            .RestoreAsync([a], RestoreMode.ToOriginal, null, sources, ConflictPolicy.SkipExisting, null, CancellationToken.None);

        Assert.Equal(new[] { false }, overwrites);
        Assert.Equal(0, r.Restored);
        Assert.Equal(1, r.Skipped);
        Assert.Empty(r.Failures);
        Assert.Equal("appeared", File.ReadAllText(Path.Combine(src, "a.txt")));
    }

    /// <summary>
    /// SkipExisting: 上書き禁止のコピーが「既に在る」以外の IOException (共有違反など) で失敗したら、飛ばした (在ると確かめた)
    /// には数えず失敗 (使用中) にする。「既に在る」の判定は HResult だけで行う。
    /// </summary>
    [Fact]
    public async Task SkipExisting_CopyFailsWithOtherIOException_IsFailure_NotSkipped()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var a = Backup(dest, "Documents", "a.txt", "from backup");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        static void Copy(string from, string to, bool overwrite)
            => throw new IOException("The process cannot access the file (差し込み)", unchecked((int)0x80070020));

        var r = await new RestoreRunner(new NullLogger(), Copy)
            .RestoreAsync([a], RestoreMode.ToOriginal, null, sources, ConflictPolicy.SkipExisting, null, CancellationToken.None);

        Assert.Equal(0, r.Restored);
        Assert.Equal(0, r.Skipped);
        var f = Assert.Single(r.Failures);
        Assert.Equal("ほかのプログラムが使用中です", f.Error);
    }

    /// <summary>
    /// 復元元 (保存先の中のファイル) が実リンクならコピーしない (リンクの先を読んで書くことになる)。
    /// ファイルのシンボリックリンクは作るのに管理者権限が要るので、元の判定を差し込む。
    /// </summary>
    [Fact]
    public async Task Restore_SourceIsRealLink_IsFailure_AndNotCopied()
    {
        var dest = TestDir.New();
        var desk = TestDir.New();
        var linked = Backup(dest, "Documents", "link.txt", "1");
        var plain = Backup(dest, "Documents", "plain.txt", "2");
        var root = Path.Combine(desk, "out");
        var copied = new List<string>();
        var judged = new List<string>();
        void Copy(string from, string to, bool overwrite)
        {
            copied.Add(Path.GetFileName(from));
            File.Copy(from, to, overwrite);
        }
        bool SourceIsRealLink(string path)
        {
            judged.Add(Path.GetFileName(path));
            return Path.GetFileName(path) == "link.txt";
        }

        var r = await new RestoreRunner(new NullLogger(), Copy, targetAttributes: null, sourceIsRealLink: SourceIsRealLink)
            .RestoreAsync([linked, plain], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        var f = Assert.Single(r.Failures);
        Assert.Same(linked, f.Entry);
        Assert.Equal("復元元が再解析ポイントです", f.Error);
        Assert.Equal(new[] { "link.txt", "plain.txt" }, judged);
        Assert.Equal(new[] { "plain.txt" }, copied);
        AssertAbsent(Path.Combine(root, "Documents", "link.txt"));
    }

    /// <summary>利用者に見せる失敗の理由は、例外の種類で分けた固定文だけ (生の例外文は画面に出さない)。</summary>
    [Theory]
    [InlineData("unauthorized", "読み取り専用か、書き込みの権限がありません")]
    [InlineData("sharing", "ほかのプログラムが使用中です")]
    [InlineData("lock", "ほかのプログラムが使用中です")]
    [InlineData("dirNotFound", "保存先または復元先に届きません")]
    [InlineData("badNetPath", "保存先または復元先に届きません")]
    [InlineData("devNotExist", "保存先または復元先に届きません")]
    [InlineData("netNameDeleted", "保存先または復元先に届きません")]
    [InlineData("badNetName", "保存先または復元先に届きません")]
    [InlineData("driveNotFound", "保存先または復元先に届きません")]
    [InlineData("pathTooLong", "パスが長すぎます")]
    [InlineData("otherIo", "復元に失敗しました")]
    [InlineData("other", "復元に失敗しました")]
    public void DescribeFailure_ClassifiesByExceptionType(string kind, string expected)
    {
        Exception e = kind switch
        {
            "unauthorized" => new UnauthorizedAccessException("Access to the path 'C:\\x' is denied."),
            "sharing" => new IOException("used by another process", unchecked((int)0x80070020)),
            "lock" => new IOException("locked", unchecked((int)0x80070021)),
            "dirNotFound" => new DirectoryNotFoundException("Could not find a part of the path."),
            "badNetPath" => new IOException("The network path was not found.", unchecked((int)0x80070035)),
            "devNotExist" => new IOException("The specified network resource or device is no longer available.", unchecked((int)0x80070037)),
            "netNameDeleted" => new IOException("The specified network name is no longer available.", unchecked((int)0x80070040)),
            "badNetName" => new IOException("The network name cannot be found.", unchecked((int)0x80070043)),
            "driveNotFound" => new DriveNotFoundException("Could not find the drive."),
            "pathTooLong" => new PathTooLongException("too long"),
            "otherIo" => new IOException("disk full", unchecked((int)0x80070070)),
            _ => new InvalidOperationException("something"),
        };

        Assert.Equal(expected, RestoreRunner.DescribeFailure(e));
    }

    /// <summary>
    /// Overwrite で先が在った項目がコピーの途中で失敗した: 元の場所のファイルは壊れているかもしれないことを添える。
    /// 生の例外文は相対パスと一緒にログにだけ書く。
    /// </summary>
    [Fact]
    public async Task Overwrite_ExistingTarget_CopyFails_AddsPartialOverwriteNote()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        Write(Path.Combine(src, "a.txt"), "old");
        var a = Backup(dest, "Documents", "a.txt", "new content");
        var b = Backup(dest, "Documents", "b.txt", "bb");                 // 先が無い項目は上書きの注記を付けない
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        var log = new RecordingLogger();
        static void Fail(string from, string to, bool overwrite)
            => throw new IOException("The process cannot access the file (差し込み)", unchecked((int)0x80070020));

        var r = await new RestoreRunner(log, Fail)
            .RestoreAsync([a, b], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(0, r.Restored);
        Assert.Equal(
            new[] { "ほかのプログラムが使用中です (元の場所のファイルは上書き途中の可能性があります)", "ほかのプログラムが使用中です" },
            r.Failures.Select(f => f.Error));
        Assert.Contains(log.Entries, e => e.Level == "WARN" && e.Message.Contains(@"Documents\a.txt") && e.Message.Contains("差し込み"));
    }

    /// <summary>上の判定の前提: 既定のコピー (File.Copy、上書き禁止、\\?\ 付き) は先が在ると HResult 0x80070050 の IOException を投げる。</summary>
    [Fact]
    public void FileCopy_NoOverwrite_ExistingTarget_ThrowsFileExistsHResult()
    {
        var dir = TestDir.New();
        var from = Path.Combine(dir, "from.txt");
        var to = Path.Combine(dir, "to.txt");
        File.WriteAllText(from, "new");
        File.WriteAllText(to, "old");

        var e = Assert.ThrowsAny<IOException>(() => File.Copy(@"\\?\" + from, @"\\?\" + to, overwrite: false));

        Assert.Equal(unchecked((int)0x80070050), e.HResult);
        Assert.Equal("old", File.ReadAllText(to));
    }

    [Fact]
    public void CountConflicts_CountsExistingOnly()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var parent = TestDir.New();
        Write(Path.Combine(src, "a.txt"), "old");
        Write(Path.Combine(src, "sub", "c.txt"), "old");
        var entries = new[]
        {
            Backup(dest, "Documents", "a.txt", "1"),          // 有る
            Backup(dest, "Documents", @"sub\c.txt", "1"),     // 有る
            Backup(dest, "Documents", "b.txt", "1"),          // 無い
            Backup(dest, "Music", "a.txt", "1"),              // 表示名が設定に無い (後で失敗する)
            Backup(dest, "Pictures", "a.txt", "1"),           // 元の根が無い
        };
        var sources = new Dictionary<string, string>
        {
            ["Documents"] = src,
            ["Pictures"] = Path.Combine(parent, "no-such-root"),
        };

        Assert.Equal(new ConflictCount(2, 0), new RestoreRunner(new NullLogger()).CountConflicts(entries, sources, CancellationToken.None));
        AssertAbsent(Path.Combine(parent, "no-such-root"));
    }

    /// <summary>
    /// 見に行けなかった先は「在る」と言わず Unverified に分けて数える (合計は従来の件数)。
    /// 差し込みは先のファイル本体の属性の読み取りだけ (ACL で 1 ファイルだけを確実に読めなくする手段が無いため)。
    /// </summary>
    [Fact]
    public void CountConflicts_SeparatesUnverifiedFromExisting()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        Write(Path.Combine(src, "a.txt"), "old");
        Write(Path.Combine(src, "sub", "c.txt"), "old");
        var entries = new[]
        {
            Backup(dest, "Documents", "a.txt", "1"),          // 在る
            Backup(dest, "Documents", @"sub\c.txt", "1"),     // 在る
            Backup(dest, "Documents", "cut.txt", "1"),        // 見に行けない
            Backup(dest, "Documents", "b.txt", "1"),          // 無い
        };
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        static FileAttributes TargetAttributes(string path)
            => Path.GetFileName(path) == "cut.txt" ? throw new IOException("ネットワーク名が見つかりません (差し込み)") : File.GetAttributes(path);
        static void Copy(string from, string to, bool overwrite) => File.Copy(from, to, overwrite);

        var count = new RestoreRunner(new NullLogger(), Copy, TargetAttributes).CountConflicts(entries, sources, CancellationToken.None);

        Assert.Equal(new ConflictCount(2, 1), count);
    }

    [Fact]
    public void CountConflicts_Cancelled_Throws()
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        var entries = new[] { Backup(dest, "Documents", "a.txt", "1") };
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new RestoreRunner(new NullLogger()).CountConflicts(entries, sources, cts.Token));
    }

    /// <summary>
    /// アクセス拒否 (UnauthorizedAccessException) は CopyFileEx が書き始める前に拒むので、元の場所のファイルは
    /// 上書き途中ではない。注記を付けない。それ以外の IOException (ディスクがいっぱい等) は書き始めた後でありうるので付ける。
    /// </summary>
    [Theory]
    [InlineData("unauthorized", "読み取り専用か、書き込みの権限がありません")]
    [InlineData("otherIo", "復元に失敗しました (元の場所のファイルは上書き途中の可能性があります)")]
    public async Task Overwrite_ExistingTarget_CopyFails_NoteOnlyWhenCopyMayHaveStarted(string kind, string expected)
    {
        var dest = TestDir.New();
        var src = TestDir.New();
        Write(Path.Combine(src, "a.txt"), "old");
        var a = Backup(dest, "Documents", "a.txt", "new content");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        void Fail(string from, string to, bool overwrite)
            => throw (kind == "unauthorized"
                ? new UnauthorizedAccessException("Access is denied (差し込み)")
                : new IOException("There is not enough space on the disk (差し込み)", unchecked((int)0x80070070)));

        var r = await new RestoreRunner(new NullLogger(), Fail)
            .RestoreAsync([a], RestoreMode.ToOriginal, null, sources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(expected, Assert.Single(r.Failures).Error);
        Assert.Equal("old", File.ReadAllText(Path.Combine(src, "a.txt")));
    }

    /// <summary>
    /// 元の場所に戻す: 1 件目の後に元の根が消えた (外付けが外れた) ら、2 件目は書く直前の確かめ直しで
    /// 「元フォルダーが見つかりません」になり、根を作り直さない (CreateDirectory が根ごと作らないこと)。
    /// </summary>
    [Fact]
    public async Task ToOriginal_SourceRootRemovedMidway_NextItemFails_AndRootIsNotRecreated()
    {
        var dest = TestDir.New();
        var parent = TestDir.New();
        var src = Path.Combine(parent, "Docs");
        Directory.CreateDirectory(src);
        var a = Backup(dest, "Documents", "a.txt", "1");
        var b = Backup(dest, "Documents", @"deep\b.txt", "2");
        var c = Backup(dest, "Documents", @"deep\c.txt", "3");
        var sources = new Dictionary<string, string> { ["Documents"] = src };
        var copied = new List<string>();
        void Copy(string from, string to, bool overwrite)
        {
            copied.Add(Path.GetFileName(to));
            File.Copy(from, to, overwrite);
        }
        var progress = new DeleteRootAfterFirst(src);

        var r = await new RestoreRunner(new NullLogger(), Copy)
            .RestoreAsync([a, b, c], RestoreMode.ToOriginal, null, sources, ConflictPolicy.SkipExisting, progress, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        Assert.Equal(new[] { b, c }, r.Failures.Select(f => f.Entry));
        Assert.All(r.Failures, f => Assert.Equal("元フォルダーが見つかりません", f.Error));
        Assert.Equal(new[] { "a.txt" }, copied);
        AssertAbsent(src);
    }

    /// <summary>1 件目の報告 (1 件目を終えた直後) で元の根を中身ごと消す。</summary>
    sealed class DeleteRootAfterFirst(string root) : IProgress<int>
    {
        public void Report(int value)
        {
            if (value == 1)
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExtractRoot_IsInvariant_UnderJapaneseCalendar()
    {
        // CurrentCulture はこのスレッドだけの値だが、他のテストに残さないよう必ず戻す。
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
            var now = new DateTimeOffset(2026, 11, 1, 9, 5, 7, TimeSpan.FromHours(9));
            Assert.Equal(@"C:\Users\u\Desktop\復元\20261101-090507", RestoreRunner.ExtractRoot(@"C:\Users\u\Desktop", now));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    /// <summary>
    /// 現在の複製と旧版の同じ相対パスを一緒に選ぶと、復元先が同じになる。後の 1 件が先の 1 件を黙って上書きし、
    /// 復元の件数がファイルの数より多くなる (§7-5) ので、同じ先を指す項目はどれも書かずに失敗にする。
    /// </summary>
    [Fact]
    public async Task Restore_SameTargetTwiceInSelection_FailsAll()
    {
        var dest = TestDir.New();
        var desk = TestDir.New();
        var current = Backup(dest, "Documents", "a.txt", "current");
        var oldFull = Path.Combine(dest, "PC-A", "_deleted", "20261020", "Documents", "a.txt");
        Write(oldFull, "old");
        var old = new RestoreEntry(new DateOnly(2026, 10, 20), "Documents", "A.TXT", 3, DateTimeOffset.UtcNow, oldFull);
        var other = Backup(dest, "Documents", "b.txt", "bb");
        var root = Path.Combine(desk, "out");

        var r = await new RestoreRunner(new NullLogger()).RestoreAsync([current, other, old], RestoreMode.Extract, root, NoSources, ConflictPolicy.Overwrite, null, CancellationToken.None);

        Assert.Equal(1, r.Restored);
        Assert.Equal(new[] { current, old }, r.Failures.Select(f => f.Entry));
        Assert.All(r.Failures, f => Assert.Equal("同じ復元先を指す項目がほかにも選ばれています", f.Error));
        AssertAbsent(Path.Combine(root, "Documents", "a.txt"));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(root, "Documents", "b.txt")));
    }
}
