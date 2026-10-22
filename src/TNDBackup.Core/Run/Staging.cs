using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Run;

/// <param name="Moved">移動先の属性を読み戻せた (退避できたと確かめた) 数。</param>
/// <param name="Failures">退避できなかった項目の相対パスと理由。</param>
public sealed record StagingResult(int Moved, IReadOnlyList<(string RelativePath, string Error)> Failures);

/// <summary>
/// 本番の複製で消える・上書きされる旧版を、複製の前に _deleted\yyyyMMdd\&lt;表示名&gt; へ移す。
/// 全ファイル操作は \\?\ 付きのパスで行う (末尾の空白・ピリオドを持つ名前と 260 文字を超えるパスを、Win32 の正規化で
/// 別の名前に化けさせない)。mirrorRoot と退避先の外には触れない。
/// </summary>
public sealed class Staging
{
    const string Module = "Staging";

    /// <summary>複製側にその旧版が無かった (OS が「無い」と答えた)。</summary>
    internal const string SourceMissing = "元ファイルなし";

    /// <summary>相対パスがルートの外を指す、または完全修飾など相対パスとして扱えない。</summary>
    internal const string OutOfRange = "範囲外";

    /// <summary>ERROR_NOT_SAME_DEVICE (別のボリュームへは移動できない)。</summary>
    const int ErrorNotSameDevice = unchecked((int)0x80070011);

    readonly ILogger _log;
    readonly Action<string, string> _move;

    public Staging(ILogger log) : this(log, static (src, dst) => File.Move(src, dst, overwrite: true)) { }

    /// <summary>テスト用: 移動 (既定は File.Move(src, dst, overwrite: true)) を差し替える。</summary>
    internal Staging(ILogger log, Action<string, string> move)
    {
        _log = log;
        _move = move;
    }

    /// <summary>
    /// Extras と Overwrites の各項目を mirrorRoot\RelativePath から deletedDayPathForDisplayName\RelativePath へ移す
    /// (Overwrites の FullPath は元側のパスなので使わない)。移動先の親フォルダーは作る。同じ日に退避済みの同名は上書きする。
    /// 項目ごとの失敗は例外にせず Failures に入れる。
    /// </summary>
    /// <exception cref="ArgumentException">ルートが完全修飾のパスでない。</exception>
    public StagingResult Stage(ChangeSet cs, string mirrorRoot, string deletedDayPathForDisplayName)
    {
        var mirror = NormalizeRoot(mirrorRoot, nameof(mirrorRoot));
        var deleted = NormalizeRoot(deletedDayPathForDisplayName, nameof(deletedDayPathForDisplayName));
        var moved = 0;
        var failures = new List<(string RelativePath, string Error)>();
        foreach (var item in cs.Extras.Concat(cs.Overwrites))
        {
            var error = StageOne(item.RelativePath, mirror, deleted);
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
    string? StageOne(string rel, string mirror, string deleted)
    {
        if (!IsPlainRelative(rel))
            return OutOfRange;
        var srcPlain = mirror + "\\" + rel;
        var dstPlain = deleted + "\\" + rel;
        if (!IsUnder(srcPlain, mirror) || !IsUnder(dstPlain, deleted))
            return OutOfRange;
        var src = LongPath.Extend(srcPlain);
        var dst = LongPath.Extend(dstPlain);

        // 先に元を見る (無いものに移動先のフォルダーを作らない)。「見に行けなかった」は「無い」にしない。
        var missing = ProbeSourceMissing(src, out var probeError);
        if (missing)
            return SourceMissing;
        if (probeError is not null)
            return probeError;

        try
        {
            Directory.CreateDirectory(LongPath.Extend(dstPlain[..dstPlain.LastIndexOf('\\')]));
        }
        catch (Exception e)
        {
            return e.Message;
        }

        var copiedAcrossVolumes = false;
        try
        {
            _move(src, dst);
        }
        catch (IOException e) when (e.HResult == ErrorNotSameDevice)
        {
            try
            {
                File.Copy(src, dst, overwrite: true);
                copiedAcrossVolumes = true;
            }
            catch (Exception ce)
            {
                return ce.Message;
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // File.Move は見に行けなかった元も FileNotFound にする。元が本当に無いときだけ「元ファイルなし」。
            return ProbeSourceMissing(src, out _) ? SourceMissing : e.Message;
        }
        catch (Exception e)
        {
            return e.Message;
        }

        // 移動が成功を返しても、移動先を読み戻せるまでは退避したと数えない。
        try
        {
            File.GetAttributes(dst);
        }
        catch (Exception e)
        {
            return $"移動先を確認できません: {e.Message}";
        }

        if (copiedAcrossVolumes)
        {
            // 旧版は移動先に在ると確かめたあとで元を消す。消せなくても本番の複製が上書き・削除するので退避は済んでいる。
            try
            {
                File.Delete(src);
            }
            catch (Exception e)
            {
                _log.Warn(Module, $"別ボリュームへ複写しましたが、複製側の元を消せませんでした: {rel} ({e.Message})");
            }
        }
        return null;
    }

    /// <summary>OS が「無い」と答えたときだけ true。それ以外の失敗は error に入れて false。</summary>
    static bool ProbeSourceMissing(string extendedPath, out string? error)
    {
        error = null;
        try
        {
            File.GetAttributes(extendedPath);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            return false;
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
    /// "/" も区切りとして見る。
    /// </summary>
    static bool IsPlainRelative(string rel)
    {
        if (rel.Length == 0 || rel.Contains(':'))
            return false;
        foreach (var segment in rel.Split('\\', '/'))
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
