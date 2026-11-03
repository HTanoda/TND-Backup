using TNDBackup.Core.Logging;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Destination;

/// <summary>
/// Delete の結果。Deleted は消えたことを確かめた件数だけ (削除が返っただけのものは数えない)。
/// Failures は消せなかった・消えたことを確かめられなかったフォルダーと、その理由 (例外のメッセージ)。
/// 削除の前から無かったものはどちらにも数えない (ログに残す)。
/// </summary>
public sealed record CleanupResult(int Deleted, IReadOnlyList<(string Path, string Error)> Failures);

/// <summary>
/// FindExcludedRemnants の結果。Paths は見つけた残り (\\?\ なし、名前順)。
/// Unverified は確かめられなかったフォルダーの数 (一覧を取れなかった、属性を見に行けなかった、
/// 複製のフォルダーがフォルダーでない・再解析ポイントで探さなかった)。0 でないとき、Paths が空でも「残りは無い」とは言えない。
/// </summary>
public sealed record RemnantScan(IReadOnlyList<string> Paths, int Unverified);

/// <summary>
/// 設定から外したバックアップ元の複製 (孤立した複製) と、後から除外したフォルダーの複製の残りを探して消す。
/// 消してよいのは保存先の PC 名フォルダー (layout.MachineRoot) の配下だけで、_deleted と .tndbackup は対象外。
/// Delete は、パスの検証の後、削除を始める直前に保存先の目印を settings.MarkerId と照合し、一致しなければ何も消さない。
/// 再解析ポイント (ジャンクション・シンボリックリンク) はたどらない: 実体が保存先の外にありうるため。
/// </summary>
public sealed class MirrorCleanup(ILogger log)
{
    const string Module = "cleanup";
    const string DirectoriesParam = "directories";   // Delete の引数名 (ArgumentException.ParamName)

    static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>MachineRoot 直下の、_deleted でも既知の表示名でもないフォルダーの完全パス (layout.OrphanMirrors と同じ判定)。</summary>
    public IReadOnlyList<string> FindOrphans(DestinationLayout layout, IEnumerable<string> knownDisplayNames)
        => layout.OrphanMirrors(knownDisplayNames).Select(name => Path.Combine(layout.MachineRoot, name)).ToList();

    /// <summary>
    /// mirrorRoot (1 つの元の複製) の中で、除外の設定に当たるのに残っているフォルダーの完全パス (\\?\ なし、名前順)。
    /// excludePaths: sourceRoot の配下のものだけを、sourceRoot の部分を mirrorRoot に置き換えて写し、属性で有ることを確かめたもの
    /// (途中に再解析ポイントがあるものは返さない)。
    /// excludeDirNames: mirrorRoot を自前で再帰し (\\?\、一覧できないフォルダーは飛ばして Unverified に数える、再解析ポイントには入らない)、
    /// 名前が一致 (大文字小文字は区別しない) したフォルダーを返して、その下には入らない。
    /// 返すものが入れ子になったときは外側だけを返す (外側を消せば内側も消える)。
    /// mirrorRoot が無ければ Paths 空・Unverified 0 (まだ複製していない)。フォルダーでない・再解析ポイントなら探さずに Unverified 1。
    /// </summary>
    /// <exception cref="ArgumentException">sourceRoot / mirrorRoot が完全修飾でない。</exception>
    /// <exception cref="OperationCanceledException">取り消された。</exception>
    /// <exception cref="IOException">mirrorRoot そのものを見に行けない・一覧できない (切断など。元の例外のまま)。</exception>
    /// <exception cref="UnauthorizedAccessException">mirrorRoot そのものへのアクセスが拒否された (元の例外のまま)。</exception>
    public RemnantScan FindExcludedRemnants(
        string sourceRoot,
        string mirrorRoot,
        IReadOnlyList<string> excludeDirNames,
        IReadOnlyList<string> excludePaths,
        CancellationToken ct = default)
    {
        var source = Normalize(sourceRoot, nameof(sourceRoot));
        var mirror = Normalize(mirrorRoot, nameof(mirrorRoot));

        try
        {
            var attributes = File.GetAttributes(LongPath.Extend(mirror));
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
            {
                // 「残りは無い」ではなく「探さない」。確かめていないので 1 に数える。
                log.Warn(Module, $"複製のフォルダーがフォルダーではないか再解析ポイントなので、除外の残りを探しません: {mirror}");
                return new RemnantScan([], 1);
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new RemnantScan([], 0);   // まだ複製していない: 残りは無い
        }
        // それ以外の例外 (アクセス拒否・切断など) は空にせず、そのまま呼び出し側へ出す (「確かめられない」として扱わせる)。

        var found = new List<string>();
        var unverified = 0;

        // 元のパスの前方一致は末尾に区切りを付けて比べる (C:\a\bc を C:\a\b の配下と読まない)
        var sourcePrefix = source.EndsWith('\\') ? source : source + "\\";
        foreach (var excludePath in excludePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(excludePath) || !Path.IsPathFullyQualified(excludePath))
            {
                log.Warn(Module, $"完全修飾でない除外パスは無視します: {excludePath}");
                continue;
            }
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludePath));
            if (!full.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) || full.Length == sourcePrefix.Length)
                continue;   // この元の外、または元の根そのもの (複製全体は返さない)
            var segments = full[sourcePrefix.Length..].Split('\\');
            if (IsReachableDirectory(mirror, segments, out var unreadable))
                found.Add(Path.Combine(mirror, Path.Combine(segments)));
            else if (unreadable)
                unverified++;
        }

        if (excludeDirNames.Count > 0)
            unverified += FindByName(mirror, new HashSet<string>(excludeDirNames, StringComparer.OrdinalIgnoreCase), found, ct);

        // _deleted / .tndbackup を含むパスは Delete の検証が拒む (一覧全体が消せなくなる) ので、候補に出さずログに残す。
        var result = new List<string>();
        foreach (var path in OutermostOnly(found))
        {
            if (HasProtectedSegment(mirror, path))
                log.Warn(Module, $"{DestinationLayout.DeletedDirName} か {DestinationMarker.DirName} を含むので、除外の残りとして扱いません: {path}");
            else
                result.Add(path);
        }
        return new RemnantScan(result, unverified);
    }

    /// <summary>mirror の名前と、mirror から path までの階層に _deleted / .tndbackup があるか (Delete の検証と同じ比べ方)。</summary>
    static bool HasProtectedSegment(string mirror, string path)
    {
        var relative = path.Length > mirror.Length ? path[(mirror.Length + 1)..] : "";
        var segments = relative.Split('\\', StringSplitOptions.RemoveEmptyEntries).Prepend(Path.GetFileName(mirror));
        return segments.Any(IsProtectedName);
    }

    /// <summary>末尾のドット・空白を落とした名前で比べる (Win32 の正規化では _deleted. が _deleted を指す)。</summary>
    static bool IsProtectedName(string segment)
    {
        var trimmed = segment.TrimEnd('.', ' ');
        return string.Equals(trimmed, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase)
               || string.Equals(trimmed, DestinationMarker.DirName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// mirror の下の segments をたどって、最後がフォルダーとして有るか。途中に再解析ポイントがあれば false (先に入らない)。
    /// 無いと言われたら false。見に行けなかったときも false だが、「無い」とは扱わずログに残し unreadable = true。
    /// </summary>
    bool IsReachableDirectory(string mirror, string[] segments, out bool unreadable)
    {
        unreadable = false;
        var current = mirror;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(LongPath.Extend(current));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
            catch (Exception e)
            {
                log.Warn(Module, $"除外の残りを確かめられませんでした: {current} ({e.Message})");
                unreadable = true;
                return false;
            }
            if ((attributes & FileAttributes.Directory) == 0)
                return false;
            if (i < segments.Length - 1 && (attributes & FileAttributes.ReparsePoint) != 0)
            {
                log.Warn(Module, $"途中に再解析ポイントがあるので、除外の残りとして扱いません: {current}");
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 名前が一致するフォルダーを深さによらず探す。一致したフォルダーと再解析ポイントの中には入らない。
    /// 戻り値は一覧を取れなかったフォルダーの数 (その中は確かめていない)。mirror そのものを一覧できないときは元の例外のまま投げる。
    /// </summary>
    int FindByName(string mirror, HashSet<string> names, List<string> found, CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = 0,          // 隠し・システム属性のフォルダーの中も見る
            // 一覧できないフォルダーを黙って空として読まない (true だと、アクセス拒否のフォルダーが例外なしで空になる)
            IgnoreInaccessible = false,
        };
        var unlisted = 0;
        var pending = new Stack<string>();
        pending.Push(mirror);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            List<(string Name, FileAttributes Attributes)> children;
            try
            {
                children = new DirectoryInfo(LongPath.Extend(dir))
                    .EnumerateDirectories("*", options)
                    .Select(d => (d.Name, d.Attributes))
                    .ToList();
            }
            catch (Exception e) when (!ReferenceEquals(dir, mirror) && e is not OperationCanceledException)
            {
                log.Warn(Module, $"一覧を取得できませんでした (この中は確かめていません): {dir} ({e.Message})");
                unlisted++;
                continue;
            }
            foreach (var (name, attributes) in children)
            {
                var path = Path.Combine(dir, name);
                if (names.Contains(name))
                    found.Add(path);   // 一致したら返して、その下には入らない (再解析ポイントでもリンクだけが消える)
                else if ((attributes & FileAttributes.ReparsePoint) == 0)
                    pending.Push(path);
            }
        }
        return unlisted;
    }

    /// <summary>重複を除き、ほかの結果の配下にあるものを落として名前順に並べる。</summary>
    static List<string> OutermostOnly(List<string> paths)
    {
        var sorted = paths.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return sorted
            .Where(p => !sorted.Any(other => p.Length > other.Length
                                             && p.StartsWith(other + "\\", StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// directories を消す。先にすべてを検証し、1 つでも layout.MachineRoot の配下 (直下以下。MachineRoot 自体は不可) でない、
    /// _deleted / .tndbackup を含む、. / .. や空の階層を含む、\\?\ 表記であるものがあれば ArgumentException で何も消さない。
    /// 検証後のパスは正規化 (GetFullPath) を通さず、検証した文字列のまま \\?\ を付けて消す
    /// (正規化は末尾のドットを落とすので、Old. を消すつもりで隣の Old を消してしまう)。
    /// 途中 (MachineRoot を含む) に再解析ポイントがあるものは消さずに Failures へ。消す対象そのものが再解析ポイントならリンクだけを消す。
    /// 削除が返った後に、OS が「無い」と答えたものだけを Deleted に数える。
    /// 保存先の目印は、パスの検証の後、削除を始める直前に照合する (一覧を見て選ぶ間にドライブの差し替えや
    /// ドライブ文字の割り当て変更が起きても、同じ形のパスをした別の保存先の複製を消さないため)。
    /// 2 件目からは各件の直前にも照合し、一致しない・確かめられないときはその件と残りを Failures に入れて止める
    /// (消している間の差し替えに備える。既に消した分は Deleted のまま)。
    /// </summary>
    /// <exception cref="ArgumentException">machineName が不正、または検証に通らないパスが含まれる (何も消していない)。</exception>
    /// <exception cref="MarkerVerificationException">保存先の目印が settings.MarkerId と一致しない・無い・壊れている (何も消していない)。</exception>
    /// <exception cref="IOException">目印を読めなかった (切断など。元の例外のまま。何も消していない)。</exception>
    /// <exception cref="OperationCanceledException">取り消された (それまでに消したものは消えたまま。件数はログに残す)。</exception>
    public CleanupResult Delete(DestinationSettings settings, string machineName, IReadOnlyList<string> directories, CancellationToken ct = default)
        => Delete(settings, machineName, directories, ct, verifyOverride: null);

    /// <param name="verifyOverride">テスト用: 目印の照合 (呼ばれるたびに結果を返す)。null なら DestinationMarker.Verify。</param>
    internal CleanupResult Delete(DestinationSettings settings, string machineName, IReadOnlyList<string> directories, CancellationToken ct,
        Func<MarkerVerification>? verifyOverride)
    {
        var verify = verifyOverride ?? (() => DestinationMarker.Verify(settings.Path, settings.MarkerId));
        var layout = new DestinationLayout(settings.Path, machineName);
        var rawRoot = Path.TrimEndingDirectorySeparator(layout.MachineRoot);
        var root = Normalize(rawRoot, nameof(settings));
        var targets = directories.Select(d => (Given: d, Validated: ValidateTarget(root, rawRoot, d))).ToList();

        // 照合は検証の後、削除の直前に 1 回だけ (ここより前で照合すると、検証の時間だけ削除から遠くなる)
        var verification = verify();
        if (verification != MarkerVerification.Ok)
        {
            log.Warn(Module, $"保存先の目印が一致しないため、削除を行いませんでした: {settings.Path} ({verification})");
            throw new MarkerVerificationException(settings.Path, verification);
        }

        var deleted = 0;
        var failures = new List<(string Path, string Error)>();
        for (var i = 0; i < targets.Count; i++)
        {
            var (given, (target, segments)) = targets[i];
            if (ct.IsCancellationRequested)
                Cancelled(deleted, ct);

            // 2 件目からは各件の直前にも照合する (1 件目は上の照合がその直前)。一致しなければこの件と残りを消さずに止める
            // (既に消した分は Deleted のまま)。照合が投げた (切断など) ときも消す側に倒さず止める。
            if (i > 0)
            {
                var stop = Reverify(verify, settings.Path);
                if (stop is not null)
                {
                    for (var j = i; j < targets.Count; j++)
                        failures.Add((targets[j].Given, stop));
                    log.Warn(Module, $"{stop}: 残り {targets.Count - i} 件を削除していません ({settings.Path})");
                    break;
                }
            }

            var blocked = CheckPath(root, segments, out var absent);
            if (absent)
            {
                log.Warn(Module, $"削除の前から見つかりません (数えません): {target}");
                continue;
            }
            if (blocked is not null)
            {
                log.Warn(Module, $"削除しません: {target} ({blocked})");
                failures.Add((given, blocked));
                continue;
            }

            try
            {
                SafeDelete.Directory(target, ct);
            }
            catch (OperationCanceledException)
            {
                log.Warn(Module, $"削除の途中で取り消しました (一部が残っていることがあります): {target}");
                Cancelled(deleted, ct);
                throw;
            }
            catch (Exception e)
            {
                log.Error(Module, $"削除できませんでした: {target}", e);
                failures.Add((given, e.Message));
                continue;
            }

            // 削除が返っても消えたとは限らない (削除保留など)。OS が「無い」と答えたときだけ数える。
            try
            {
                File.GetAttributes(LongPath.Extend(target));
                const string message = "削除を要求しましたが残っています";
                log.Warn(Module, $"{message}: {target}");
                failures.Add((given, message));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                deleted++;
                log.Info(Module, $"削除しました: {target}");
            }
            catch (Exception e)
            {
                var message = $"削除を要求しましたが、消えたことを確認できません ({e.Message})";
                log.Warn(Module, $"{message}: {target}");
                failures.Add((given, message));
            }
        }

        // Failures には「削除を要求したが消えたことを確かめられない」ものも入る (消えていないとは言い切れない)。
        log.Info(Module, $"対象から外れた複製の整理: {deleted} 件を削除、{failures.Count} 件は削除できなかったか、消えたことを確認できませんでした");
        return new CleanupResult(deleted, failures);
    }

    internal const string MarkerChangedMidway = "保存先の目印が一致しないため中止しました";
    internal const string MarkerUnreadableMidway = "保存先の目印を確かめられないため中止しました";

    /// <summary>途中の照合。Ok なら null、それ以外は残りを止める理由 (一致しない / 確かめられない)。</summary>
    string? Reverify(Func<MarkerVerification> verify, string destination)
    {
        try
        {
            var verification = verify();
            if (verification == MarkerVerification.Ok)
                return null;
            log.Warn(Module, $"保存先の目印が途中で一致しなくなりました: {destination} ({verification})");
            return MarkerChangedMidway;
        }
        catch (Exception e)
        {
            log.Warn(Module, $"保存先の目印を途中で確かめられませんでした: {destination} ({e.Message})");
            return MarkerUnreadableMidway;
        }
    }

    void Cancelled(int deleted, CancellationToken ct)
    {
        log.Warn(Module, $"整理を取り消しました: {deleted} 件を削除した時点");
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// path が root (正規化済みの MachineRoot) または rawRoot (layout のままの MachineRoot) の配下であることを確かめ、
    /// 正規化済みの root に配下の階層を連ねた削除用のパスと、その階層を返す。
    /// </summary>
    static (string Target, string[] Segments) ValidateTarget(string root, string rawRoot, string path)
    {
        if (string.IsNullOrEmpty(path))
            throw new ArgumentException("削除するフォルダーのパスが空です。", DirectoriesParam);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException($"\\\\?\\ 表記のパスは指定できません: {path}", DirectoriesParam);

        string? relative = null;
        foreach (var prefix in new[] { root, rawRoot })
        {
            if (path.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            {
                relative = path[(prefix.Length + 1)..];
                break;
            }
        }
        if (relative is null)
            throw new ArgumentException($"保存先の PC 名フォルダーの中ではありません: {path}", DirectoriesParam);
        relative = relative.TrimEnd('\\');
        if (relative.Length == 0)
            throw new ArgumentException($"PC 名フォルダーそのものは削除できません: {path}", DirectoriesParam);

        var segments = relative.Split('\\');
        foreach (var segment in segments)
        {
            if (segment.TrimEnd('.', ' ').Length == 0 || segment.IndexOfAny(InvalidNameChars) >= 0)
                throw new ArgumentException($"パスに使えない階層が含まれています: {path}", DirectoriesParam);
            if (IsProtectedName(segment))
                throw new ArgumentException($"{DestinationLayout.DeletedDirName} と {DestinationMarker.DirName} の中は削除できません: {path}", DirectoriesParam);
        }
        return (root + "\\" + string.Join('\\', segments), segments);
    }

    /// <summary>
    /// root から対象までの各階層の属性を見る。途中 (root を含む) が再解析ポイントなら消さない理由を返す。
    /// 無いと言われた (途中がファイルの場合を含む) ときは absent。見に行けなかったときは理由を返す (「無い」と読まない)。
    /// 対象そのものは再解析ポイントでもよい (SafeDelete がリンクだけを消す)。
    /// </summary>
    static string? CheckPath(string root, string[] segments, out bool absent)
    {
        absent = false;
        var current = root;
        for (var i = -1; i < segments.Length; i++)
        {
            if (i >= 0)
                current = current + "\\" + segments[i];
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(LongPath.Extend(current));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                absent = true;
                return null;
            }
            catch (Exception e)
            {
                return $"見に行けませんでした ({e.Message})";
            }
            var isTarget = i == segments.Length - 1;
            if ((attributes & FileAttributes.Directory) == 0)
            {
                if (isTarget)
                    return "フォルダーではありません";
                absent = true;
                return null;
            }
            if (!isTarget && (attributes & FileAttributes.ReparsePoint) != 0)
                return $"途中に再解析ポイントがあります: {current}";
        }
        return null;
    }

    static string Normalize(string path, string paramName)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException($"完全修飾のパスではありません: {path}", paramName);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
