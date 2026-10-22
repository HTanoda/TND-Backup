using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Run;

/// <param name="Moved">移動先の属性を読み戻せ、元が無くなったことも確かめた (退避できたと確かめた) 数。</param>
/// <param name="Failures">退避できなかった項目の相対パスと理由。</param>
public sealed record StagingResult(int Moved, IReadOnlyList<(string RelativePath, string Error)> Failures);

/// <summary>
/// 本番の複製で消える・上書きされる旧版を、複製の前に _deleted\yyyyMMdd\&lt;表示名&gt; へ移す。
/// 全ファイル操作は \\?\ 付きのパスで行う (末尾の空白・ピリオドを持つ名前と 260 文字を超えるパスを、Win32 の正規化で
/// 別の名前に化けさせない)。mirrorRoot と退避先の外には触れない: 相対パスの形を確かめ、さらに途中のフォルダーと
/// ファイル本体が再解析ポイント (ジャンクション・シンボリックリンク) なら触らない (文字列の上ではルート配下でも、
/// 実体は保存先の外にあるため)。
/// </summary>
public sealed class Staging
{
    const string Module = "Staging";

    /// <summary>複製側にその旧版が無かった (OS が「無い」と答えた)。</summary>
    internal const string SourceMissing = "元ファイルなし";

    /// <summary>相対パスがルートの外を指す、または完全修飾など相対パスとして扱えない。</summary>
    internal const string OutOfRange = "範囲外";

    /// <summary>相対パスに \\?\ の下で使えない文字 (/) がある。一覧の解析は / を出さない。</summary>
    internal const string InvalidPath = "不正なパス";

    /// <summary>途中のフォルダーかファイル本体が再解析ポイントで、実体が保存先の外にありうる。</summary>
    internal const string ReparsePoint = "再解析ポイント";

    /// <summary>移動が成功を返したのに、元がまだ在る。</summary>
    internal const string MoveIncomplete = "移動未完";

    readonly ILogger _log;
    readonly Action<string, string> _move;

    /// <remarks>
    /// 別ボリュームへの移動は File.Move (MoveFileEx の MOVEFILE_COPY_ALLOWED) で OS が複写 + 削除する。
    /// 失敗は例外になり、その項目の Failure になる。
    /// </remarks>
    public Staging(ILogger log) : this(log, static (src, dst) => File.Move(src, dst, overwrite: true)) { }

    /// <summary>テスト用: 移動 (既定は File.Move(src, dst, overwrite: true)) を差し替える。</summary>
    internal Staging(ILogger log, Action<string, string> move)
    {
        _log = log;
        _move = move;
    }

    /// <summary>
    /// Extras と Overwrites の各項目を mirrorRoot\RelativePath から deletedDayPathForDisplayName\RelativePath へ移す
    /// (Overwrites の FullPath は元側のパスなので使わない)。移動先の親フォルダーは作る。同じ日に退避済みの同名は
    /// 読み取り専用を外して上書きする。項目ごとの失敗は例外にせず Failures に入れる。
    /// 取り消しは項目ごとに確かめる (移し終えた項目は退避先に残る。そこまでの件数をログに残してから投げる)。
    /// </summary>
    /// <exception cref="ArgumentException">ルートが完全修飾のパスでない。</exception>
    /// <exception cref="OperationCanceledException">取り消された。</exception>
    public StagingResult Stage(ChangeSet cs, string mirrorRoot, string deletedDayPathForDisplayName, CancellationToken ct = default)
    {
        var mirror = NormalizeRoot(mirrorRoot, nameof(mirrorRoot));
        var deleted = NormalizeRoot(deletedDayPathForDisplayName, nameof(deletedDayPathForDisplayName));
        var folders = new Dictionary<string, FolderCheck>(StringComparer.OrdinalIgnoreCase);
        var moved = 0;
        var failures = new List<(string RelativePath, string Error)>();
        foreach (var item in cs.Extras.Concat(cs.Overwrites))
        {
            if (ct.IsCancellationRequested)
            {
                _log.Warn(Module, $"退避を取り消しました: {moved} 件を移した時点 (失敗 {failures.Count} 件) → {deleted}");
                ct.ThrowIfCancellationRequested();
            }
            var error = StageOne(item.RelativePath, mirror, deleted, folders);
            if (error is null)
            {
                moved++;
                continue;
            }
            failures.Add((item.RelativePath, error));
            _log.Warn(Module, $"退避できませんでした: {item.RelativePath} ({error})");
        }
        _log.Info(Module, $"退避しました: {moved} 件 (失敗 {failures.Count} 件) → {deleted}");
        return new StagingResult(moved, failures);
    }

    /// <returns>退避できたら null、できなければ理由。</returns>
    string? StageOne(string rel, string mirror, string deleted, Dictionary<string, FolderCheck> folders)
    {
        if (rel.Contains('/'))
            return InvalidPath;
        if (!IsPlainRelative(rel))
            return OutOfRange;
        var srcPlain = mirror + "\\" + rel;
        var dstPlain = deleted + "\\" + rel;
        if (!IsUnder(srcPlain, mirror) || !IsUnder(dstPlain, deleted))
            return OutOfRange;
        var src = LongPath.Extend(srcPlain);
        var dst = LongPath.Extend(dstPlain);
        var segments = rel.Split('\\');

        // 複製側: 途中のフォルダー → ファイル本体。無いものに移動先のフォルダーを作らない。「見に行けなかった」は「無い」にしない。
        var mirrorFolders = CheckFolders(mirror, segments, folders);
        switch (mirrorFolders.State)
        {
            case FolderState.Missing: return SourceMissing;
            case FolderState.ReparsePoint: return ReparsePoint;
            case FolderState.Unreadable: return mirrorFolders.Error;
        }
        var source = Probe(src);
        switch (source.State)
        {
            case FolderState.Missing: return SourceMissing;
            case FolderState.ReparsePoint: return ReparsePoint;
            case FolderState.Unreadable: return source.Error;
        }

        // 退避先: 既に在る途中のフォルダーと、同名の退避済みファイル。
        var deletedFolders = CheckFolders(deleted, segments, folders);
        switch (deletedFolders.State)
        {
            case FolderState.ReparsePoint: return ReparsePoint;
            case FolderState.Unreadable: return deletedFolders.Error;
        }
        var existing = Probe(dst);
        switch (existing.State)
        {
            case FolderState.ReparsePoint: return ReparsePoint;
            case FolderState.Unreadable: return existing.Error;
            case FolderState.Plain when (existing.Attributes & FileAttributes.ReadOnly) != 0:
                // robocopy は属性を写すので、同じ日の 1 回目に退避した旧版が読み取り専用のことがある。上書きできるよう外す。
                try
                {
                    File.SetAttributes(dst, existing.Attributes & ~FileAttributes.ReadOnly);
                }
                catch (Exception e)
                {
                    return e.Message;
                }
                break;
        }

        try
        {
            Directory.CreateDirectory(LongPath.Extend(dstPlain[..dstPlain.LastIndexOf('\\')]));
        }
        catch (Exception e)
        {
            return e.Message;
        }

        try
        {
            _move(src, dst);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // File.Move は見に行けなかった元も FileNotFound にする。元が本当に無いときだけ「元ファイルなし」。
            return Probe(src).State == FolderState.Missing ? SourceMissing : e.Message;
        }
        catch (Exception e)
        {
            return e.Message;
        }

        // 移動が成功を返しても、移動先を読み戻せて、元が無くなったと確かめるまでは退避したと数えない
        // (移動先が前から在ると、移動先の確認だけでは何もしなかった移動を見分けられない)。
        try
        {
            File.GetAttributes(dst);
        }
        catch (Exception e)
        {
            return $"移動先を確認できません: {e.Message}";
        }
        var after = Probe(src);
        return after.State switch
        {
            FolderState.Missing => null,
            FolderState.Unreadable => $"移動元が無くなったことを確認できません: {after.Error}",
            _ => MoveIncomplete,
        };
    }

    enum FolderState { Plain, Missing, ReparsePoint, Unreadable }

    readonly record struct FolderCheck(FolderState State, FileAttributes Attributes = 0, string? Error = null);

    /// <summary>
    /// root から相対パスの最後の 1 つ手前までの各フォルダーを浅い順に見て、最初に Plain でなかったものを返す
    /// (全部 Plain なら Plain)。結果は 1 回の Stage の中で使い回す (複製側は退避で変わらない。退避先で Missing だった
    /// フォルダーはこの実行で作るので、その下に前から在るものは無い)。
    /// </summary>
    static FolderCheck CheckFolders(string root, string[] segments, Dictionary<string, FolderCheck> cache)
    {
        var path = root;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            path += "\\" + segments[i];
            if (!cache.TryGetValue(path, out var check))
            {
                check = Probe(LongPath.Extend(path));
                cache[path] = check;
            }
            if (check.State != FolderState.Plain)
                return check;
        }
        return new FolderCheck(FolderState.Plain);
    }

    /// <summary>
    /// 属性を見る。OS が「無い」と答えたときだけ Missing、再解析ポイントなら ReparsePoint、
    /// それ以外の失敗は Unreadable (理由付き)。
    /// </summary>
    static FolderCheck Probe(string extendedPath)
    {
        try
        {
            var attributes = File.GetAttributes(extendedPath);
            return (attributes & FileAttributes.ReparsePoint) != 0
                ? new FolderCheck(FolderState.ReparsePoint, attributes)
                : new FolderCheck(FolderState.Plain, attributes);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new FolderCheck(FolderState.Missing);
        }
        catch (Exception e)
        {
            return new FolderCheck(FolderState.Unreadable, Error: e.Message);
        }
    }

    /// <summary>
    /// ルートを Path.GetFullPath で正規化し、末尾の区切りを落とす (\\?\ 付きは GetFullPath が手を付けないのでそのまま)。
    /// 完全修飾でないルートはカレントディレクトリで意味が変わるので拒否する。
    /// </summary>
    static string NormalizeRoot(string root, string paramName)
    {
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException($"完全修飾のパスではありません: {root}", paramName);
        return Path.GetFullPath(root).TrimEnd('\\');
    }

    /// <summary>
    /// 相対パスがルートの中に留まる形か。\\?\ 付きのパスは . / .. を解決しないので、GetFullPath (末尾の空白を削る) に
    /// 通さずにセグメントで判定する: 空・"."・".." のセグメント、ドライブ指定やストリーム名の ":" を含むものは不可。
    /// / は呼び出し前に「不正なパス」として除いておく。
    /// </summary>
    static bool IsPlainRelative(string rel)
    {
        if (rel.Length == 0 || rel.Contains(':'))
            return false;
        foreach (var segment in rel.Split('\\'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
                return false;
        }
        return true;
    }

    /// <summary>path が root の下 (root そのものではない) か。大文字小文字は区別しない。</summary>
    static bool IsUnder(string path, string root)
        => path.Length > root.Length + 1
           && path[root.Length] == '\\'
           && path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
}
