using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Tests.Fakes;

namespace TNDBackup.Core.Tests;

public class RobocopyListParserTests
{
    const string Src = @"C:\u\src", Mir = @"E:\b\PC-A\Docs";
    static readonly string[] Lines =
    {
        "",
        "\t                   2\tC:\\u\\src\\",
        "\t*EXTRA Dir        -1\tE:\\b\\PC-A\\Docs\\gone\\",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\gone\\old.txt",
        "\t  *EXTRA File \t\t       3\tE:\\b\\PC-A\\Docs\\extra.txt",
        "\t    Newer     \t\t       4\tC:\\u\\src\\newer.txt",
        "\t    Older     \t\t       9\tC:\\u\\src\\a\\older.txt",
        "\t    Changed   \t\t       5\tC:\\u\\src\\changed.txt",
        "\t  New Dir          1\tC:\\u\\src\\sub\\",
        "\t    New File  \t\t       3\tC:\\u\\src\\sub\\new.txt",
        "------------------------------------------------------------------------------",
        "   Files :         3         2         1         0         0         2",
    };

    /// <summary>複製側に在るとみなすパスだけ属性を返し、他は FileNotFound を投げる偽物。見に行ったパスを控える。</summary>
    sealed class FakeMirror(params string[] existing)
    {
        readonly HashSet<string> _existing = new(existing, StringComparer.OrdinalIgnoreCase);
        public List<string> Probed { get; } = new();
        public FileAttributes Get(string path)
        {
            Probed.Add(path);
            return _existing.Contains(path) ? FileAttributes.Normal : throw new FileNotFoundException(path);
        }
    }

    [Fact]
    public void Parse_SplitsExtrasAndOverwrites_WithRelativePaths()
    {
        var m = new FakeMirror(@"E:\b\PC-A\Docs\newer.txt", @"E:\b\PC-A\Docs\a\older.txt", @"E:\b\PC-A\Docs\changed.txt");
        var cs = RobocopyListParser.Parse(Lines, Src, Mir, m.Get);
        Assert.Equal(new[] { @"gone\old.txt", "extra.txt" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal(new[] { ("newer.txt", ChangeKind.Newer), (@"a\older.txt", ChangeKind.Older), ("changed.txt", ChangeKind.Changed) },
                     cs.Overwrites.Select(o => (o.RelativePath, o.Kind)));
        Assert.Equal(1, cs.NewFiles);
        Assert.Equal(3, cs.NewBytes);
        Assert.Equal(4, cs.Overwrites[0].Bytes);
        Assert.Equal(0, cs.Unclassified);
        // 元側の 4 行だけ、複製側の対応パスを見に行く (Extras とフォルダー行では見に行かない)
        Assert.Equal(new[] { @"E:\b\PC-A\Docs\newer.txt", @"E:\b\PC-A\Docs\a\older.txt", @"E:\b\PC-A\Docs\changed.txt", @"E:\b\PC-A\Docs\sub\new.txt" }, m.Probed);
    }

    // 実機 (日本語 Windows 11、robocopy 10.0.26100、コードページ 932) で ProcessRobocopyRunner 経由で採った一覧そのもの。
    // {S} / {M} はテストの一時フォルダー (元 / 複製) に置き換える。行の中身 (タブ、空白、語) は書き換えない。
    static readonly string[] JapaneseLog =
    {
        "",
        "\t*EXTRA Dir        -1\t{M}\\gone\\",
        "\t  *EXTRA File \t\t       3\t{M}\\gone\\old.txt",
        "\t  *EXTRA File \t\t       2\t{M}\\extra.txt",
        "\t      変更済み\t\t       5\t{S}\\changed.txt",
        "\t        新しい\t\t       4\t{S}\\newer.txt",
        "\t          古い\t\t       9\t{S}\\older.txt",
        "\t  新しいファイル\t\t       3\t{S}\\sub\\新規 ファイル.txt",
        "",
        "------------------------------------------------------------------------------",
        "",
        "                  合計     コピー済み      スキップ       不一致        失敗    Extras",
        "   ディレクトリ:         3         1         2         0         0         1",
        "     ファイル:         5         4         1         0         0         2",
        "      バイト:        22        21         1         0         0         5",
        "       時刻:   0:00:00   0:00:00                       0:00:00   0:00:00",
        "   終了: 2026年10月23日 6:06:28",
        "",
    };

    // 同じ内容をコードページ 437 / 65001 で出したときの形 (英語の語)。
    static readonly string[] EnglishLog =
    {
        "",
        "\t*EXTRA Dir        -1\t{M}\\gone\\",
        "\t  *EXTRA File \t\t       3\t{M}\\gone\\old.txt",
        "\t  *EXTRA File \t\t       2\t{M}\\extra.txt",
        "\t    Changed   \t\t       5\t{S}\\changed.txt",
        "\t    Newer     \t\t       4\t{S}\\newer.txt",
        "\t    Older     \t\t       9\t{S}\\older.txt",
        "\t    New File  \t\t       3\t{S}\\sub\\新規 ファイル.txt",
        "",
        "------------------------------------------------------------------------------",
        "",
        "               Total    Copied   Skipped  Mismatch    FAILED    Extras",
        "    Dirs :         3         1         2         0         0         1",
        "   Files :         5         4         1         0         0         2",
        "   Bytes :        22        21         1         0         0         5",
        "   Times :   0:00:00   0:00:00                       0:00:00   0:00:00",
        "   Ended : 2026年10月23日 6:06:28",
        "",
    };

    static (string Extras, string Overwrites, int NewFiles, long NewBytes, int Unclassified) Shape(ChangeSet cs) => (
        string.Join("|", cs.Extras.Select(e => $"{e.RelativePath}:{e.Bytes}:{e.Kind}")),
        string.Join("|", cs.Overwrites.Select(o => $"{o.RelativePath}:{o.Bytes}:{o.Kind}")),
        cs.NewFiles, cs.NewBytes, cs.Unclassified);

    [Fact]
    public void Parse_JapaneseLocaleLog_SameResultAsEnglish()
    {
        // 実ファイルで New / Overwrite の分岐を通す: 複製側に在る 3 つは上書き、sub\新規 ファイル.txt は無いので新規
        var root = Path.Combine(TestDir.New(), "スモーク テスト");
        var src = Path.Combine(root, "元");
        var mir = Path.Combine(root, "複製");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(Path.Combine(mir, "gone"));
        foreach (var f in new[] { "changed.txt", "newer.txt", "older.txt", "extra.txt", @"gone\old.txt" })
            File.WriteAllText(Path.Combine(mir, f), "x");

        string[] Fill(string[] log) => log.Select(l => l.Replace("{S}", src).Replace("{M}", mir)).ToArray();
        var jp = RobocopyListParser.Parse(Fill(JapaneseLog), src, mir);
        var en = RobocopyListParser.Parse(Fill(EnglishLog), src, mir);

        var expected = (
            @"gone\old.txt:3:Extra|extra.txt:2:Extra",
            "changed.txt:5:Changed|newer.txt:4:Newer|older.txt:9:Older",
            1, 3L, 0);
        Assert.Equal(expected, Shape(jp));
        Assert.Equal(expected, Shape(en));
        Assert.Equal(Path.Combine(src, "newer.txt"), jp.Overwrites[1].FullPath);
        Assert.Equal(Path.Combine(mir, "gone", "old.txt"), jp.Extras[0].FullPath);
    }

    [Fact]
    public void Parse_RootsWithTrailingBackslash_AndCaseDifference()
    {
        var m = new FakeMirror(@"E:\b\PC-A\Docs\newer.txt", @"E:\b\PC-A\Docs\a\older.txt", @"E:\b\PC-A\Docs\changed.txt");
        var cs = RobocopyListParser.Parse(Lines, @"c:\U\SRC\", @"e:\b\pc-a\docs\", m.Get);
        Assert.Equal(new[] { @"gone\old.txt", "extra.txt" }, cs.Extras.Select(e => e.RelativePath));
        Assert.Equal(new[] { "newer.txt", @"a\older.txt", "changed.txt" }, cs.Overwrites.Select(o => o.RelativePath));
        Assert.Equal(1, cs.NewFiles);
    }

    [Fact]
    public void Parse_UnknownLabel_UnderSource_IsClassifiedByMirror_AsChanged()
    {
        var lines = new[]
        {
            "\t    Tweaked   \t\t       7\tC:\\u\\src\\資料\\報告書 (最終).docx",
            "\t    Neu       \t\t       8\tC:\\u\\src\\neu.txt",
        };
        var m = new FakeMirror(@"E:\b\PC-A\Docs\資料\報告書 (最終).docx");
        var cs = RobocopyListParser.Parse(lines, Src, Mir, m.Get);
        var o = Assert.Single(cs.Overwrites);
        Assert.Equal((@"資料\報告書 (最終).docx", ChangeKind.Changed, 7L), (o.RelativePath, o.Kind, o.Bytes));
        Assert.Equal(1, cs.NewFiles);
        Assert.Equal(8, cs.NewBytes);
    }

    [Fact]
    public void Parse_MirrorUnreachable_GoesToOverwrites_OnlyNotFoundIsNew()
    {
        var lines = new[]
        {
            "\t        新しい\t\t       1\tC:\\u\\src\\denied.txt",
            "\t        新しい\t\t       2\tC:\\u\\src\\offline.txt",
            "\t  新しいファイル\t\t       3\tC:\\u\\src\\nodir\\a.txt",
            "\t  新しいファイル\t\t       4\tC:\\u\\src\\nofile.txt",
        };
        FileAttributes Get(string p) => Path.GetFileName(p) switch
        {
            "denied.txt" => throw new UnauthorizedAccessException(p),
            "offline.txt" => throw new IOException("ネットワーク名が見つかりません", unchecked((int)0x80070043)),
            "a.txt" => throw new DirectoryNotFoundException(p),
            _ => throw new FileNotFoundException(p),
        };
        var cs = RobocopyListParser.Parse(lines, Src, Mir, Get);
        Assert.Equal(new[] { ("denied.txt", ChangeKind.Newer), ("offline.txt", ChangeKind.Newer) }, cs.Overwrites.Select(o => (o.RelativePath, o.Kind)));
        Assert.Equal(2, cs.NewFiles);
        Assert.Equal(7, cs.NewBytes);
    }

    [Fact]
    public void Parse_PathOutsideBothRoots_IsCountedUnclassified()
    {
        var lines = new[]
        {
            "\t  *EXTRA File \t\t       1\tF:\\other\\x.txt",
            "\t    Newer     \t\t       1\tC:\\u\\src2\\y.txt", // "C:\u\src" の前方一致だが配下ではない
            "\t    Newer     \t\t       1\tE:\\b\\PC-A\\Docs2\\z.txt",
        };
        var m = new FakeMirror();
        var cs = RobocopyListParser.Parse(lines, Src, Mir, m.Get);
        Assert.Equal(3, cs.Unclassified);
        Assert.Empty(cs.Extras);
        Assert.Empty(cs.Overwrites);
        Assert.Equal(0, cs.NewFiles);
        Assert.Empty(m.Probed);
    }

    [Fact]
    public void Parse_IgnoresBlankLines_LinesWithoutTab_DirectoryLines_AndSummary()
    {
        var lines = new[]
        {
            "",
            "garbage without tab",
            "\t*EXTRA Dir        -1\tE:\\b\\PC-A\\Docs\\gone\\",
            "\t  新しいディレクトリ          1\tC:\\u\\src\\sub\\",
            "\t                   2\tC:\\u\\src\\",
            "------------------------------------------------------------------------------",
            "     ファイル:         5         4         1         0         0         2",
        };
        var m = new FakeMirror();
        var cs = RobocopyListParser.Parse(lines, Src, Mir, m.Get);
        Assert.Equal((0, 0, 0, 0L, 0, 0), (cs.Extras.Count, cs.Overwrites.Count, cs.NewFiles, cs.NewBytes, cs.Unclassified, cs.Errors));
        Assert.Empty(m.Probed);
    }

    // 末尾が空白のファイル名。パス欄を Trim すると複製側の照会がずれて「新規」になり、旧版が退避されない。
    // 半角空白は Win32 の正規化でも削られるので、照会は \\?\ 付きで行う必要がある (作成も \\?\ で行う)。
    [Theory]
    [InlineData("report.txt\u3000")]
    [InlineData("report.txt ")]
    public void Parse_TrailingWhitespaceFileName_IsOverwrite(string name)
    {
        var root = TestDir.New();
        var src = Path.Combine(root, "src");
        var mir = Path.Combine(root, "mir");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(mir);
        File.WriteAllText(@"\\?\" + Path.Combine(src, name), "new");
        File.WriteAllText(@"\\?\" + Path.Combine(mir, name), "old");

        var lines = new[] { $"\t        新しい\t\t       3\t{Path.Combine(src, name)}" };
        var cs = RobocopyListParser.Parse(lines, src, mir);

        var o = Assert.Single(cs.Overwrites);
        Assert.Equal(name, o.RelativePath);
        Assert.Equal(Path.Combine(src, name), o.FullPath);
        Assert.Equal(0, cs.NewFiles);
    }

    [Fact]
    public void ToExtendedPath_PrefixesFullyQualifiedOnly()
    {
        Assert.Equal(@"\\?\C:\a\b ", RobocopyListParser.ToExtendedPath(@"C:\a\b "));
        Assert.Equal(@"\\?\UNC\nas\s\a", RobocopyListParser.ToExtendedPath(@"\\nas\s\a"));
        Assert.Equal(@"\\?\C:\a", RobocopyListParser.ToExtendedPath(@"\\?\C:\a"));
        Assert.Equal(@"a\b", RobocopyListParser.ToExtendedPath(@"a\b"));
    }

    // 保存先のルートが非正規形 (末尾ピリオドのセグメント) でも、robocopy・目印・退避と同じく正規化後の場所を見る。
    // "Backup." という名前のフォルダーは作らない。実体は正規化後の "Backup" にだけ在る。
    [Fact]
    public void Parse_NonCanonicalRoots_TrailingDot_StillFindsOverwriteAndExtra()
    {
        var root = TestDir.New();
        var mirReal = Path.Combine(root, "Backup", "PC-A", "Docs");
        var srcReal = Path.Combine(root, "src");
        Directory.CreateDirectory(mirReal);
        Directory.CreateDirectory(srcReal);
        File.WriteAllText(Path.Combine(mirReal, "a.txt"), "old");
        Assert.False(Directory.Exists(@"\\?\" + Path.Combine(root, "Backup."))); // 非正規形の名前のフォルダーは無い

        var lines = new[]
        {
            // robocopy が出すパスは正規化後の形
            $"\t        新しい\t\t       3\t{Path.Combine(srcReal, "a.txt")}",
            $"\t  *EXTRA File \t\t       2\t{Path.Combine(mirReal, "gone.txt")}",
        };
        var cs = RobocopyListParser.Parse(lines, root + @"\src.", root + @"\Backup.\PC-A\Docs");

        Assert.Equal("a.txt", Assert.Single(cs.Overwrites).RelativePath);
        Assert.Equal("gone.txt", Assert.Single(cs.Extras).RelativePath);
        Assert.Equal((0, 0), (cs.NewFiles, cs.Unclassified));
    }

    [Fact]
    public void Parse_NonCanonicalRoots_DotDot_StillFindsOverwrite()
    {
        var root = TestDir.New();
        var mirReal = Path.Combine(root, "Backup", "PC-A", "Docs");
        var srcReal = Path.Combine(root, "src");
        Directory.CreateDirectory(mirReal);
        Directory.CreateDirectory(srcReal);
        // 末尾空白の名前 (\\?\ でないと作れない)。ルートに .. があっても \\?\ 付きの照会が正規化後の場所を指すこと
        File.WriteAllText(@"\\?\" + Path.Combine(mirReal, "sp.txt "), "old");

        var lines = new[] { $"\t        新しい\t\t       3\t{Path.Combine(srcReal, "sp.txt ")}" };
        var cs = RobocopyListParser.Parse(lines, root + @"\x\..\src\", root + @"\y\..\Backup\PC-A\.\Docs");

        Assert.Equal("sp.txt ", Assert.Single(cs.Overwrites).RelativePath);
        Assert.Equal((0, 0), (cs.NewFiles, cs.Unclassified));
    }

    [Fact]
    public void ProbeAttributes_FallsBackToPlainPath_OnlyWhenExtendedSaysNotFound()
    {
        var seen = new List<string>();
        FileAttributes Raw(string p)
        {
            seen.Add(p);
            return p.StartsWith(@"\\?\") ? throw new DirectoryNotFoundException(p) : FileAttributes.Normal;
        }
        Assert.Equal(FileAttributes.Normal, RobocopyListParser.ProbeAttributes(@"E:\m\a.txt", Raw));
        Assert.Equal(new[] { @"\\?\E:\m\a.txt", @"E:\m\a.txt" }, seen);

        // 両方で無ければ「無い」(例外) のまま。前置で見えたら 2 回目は見に行かない
        Assert.Throws<FileNotFoundException>(() => RobocopyListParser.ProbeAttributes(@"E:\m\b.txt", _ => throw new FileNotFoundException()));
        int calls = 0;
        RobocopyListParser.ProbeAttributes(@"E:\m\c.txt", _ => { calls++; return FileAttributes.Normal; });
        Assert.Equal(1, calls);
        // 前置での失敗が「無い」以外なら、前置なしでは見に行かずにそのまま返す
        calls = 0;
        Assert.Throws<UnauthorizedAccessException>(() => RobocopyListParser.ProbeAttributes(@"E:\m\d.txt", _ => { calls++; throw new UnauthorizedAccessException(); }));
        Assert.Equal(1, calls);
    }

    // 実機 (コードページ 932) で、存在しないドライブを複製先にした一覧そのもの。{S} は元のルート。
    static readonly string[] JapaneseErrorLog =
    {
        "",
        "2026/10/23 06:24:55 エラー 3 (0x00000003) コピー先のファイル システムの種類を取得しています Q:\\b\\PC-A\\Docs\\",
        "指定されたパスが見つかりません。",
        "",
        "",
        "\t  新しいファイル\t\t       3\t{S}\\a.txt",
        "",
        "------------------------------------------------------------------------------",
        "",
        "                  合計     コピー済み      スキップ       不一致        失敗    Extras",
        "   ディレクトリ:         1         1         0         0         0         0",
        "     ファイル:         1         1         0         0         0         0",
        "      バイト:         3         3         0         0         0         0",
        "       時刻:   0:00:00   0:00:00                       0:00:00   0:00:00",
        "   終了: 2026年10月23日 6:24:55",
        "",
    };

    // 同じ条件をコードページ 437 で出した一覧そのもの。
    static readonly string[] EnglishErrorLog =
    {
        "",
        "2026/10/23 06:21:31 ERROR 3 (0x00000003) Getting File System Type of Destination Q:\\b\\PC-A\\Docs\\",
        "The system cannot find the path specified.",
        "",
        "",
        "\t    New File  \t\t       3\t{S}\\a.txt",
        "",
        "------------------------------------------------------------------------------",
        "",
        "               Total    Copied   Skipped  Mismatch    FAILED    Extras",
        "    Dirs :         1         1         0         0         0         0",
        "   Files :         1         1         0         0         0         0",
        "   Bytes :         3         3         0         0         0         0",
        "   Times :   0:00:00   0:00:00                       0:00:00   0:00:00",
        "   Ended : 2026年10月23日 6:21:31",
        "",
    };

    [Theory]
    [InlineData("ja")]
    [InlineData("en")]
    public void Parse_ErrorLine_IsCounted(string lang)
    {
        var log = (lang == "ja" ? JapaneseErrorLog : EnglishErrorLog).Select(l => l.Replace("{S}", @"C:\u\src")).ToArray();
        var cs = RobocopyListParser.Parse(log, Src, @"Q:\b\PC-A\Docs", new FakeMirror().Get);
        Assert.Equal(1, cs.Errors);
        Assert.Equal(1, cs.NewFiles); // 複製先を見に行けないと全件が新規に見える。だから Errors で失敗させる
        Assert.Equal(0, cs.Unclassified);
    }

    // 実機 (437) で、届かない UNC を複製先にしたときの再試行の形。エラー行ごとに数える。
    [Fact]
    public void Parse_RetriedErrorLines_AreEachCounted()
    {
        var lines = new[]
        {
            "",
            "2026/10/23 06:21:32 ERROR 53 (0x00000035) Getting File System Type of Destination \\\\tnd-no-such-host-x\\share\\PC-A\\Docs\\",
            "The network path was not found.",
            "",
            "",
            "2026/10/23 06:21:32 ERROR 53 (0x00000035) Accessing Destination Directory \\\\tnd-no-such-host-x\\share\\PC-A\\Docs\\",
            "The network path was not found.",
            "",
            "Waiting 30 seconds... Retrying...",
        };
        Assert.Equal(2, RobocopyListParser.Parse(lines, Src, Mir, new FakeMirror().Get).Errors);
    }

    [Fact]
    public void Parse_FileLineWithUnreadableSize_IsUnclassified()
    {
        var lines = new[]
        {
            "\tNewer\t\t?\tC:\\u\\src\\a.txt",
            "\t    Newer     \t\t       4\tC:\\u\\src\\b.txt",
        };
        var m = new FakeMirror(@"E:\b\PC-A\Docs\b.txt");
        var cs = RobocopyListParser.Parse(lines, Src, Mir, m.Get);
        Assert.Equal(1, cs.Unclassified);
        Assert.Equal("b.txt", Assert.Single(cs.Overwrites).RelativePath);
    }

    [Fact]
    public void Parse_MirrorSameNameIsDirectory_IsUnclassified()
    {
        var root = TestDir.New();
        var src = Path.Combine(root, "src");
        var mir = Path.Combine(root, "mir");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(Path.Combine(mir, "x.txt")); // 複製側は同名のフォルダー

        var cs = RobocopyListParser.Parse(new[] { $"\t        新しい\t\t       3\t{Path.Combine(src, "x.txt")}" }, src, mir);
        Assert.Equal(1, cs.Unclassified);
        Assert.Empty(cs.Overwrites);
        Assert.Equal(0, cs.NewFiles);
    }
}
