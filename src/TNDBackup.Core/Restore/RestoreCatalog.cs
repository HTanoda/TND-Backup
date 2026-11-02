using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Restore;

/// <summary>走査の途中経過。Entries はここまでに見つけたファイルの数、CurrentRoot は歩いている表示名のフォルダー (\\?\ なし)。</summary>
public sealed record ScanProgress(int Entries, string CurrentRoot);

/// <summary>
/// 復元の一覧。保存先の自分の PC 名フォルダーを歩いて、現在の複製と退避された旧版のファイルを全部挙げる。読み取りだけを行う。
/// MachineRoot 直下: _deleted と . で始まる名前以外のフォルダー = 現在の複製 (表示名 = フォルダー名)。
/// _deleted\yyyyMMdd\&lt;表示名&gt; = その日に退避された旧版。. で始まる名前は黙って除き、日付として読めないフォルダーは Warn して飛ばす。
/// MachineRoot と _deleted の直下を一覧できない (アクセス拒否など) ときは例外のまま出す。MachineRoot そのもの、または
/// MachineRoot 直下の _deleted が実リンクなら IOException (黙って飛ばすと一覧や旧版が空に見えるため)。
/// それ以外のジャンクション等の実リンク (FolderSizeEstimator.IsRealLink) のフォルダーには黙って入らない (保存先の外を一覧に混ぜない)。
/// 実リンクのファイル (シンボリックリンク) も挙げない (復元するとリンクの先を読む。概算の FolderSizeEstimator と同じ扱い)。
/// </summary>
public sealed class RestoreCatalog
{
    private const string Module = "restore";

    private readonly ILogger _log;
    private readonly Func<FileSystemInfo, bool> _isRealLink;

    public RestoreCatalog(ILogger log) : this(log, FolderSizeEstimator.IsRealLink) { }

    /// <param name="isRealLink">テスト用: 実リンクの判定 (既定は FolderSizeEstimator.IsRealLink)。フォルダーとファイルの両方に使う。</param>
    internal RestoreCatalog(ILogger log, Func<FileSystemInfo, bool> isRealLink)
    {
        _log = log;
        _isRealLink = isRealLink;
    }

    // 進捗の報告と取り消しの確認を、ファイル何件ごとに行うか。
    private const int ReportInterval = 500;

    // 隠し・システム属性でも robocopy が複製したファイルなので挙げる (既定の AttributesToSkip は Hidden | System)。
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
    };

    // MachineRoot と _deleted の直下は「見に行けない」を空と読まない (一覧や旧版が丸ごと空に見えてしまう)。開けなければ例外のまま出す。
    private static readonly EnumerationOptions StrictOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
    };

    /// <summary>
    /// layout.MachineRoot を歩いて一覧を返す。歩く処理はスレッドプールで行う (UI のスレッドを止めない)。
    /// MachineRoot (または保存先) が無いとき (DirectoryNotFound / FileNotFound) は空。それ以外の例外はそのまま投げる。
    /// </summary>
    /// <exception cref="IOException">MachineRoot そのもの、または直下の _deleted が実リンク (ジャンクションなど)。ほかに、見に行けないときの元の例外。</exception>
    /// <exception cref="OperationCanceledException">ct が取り消されたとき。</exception>
    public Task<IReadOnlyList<RestoreEntry>> ScanAsync(DestinationLayout layout, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Task.Run(() => Scan(layout, progress, ct), ct);
    }

    private IReadOnlyList<RestoreEntry> Scan(DestinationLayout layout, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // \\?\ を付けたパスは Win32 の正規化を受けないので、先に GetFullPath で正規化してから付ける。
        var machineRoot = LongPath.Extend(Path.GetFullPath(layout.MachineRoot));
        try
        {
            File.GetAttributes(machineRoot);
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
        {
            return [];
        }

        // PC 名フォルダーそのものが実リンクなら、その先 (保存先の外) を一覧に混ぜない。空も返さない (「旧版が無い」に見えるため)。
        // 判定は一覧のほかの箇所と同じ IsRealLink (再解析ポイント属性 + リンク先 LinkTarget)。BackupRunner.CanPurgeDeleted と
        // SourcePipeline.FindChainProblem は再解析ポイント属性だけで拒む (消す・書く側なので、リンク先を持たないものも拒む) ので、
        // 規則は同じではない。読むだけのここでは、リンク先を持たない再解析ポイントは普通のフォルダーとして歩く。
        if (_isRealLink(new DirectoryInfo(machineRoot)))
            throw new IOException($"保存先の PC 名フォルダーが再解析ポイント (ジャンクションなど) です: {StripPrefix(machineRoot)}");

        var walk = new Walk(progress, ct, StripPrefix(machineRoot));

        var top = AllSubDirectories(machineRoot, StrictOptions);
        var deletedRoot = top.FirstOrDefault(
            d => string.Equals(d.Name, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase));

        // _deleted が実リンクなら、MachineRoot と同じく投げる。ほかの実リンクのように黙って飛ばすと、旧版が 0 件に見える。
        // 現在の複製を歩く前に確かめる (どうせ一覧を返さないので)。
        if (deletedRoot is not null && _isRealLink(deletedRoot))
            throw new IOException($"保存先の _deleted フォルダーが再解析ポイント (ジャンクションなど) です: {StripPrefix(deletedRoot.FullName)}");

        foreach (var dir in top)
        {
            if (ReferenceEquals(dir, deletedRoot))
                continue;

            if (_isRealLink(dir) || dir.Name.StartsWith('.'))
                continue;   // 実リンクのフォルダーには入らない。. で始まる名前は黙って除く

            WalkDisplayRoot(dir.FullName, null, dir.Name, walk);
        }

        if (deletedRoot is not null)
        {
            // _deleted の直下も MachineRoot の直下と同じく厳密に列挙する (見に行けないのに旧版が 0 件に見えないように)。
            foreach (var day in SubDirectories(deletedRoot.FullName, StrictOptions))
            {
                ct.ThrowIfCancellationRequested();
                if (day.Name.StartsWith('.'))
                    continue;   // MachineRoot 直下と同じく . で始まる名前は黙って除く

                if (!DateOnly.TryParseExact(day.Name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var version))
                {
                    _log.Warn(Module, $"退避フォルダーの名前が日付 (yyyyMMdd) として読めないので、一覧から外しました: {day.Name}");
                    continue;
                }

                foreach (var display in SubDirectories(day.FullName, Options))
                    WalkDisplayRoot(display.FullName, version, display.Name, walk);
            }
        }

        if (walk.Entries.Count == 0 || walk.Entries.Count % ReportInterval != 0)
            progress?.Report(new ScanProgress(walk.Entries.Count, walk.CurrentRoot));

        return walk.Entries;
    }

    /// <summary>表示名のフォルダー 1 つの中のファイルを全部挙げる (実リンクのフォルダーには入らない)。</summary>
    private void WalkDisplayRoot(string root, DateOnly? version, string displayName, Walk walk)
    {
        walk.CurrentRoot = StripPrefix(root);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            walk.Ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options))
            {
                if (info is DirectoryInfo sub)
                {
                    if (!_isRealLink(sub))
                        pending.Push(sub.FullName);
                }
                else if (info is FileInfo file)
                {
                    if (_isRealLink(file))
                        continue;   // シンボリックリンクのファイルは挙げない (復元するとリンクの先を読む)

                    var relativePath = file.FullName[(root.Length + 1)..];
                    walk.Entries.Add(new RestoreEntry(
                        version, displayName, relativePath, file.Length, new DateTimeOffset(file.LastWriteTimeUtc), StripPrefix(file.FullName)));

                    if (walk.Entries.Count % ReportInterval == 0)
                    {
                        walk.Ct.ThrowIfCancellationRequested();
                        walk.Progress?.Report(new ScanProgress(walk.Entries.Count, walk.CurrentRoot));
                    }
                }
            }
        }
    }

    /// <summary>直下のフォルダー (実リンクを除く)。</summary>
    private List<DirectoryInfo> SubDirectories(string path, EnumerationOptions options)
        => AllSubDirectories(path, options).Where(d => !_isRealLink(d)).ToList();

    /// <summary>直下のフォルダー (実リンクも含む。呼び出し側が判定する)。</summary>
    private static List<DirectoryInfo> AllSubDirectories(string path, EnumerationOptions options)
        => new DirectoryInfo(path).EnumerateDirectories("*", options).ToList();

    /// <summary>LongPath.Extend の逆。\\?\UNC\server\share → \\server\share、\\?\C:\ → C:\。</summary>
    private static string StripPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path[4..];
        return path;
    }

    private sealed class Walk(IProgress<ScanProgress>? progress, CancellationToken ct, string machineRoot)
    {
        public List<RestoreEntry> Entries { get; } = new();

        public IProgress<ScanProgress>? Progress { get; } = progress;

        public CancellationToken Ct { get; } = ct;

        public string CurrentRoot { get; set; } = machineRoot;
    }
}
