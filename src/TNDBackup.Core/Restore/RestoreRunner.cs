using System.Globalization;
using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Restore;

/// <summary>復元の先。Extract = 新しいフォルダーへ取り出す、ToOriginal = 元フォルダーの同じ相対パスへ戻す。</summary>
public enum RestoreMode { Extract, ToOriginal }

/// <summary>先に同名のファイルが在るとき。Overwrite = 上書きする、SkipExisting = 在るものは飛ばす。</summary>
public enum ConflictPolicy { Overwrite, SkipExisting }

/// <param name="Restored">コピーし、先の大きさが元と一致することを確かめた数。</param>
/// <param name="Skipped">先に在ると確かめたので SkipExisting で飛ばした数。</param>
/// <param name="Failures">復元できなかった項目と理由。</param>
public sealed record RestoreResult(int Restored, int Skipped, IReadOnlyList<(RestoreEntry Entry, string Error)> Failures);

/// <summary>
/// CountConflicts の結果。Existing は元の場所に在ると確かめた数、Unverified は見に行けなかった数
/// (FileNotFound / DirectoryNotFound 以外の例外。在るかもしれない)。合計が「確認を出す」件数。
/// </summary>
public readonly record struct ConflictCount(int Existing, int Unverified);

/// <summary>
/// 選んだ項目 (RestoreCatalog の一覧) を、取り出し用のフォルダー、または元フォルダーへコピーする。
/// 製品の中で元フォルダーへ書くのはここだけなので、書く側に倒さない:
/// - 先のパスは根 (extractRoot / 元の根) の下に留まる形のものだけ (相対パスの . / .. / : / 空の区切りは不可)。
/// - 先の親フォルダーの鎖のうち既に在るもの (Extract は extractRoot 自身とその上の &lt;desktop&gt;\復元・&lt;desktop&gt; も含む。
///   上の 2 つのどちらかが実リンクならその実行の全項目を書かない。ToOriginal の元の根そのものは利用者が
///   設定したフォルダーなので含めない) と、先のファイル本体が実リンク (FolderSizeEstimator.IsRealLink の規則) なら書かない。
/// - ToOriginal で元の根が無い・フォルダーでない・見に行けないときは、その表示名の項目をすべて失敗にし、何も作らない。
///   根は初回の判定に加えて、各項目のフォルダーを作る直前にも確かめ直す (途中で外れた根を作り直さない)。
/// - 上書きの途中の注記 (PartialOverwriteNote) は、書き始めた後に失敗しうるときだけ付ける (アクセス拒否には付けない)。
/// - 先のファイル本体を見に行けないときは、上書きの方針によらずその項目を失敗にして書かない (Skipped には数えない)。
/// - 復元元 (保存先の中のファイル) が実リンクならコピーしない (リンクの先を読まない)。
/// - SkipExisting は上書き禁止でコピーする。確かめた後に先へ現れたファイルは「既に在る」で失敗し、Skipped に数える。
/// - 存在の判定は例外の種類で行う: FileNotFound / DirectoryNotFound だけを「無い」と読む。
/// - コピーが成功を返しても、先の大きさがコピー直前の元の大きさと一致すると確かめるまで復元したと数えない (§7-5)。
/// - Failures の Error は利用者向けの固定文だけ (DescribeFailure ほか)。生の例外文は相対パスと一緒にログ (Warn) にだけ書く。
/// 全ファイル操作は \\?\ 付きのパスで行う (260 文字超と、末尾の空白・ピリオドを持つ名前)。
/// </summary>
public sealed class RestoreRunner
{
    private const string Module = "restore";

    /// <summary>取り出し用のフォルダーの、デスクトップ直下の名前 (利用者の PC に作る実行時のフォルダー)。</summary>
    internal const string ExtractFolderName = "復元";

    internal const string UnknownDisplayName = "元の場所が設定にありません";
    internal const string SourceRootMissing = "元フォルダーが見つかりません";
    internal const string SourceRootUnreadable = "元フォルダーを見に行けません";
    internal const string ReparsePoint = "再解析ポイント";
    internal const string SizeMismatch = "コピー後の確認で大きさが一致しません";
    internal const string InvalidPath = "復元先のパスが正しくありません";
    internal const string DuplicateTarget = "同じ復元先を指す項目がほかにも選ばれています";
    internal const string TargetUnreadable = "復元先を見に行けません";
    internal const string SourceReparsePoint = "復元元が再解析ポイントです";
    internal const string SourceUnreadable = "保存先のファイルを読めません";
    internal const string VerifyFailed = "コピー後の確認ができません";
    internal const string NoPermission = "読み取り専用か、書き込みの権限がありません";
    internal const string InUse = "ほかのプログラムが使用中です";
    internal const string Unreachable = "保存先または復元先に届きません";
    internal const string PathTooLong = "パスが長すぎます";
    internal const string GenericFailure = "復元に失敗しました";
    internal const string PartialOverwriteNote = " (元の場所のファイルは上書き途中の可能性があります)";

    private readonly ILogger _log;
    private readonly Action<string, string, bool> _copy;
    private readonly Func<string, FileAttributes> _targetAttributes;
    private readonly Func<string, bool> _sourceIsRealLink;

    public RestoreRunner(ILogger log) : this(log, static (src, dst, overwrite) => File.Copy(src, dst, overwrite)) { }

    /// <summary>
    /// テスト用: コピー (既定は File.Copy(src, dst, overwrite)。どちらも \\?\ 付きのパス) と、先のファイル本体の属性の読み取り
    /// (既定は File.GetAttributes。\\?\ 付きのパス) を差し替える。読み取りの差し替えは先のファイル本体だけに効き、
    /// 親フォルダーの鎖と元の根の確認は常に実際の File.GetAttributes で行う。投げた例外の分類 (無い / 見に行けない) は本番と同じ。
    /// sourceIsRealLink は復元元 (\\?\ 付きのパス) が実リンクかの判定 (既定は先の確認と同じ Probe の規則)。
    /// </summary>
    internal RestoreRunner(ILogger log, Action<string, string, bool> copy, Func<string, FileAttributes>? targetAttributes = null,
        Func<string, bool>? sourceIsRealLink = null)
    {
        _log = log;
        _copy = copy;
        _targetAttributes = targetAttributes ?? File.GetAttributes;
        _sourceIsRealLink = sourceIsRealLink ?? (static path => Probe(path).State == EntryState.Link);
    }

    /// <summary>&lt;desktop&gt;\復元\yyyyMMdd-HHmmss (InvariantCulture。和暦の PC でも西暦の数字)。</summary>
    public static string ExtractRoot(string desktopPath, DateTimeOffset now)
        => Path.Combine(desktopPath, ExtractFolderName, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

    /// <summary>
    /// 元の場所に既に在るファイルの数 (上書きの確認を出すかどうか)。File.GetAttributes が投げなければ在る (Existing)。
    /// 見に行けないもの (FileNotFound / DirectoryNotFound 以外の例外) は Unverified に数える (確認を出す側に倒す。
    /// 実行すると、方針によらずその項目は「復元先を見に行けません」で失敗する)。
    /// 表示名が設定に無い項目と、先のパスが正しくない項目は数えない (実行すると失敗になる)。
    /// </summary>
    /// <exception cref="OperationCanceledException">ct が取り消された (項目ごとに確かめる)。</exception>
    public ConflictCount CountConflicts(IReadOnlyList<RestoreEntry> entries, IReadOnlyDictionary<string, string> sourcePathsByDisplayName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(sourcePathsByDisplayName);
        var existing = 0;
        var unverified = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var target = ResolveOriginal(entry, sourcePathsByDisplayName);
            if (target.Error is not null)
                continue;
            switch (Probe(LongPath.Extend(target.FilePath!), _targetAttributes).State)
            {
                case EntryState.Missing:
                    break;
                case EntryState.Unreadable:
                    unverified++;
                    break;
                case EntryState.Plain:
                case EntryState.Link:
                    existing++;
                    break;
            }
        }
        return new ConflictCount(existing, unverified);
    }

    /// <summary>
    /// 項目を順にコピーする。処理はスレッドプールで行う (UI のスレッドを止めない)。項目ごとの失敗は例外にせず Failures に入れる。
    /// 1 件ごとに progress.Report(処理済み件数)。取り消しは項目の境界で確かめ、そこまでに復元したものは残す。
    /// </summary>
    /// <param name="extractRoot">Extract のときの取り出し先 (完全修飾)。無ければ作る。ToOriginal では使わない。</param>
    /// <param name="sourcePathsByDisplayName">ToOriginal のときの表示名 → 元フォルダー。Extract では使わない。</param>
    /// <exception cref="ArgumentException">Extract で extractRoot が完全修飾のパスでない。</exception>
    /// <exception cref="OperationCanceledException">ct が取り消された。</exception>
    public Task<RestoreResult> RestoreAsync(IReadOnlyList<RestoreEntry> entries, RestoreMode mode, string? extractRoot,
        IReadOnlyDictionary<string, string> sourcePathsByDisplayName, ConflictPolicy conflicts, IProgress<int>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(sourcePathsByDisplayName);
        string? root = null;
        if (mode == RestoreMode.Extract)
        {
            if (string.IsNullOrEmpty(extractRoot) || !Path.IsPathFullyQualified(extractRoot))
                throw new ArgumentException($"完全修飾のパスではありません: {extractRoot}", nameof(extractRoot));
            root = NormalizeRoot(extractRoot);
        }
        return Task.Run(() => Restore(entries, mode, root, sourcePathsByDisplayName, conflicts, progress, ct), ct);
    }

    private RestoreResult Restore(IReadOnlyList<RestoreEntry> entries, RestoreMode mode, string? extractRoot,
        IReadOnlyDictionary<string, string> sources, ConflictPolicy conflicts, IProgress<int>? progress, CancellationToken ct)
    {
        // 先のパスを 1 回だけ決める (重なりの判定と書き込みで同じ答えを使う)。
        var targets = new Target[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            targets[i] = mode switch
            {
                RestoreMode.Extract => ResolveExtract(entries[i], extractRoot!),
                RestoreMode.ToOriginal => ResolveOriginal(entries[i], sources),
            };
        }

        // 同じ先を指す項目が 2 つ以上あると、後の 1 件が先の 1 件を黙って上書きし、件数がファイルの数より多くなる。どれも書かない。
        var duplicates = targets.Where(t => t.Error is null)
            .GroupBy(t => t.FilePath!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rootChecks = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var plainFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Extract: extractRoot の上位 (<desktop> と <desktop>\復元) のうち既に在るものに実リンクがあれば、その実行の全項目を書かない。
        // extractRoot 自身がまだ無いと項目ごとの鎖はそこで止まるので、上位はここで見る。
        string? upperError = null;
        if (mode == RestoreMode.Extract && CheckChain(UpperFolders(extractRoot!), plainFolders) is { } upper)
        {
            upperError = upper.Error;
            var detail = upper.Detail is null ? "" : $": {upper.Detail}";
            _log.Warn(Module, $"取り出し先の上の階層を確かめられないため、何も書きません: {extractRoot} ({upperError}{detail})");
        }

        var restored = 0;
        var skipped = 0;
        var failures = new List<(RestoreEntry Entry, string Error)>();
        var destination = mode switch
        {
            RestoreMode.Extract => extractRoot!,
            RestoreMode.ToOriginal => "元の場所",
        };

        for (var i = 0; i < entries.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                _log.Warn(Module, $"復元を取り消しました: {restored} 件を復元した時点 (飛ばした {skipped} 件、失敗 {failures.Count} 件、残り {entries.Count - i} 件) → {destination}");
                ct.ThrowIfCancellationRequested();
            }

            var entry = entries[i];
            var target = targets[i];
            var error = target.Error ?? upperError;
            if (error is null && duplicates.Contains(target.FilePath!))
                error = DuplicateTarget;
            if (error is null && mode == RestoreMode.ToOriginal)
            {
                if (!rootChecks.TryGetValue(target.Root, out error))
                {
                    error = CheckSourceRoot(target.Root);
                    rootChecks[target.Root] = error;
                }
            }

            // ToOriginal: 書く直前に元の根を確かめ直す (初回の判定の後に外付けが外れた・差し替えられたとき、
            // CreateDirectory が根ごと作り直して元のつもりで別の場所へ書かないため)。失敗は以後の項目にも使う。
            Func<string?>? recheckRoot = mode == RestoreMode.ToOriginal
                ? () => rootChecks[target.Root] = CheckSourceRoot(target.Root)
                : null;
            var outcome = error is null ? RestoreOne(entry, target, conflicts, plainFolders, recheckRoot) : Outcome.Failed(error);
            switch (outcome.Kind)
            {
                case OutcomeKind.Restored:
                    restored++;
                    break;
                case OutcomeKind.Skipped:
                    skipped++;
                    break;
                case OutcomeKind.Failed:
                    failures.Add((entry, outcome.Error!));
                    // 利用者に見せるのは固定文だけ。生の例外文は相対パスと一緒にログにだけ書く。
                    var detail = outcome.Detail is null ? "" : $": {outcome.Detail}";
                    _log.Warn(Module, $"復元できませんでした: {entry.DisplayName}\\{entry.RelativePath} ({outcome.Error}{detail})");
                    break;
            }
            progress?.Report(i + 1);
        }

        // Restored は先の大きさまで確かめた件数。
        _log.Info(Module, $"復元を終えました: 復元 {restored} 件 (大きさを確認済み)、飛ばした {skipped} 件、失敗 {failures.Count} 件 → {destination}");
        return new RestoreResult(restored, skipped, failures);
    }

    /// <summary>
    /// 1 件をコピーして確かめる。先の親フォルダーの鎖と先のファイル本体を見てから書く。
    /// recheckRoot (ToOriginal) はフォルダーを作る直前に元の根を確かめ直し、問題があればその理由を返す。
    /// </summary>
    private Outcome RestoreOne(RestoreEntry entry, Target target, ConflictPolicy conflicts, HashSet<string> plainFolders,
        Func<string?>? recheckRoot)
    {
        var chainFailure = CheckChain(target.Chain, plainFolders);
        if (chainFailure is not null)
            return chainFailure.Value;

        var file = target.FilePath!;
        var dst = LongPath.Extend(file);
        var existing = Probe(dst, _targetAttributes);
        switch (existing.State)
        {
            case EntryState.Missing:
                break;
            case EntryState.Unreadable:
                // 見に行けなかった先は、方針によらず失敗にして書かない。「飛ばした」(在ると確かめた) に数えない。
                return Outcome.Failed(TargetUnreadable, existing.Error);
            case EntryState.Plain:
            case EntryState.Link:
                switch (conflicts)
                {
                    case ConflictPolicy.SkipExisting:
                        return Outcome.Skip;
                    case ConflictPolicy.Overwrite:
                        if (existing.State == EntryState.Link)
                            return Outcome.Failed(ReparsePoint);
                        break;
                }
                break;
        }

        // 確かめに使う大きさは、走査の時点 (entry.Bytes) ではなくコピー直前の元の大きさ (走査の後に変わったファイルでも正しく照合する)。
        var src = LongPath.Extend(entry.FullPath);

        // 元 (保存先の中のファイル) が実リンクなら読まない: コピーはリンクの先 (保存先の外でありうる) を読んで書くことになる。
        if (_sourceIsRealLink(src))
            return Outcome.Failed(SourceReparsePoint);

        long expected;
        try
        {
            expected = new FileInfo(src).Length;
        }
        catch (Exception e)
        {
            return Outcome.Failed(SourceUnreadable, e.Message);
        }

        if (recheckRoot?.Invoke() is { } rootError)
            return Outcome.Failed(rootError);

        try
        {
            Directory.CreateDirectory(LongPath.Extend(file[..file.LastIndexOf('\\')]));
        }
        catch (Exception e)
        {
            return Outcome.Failed(DescribeFailure(e), e.Message);
        }

        // SkipExisting は上書き禁止でコピーする: 確かめた後に先へ現れたファイルを上書きしない。
        var overwrite = conflicts switch
        {
            ConflictPolicy.Overwrite => true,
            ConflictPolicy.SkipExisting => false,
        };
        // 在ったファイルへ上書きを始めたあとに失敗したら、元の場所のファイルが壊れているかもしれないと添える。
        var replacing = overwrite && existing.State == EntryState.Plain;
        string AfterCopyStarted(string error) => replacing ? error + PartialOverwriteNote : error;
        try
        {
            _copy(src, dst, overwrite);
        }
        catch (IOException e) when (!overwrite && IsAlreadyExists(e))
        {
            _log.Info(Module, $"確かめた後に復元先へ現れたので飛ばしました: {entry.DisplayName}\\{entry.RelativePath}");
            return Outcome.Skip;
        }
        catch (UnauthorizedAccessException e)
        {
            // アクセス拒否は CopyFileEx が書き始める前に拒む (先を開けない) ので、元の場所のファイルは上書き途中ではない。
            return Outcome.Failed(DescribeFailure(e), e.Message);
        }
        catch (Exception e)
        {
            return Outcome.Failed(AfterCopyStarted(DescribeFailure(e)), e.Message);
        }

        long actual;
        try
        {
            actual = new FileInfo(dst).Length;
        }
        catch (Exception e)
        {
            return Outcome.Failed(AfterCopyStarted(VerifyFailed), e.Message);
        }
        return actual == expected ? Outcome.Done : Outcome.Failed(AfterCopyStarted(SizeMismatch));
    }

    /// <summary>
    /// ToOriginal の元の根を見る。在るフォルダーなら null。無い・フォルダーでない → 元フォルダーが見つかりません。
    /// それ以外の失敗 (アクセス拒否、切断) → 元フォルダーを見に行けません (生の例外文はログへ)。どちらでもその表示名の項目は書かない。
    /// </summary>
    private string? CheckSourceRoot(string root)
    {
        try
        {
            var attributes = File.GetAttributes(LongPath.Extend(root));
            return (attributes & FileAttributes.Directory) != 0 ? null : SourceRootMissing;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return SourceRootMissing;
        }
        catch (Exception e)
        {
            _log.Warn(Module, $"{SourceRootUnreadable}: {root} ({e.Message})");
            return SourceRootUnreadable;
        }
    }

    /// <summary>
    /// 先の親フォルダーの鎖を浅い順に見る。最初に無かったところで止める (その下は作る)。
    /// 実リンク → 再解析ポイント、見に行けない → 復元先を見に行けません (生の例外文は Detail)。
    /// フォルダーでないもの (ファイル) は CreateDirectory の例外に任せる。
    /// 在る普通のフォルダーだと確かめたものは 1 回の実行の中で使い回す。
    /// </summary>
    private static Outcome? CheckChain(IReadOnlyList<string> chain, HashSet<string> plainFolders)
    {
        foreach (var folder in chain)
        {
            if (plainFolders.Contains(folder))
                continue;
            var check = Probe(LongPath.Extend(folder));
            switch (check.State)
            {
                case EntryState.Missing:
                    return null;
                case EntryState.Link:
                    return Outcome.Failed(ReparsePoint);
                case EntryState.Unreadable:
                    return Outcome.Failed(TargetUnreadable, $"{folder}: {check.Error}");
                case EntryState.Plain:
                    plainFolders.Add(folder);
                    break;
            }
        }
        return null;
    }

    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);
    private const int ErrorBadNetPath = unchecked((int)0x80070035);
    private const int ErrorDevNotExist = unchecked((int)0x80070037);
    private const int ErrorNetNameDeleted = unchecked((int)0x80070040);
    private const int ErrorBadNetName = unchecked((int)0x80070043);

    /// <summary>
    /// 書き込み (フォルダーの作成・コピー) の失敗を、利用者に見せる固定文に分ける。生の例外文は画面に出さない (ログへ)。
    /// 権限 → 読み取り専用か…、共有違反 → 使用中、切断・パス不在 → 届きません、長いパス → 長すぎます、それ以外 → 復元に失敗しました。
    /// </summary>
    internal static string DescribeFailure(Exception e) => e switch
    {
        UnauthorizedAccessException => NoPermission,
        PathTooLongException => PathTooLong,
        DirectoryNotFoundException or DriveNotFoundException => Unreachable,
        IOException { HResult: ErrorSharingViolation or ErrorLockViolation } => InUse,
        IOException { HResult: ErrorBadNetPath or ErrorDevNotExist or ErrorNetNameDeleted or ErrorBadNetName } => Unreachable,
        _ => GenericFailure,
    };

    private const int ErrorFileExists = unchecked((int)0x80070050);
    private const int ErrorAlreadyExists = unchecked((int)0x800700B7);

    /// <summary>上書き禁止のコピーが「既に在る」(ERROR_FILE_EXISTS / ERROR_ALREADY_EXISTS) で失敗したか。</summary>
    private static bool IsAlreadyExists(IOException e) => e.HResult is ErrorFileExists or ErrorAlreadyExists;

    private enum EntryState { Plain, Missing, Link, Unreadable }

    private readonly record struct EntryCheck(EntryState State, string? Error = null);

    /// <summary>
    /// 属性を見る。OS が「無い」と答えたときだけ Missing。再解析ポイントでリンク先を持つもの (実リンク) は Link。
    /// 再解析ポイントでリンク先を読めないものも、書く側に倒さず Link。それ以外の失敗は Unreadable (理由付き)。
    /// </summary>
    private static EntryCheck Probe(string extendedPath, Func<string, FileAttributes>? getAttributes = null)
    {
        FileAttributes attributes;
        try
        {
            attributes = getAttributes is null ? File.GetAttributes(extendedPath) : getAttributes(extendedPath);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new EntryCheck(EntryState.Missing);
        }
        catch (Exception e)
        {
            return new EntryCheck(EntryState.Unreadable, e.Message);
        }

        if ((attributes & FileAttributes.ReparsePoint) == 0)
            return new EntryCheck(EntryState.Plain);
        string? linkTarget;
        try
        {
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(extendedPath) : new FileInfo(extendedPath);
            linkTarget = info.LinkTarget;
        }
        catch (Exception)
        {
            return new EntryCheck(EntryState.Link);
        }
        // OneDrive のプレースホルダーは再解析ポイントだがリンク先が無い (実体はその場所にある)。
        return FolderSizeEstimator.IsRealLink(attributes, linkTarget) ? new EntryCheck(EntryState.Link) : new EntryCheck(EntryState.Plain);
    }

    /// <summary>
    /// 1 件の先。FilePath は \\?\ なしの完全パス。Root は先が留まるべき根。Chain は浅い順に確かめる親フォルダー (\\?\ なし)。
    /// Error が非 null なら先が決まらない (FilePath は null)。
    /// </summary>
    private sealed record Target(string Root, string? FilePath, IReadOnlyList<string> Chain, string? Error);

    private static Target Fail(string error) => new("", null, [], error);

    /// <summary>Extract: &lt;extractRoot&gt;\&lt;DisplayName&gt;\&lt;RelativePath&gt;。鎖は extractRoot 自身から見る。</summary>
    private static Target ResolveExtract(RestoreEntry entry, string root)
    {
        if (!IsPlainSegment(entry.DisplayName) || !IsPlainRelative(entry.RelativePath))
            return Fail(InvalidPath);
        var file = Join(Join(root, entry.DisplayName), entry.RelativePath);
        if (!IsUnder(file, root))
            return Fail(InvalidPath);
        var chain = new List<string> { root };
        chain.AddRange(Ancestors(root, entry.DisplayName + "\\" + entry.RelativePath));
        return new Target(root, file, chain, null);
    }

    /// <summary>ToOriginal: &lt;sourcePaths[DisplayName]&gt;\&lt;RelativePath&gt;。鎖は元の根の次から見る (根そのものは CheckSourceRoot)。</summary>
    private static Target ResolveOriginal(RestoreEntry entry, IReadOnlyDictionary<string, string> sources)
    {
        if (!sources.TryGetValue(entry.DisplayName, out var configured))
            return Fail(UnknownDisplayName);
        if (string.IsNullOrEmpty(configured) || !Path.IsPathFullyQualified(configured) || !IsPlainRelative(entry.RelativePath))
            return Fail(InvalidPath);
        var root = NormalizeRoot(configured);
        var file = Join(root, entry.RelativePath);
        if (!IsUnder(file, root))
            return Fail(InvalidPath);
        return new Target(root, file, Ancestors(root, entry.RelativePath), null);
    }

    /// <summary>
    /// extractRoot の親の親 (&lt;desktop&gt;) と親 (&lt;desktop&gt;\復元) を浅い順に (ドライブの根に届いたらそこまで)。
    /// &lt;desktop&gt; 自身が実リンク (シンボリック リンク・ジャンクション) でも書かない。既知フォルダーの移動はリンクではないので通る。
    /// </summary>
    private static List<string> UpperFolders(string extractRoot)
    {
        var folders = new List<string>(2);
        var parent = Path.GetDirectoryName(extractRoot);
        if (parent is null)
            return folders;
        var grandparent = Path.GetDirectoryName(parent);
        if (grandparent is not null)
            folders.Add(grandparent);
        folders.Add(parent);
        return folders;
    }

    /// <summary>root\rel のうち、root より下で最後の 1 つ (ファイル名) より手前のフォルダーを浅い順に。</summary>
    private static List<string> Ancestors(string root, string rel)
    {
        var segments = rel.Split('\\');
        var folders = new List<string>(segments.Length - 1);
        var path = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            path = Join(path, segments[i]);
            folders.Add(path);
        }
        return folders;
    }

    /// <summary>
    /// 根を Path.GetFullPath で正規化し、末尾の区切りを落とす (ドライブの根 "E:\" はそのまま)。
    /// \\?\ を付けたパスは Win32 の正規化を受けないので、付ける前にここで正規化しておく。
    /// </summary>
    private static string NormalizeRoot(string root)
    {
        var full = Path.GetFullPath(root);
        var trimmed = full.TrimEnd('\\');
        return trimmed.Length < (Path.GetPathRoot(full)?.Length ?? 0) ? full : trimmed;
    }

    private static string Join(string root, string relative)
        => root.EndsWith('\\') ? root + relative : root + "\\" + relative;

    /// <summary>
    /// 相対パスが根の中に留まる形か (Staging と同じ規則)。\\?\ 付きのパスは . / .. を解決しないので、セグメントで判定する:
    /// 空・"."・".." のセグメント、ドライブ指定やストリーム名の ":"、\\?\ の下で区切りにならない "/" は不可。
    /// </summary>
    private static bool IsPlainRelative(string rel)
    {
        if (string.IsNullOrEmpty(rel) || rel.Contains(':') || rel.Contains('/'))
            return false;
        foreach (var segment in rel.Split('\\'))
        {
            if (!IsPlainSegment(segment))
                return false;
        }
        return true;
    }

    private static bool IsPlainSegment(string segment)
        => !string.IsNullOrEmpty(segment) && segment != "." && segment != ".."
           && segment.IndexOfAny(['\\', '/', ':']) < 0;

    /// <summary>path が root の下 (root そのものではない) か。大文字小文字は区別しない。</summary>
    private static bool IsUnder(string path, string root)
    {
        var prefix = root.EndsWith('\\') ? root : root + "\\";
        return path.Length > prefix.Length && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private enum OutcomeKind { Restored, Skipped, Failed }

    /// <param name="Error">利用者に見せる固定文。</param>
    /// <param name="Detail">ログにだけ書く生の理由 (例外のメッセージ)。</param>
    private readonly record struct Outcome(OutcomeKind Kind, string? Error = null, string? Detail = null)
    {
        public static Outcome Done => new(OutcomeKind.Restored);

        public static Outcome Skip => new(OutcomeKind.Skipped);

        public static Outcome Failed(string error, string? detail = null) => new(OutcomeKind.Failed, error, detail);
    }
}
