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
        Assert.Equal((0, 0, 0, 0L, 0), (cs.Extras.Count, cs.Overwrites.Count, cs.NewFiles, cs.NewBytes, cs.Unclassified));
        Assert.Empty(m.Probed);
    }
}
