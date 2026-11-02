using System.Globalization;
using TNDBackup.Core.Destination;
using TNDBackup.Core.Logging;

namespace TNDBackup.Core.Run;

/// <summary>
/// 古い退避フォルダーとログの整理。日付は更新時刻ではなく名前の yyyyMMdd (InvariantCulture) で判定し、
/// today との日数差が保持日数を超えたものだけを消す (ちょうど保持日数のものは残す)。
/// 全ファイル操作は \\?\ 付きのパスで行う (退避先には 260 文字を超えるパスや末尾が空白の名前がある)。
/// 消せなかったものはログに書いて飛ばす。戻り値は、消えたことを確かめたパスだけ。
/// 再解析ポイント (ジャンクション・シンボリックリンク) はたどらない: 実体が保存先やログの外にありうるため。
/// </summary>
public sealed class Retention(ILogger log)
{
    const string Module = "Retention";

    readonly Action<string>? _beforeDelete;

    /// <summary>テスト用: 各フォルダー / ファイルを削除する直前 (取り消しの確認の後) に呼ぶフックを差し込む。</summary>
    internal Retention(ILogger log, Action<string> beforeDelete) : this(log)
    {
        _beforeDelete = beforeDelete;
    }

    /// <summary>
    /// deletedRoot 直下の、名前がちょうど 8 桁の yyyyMMdd であるフォルダーのうち古いものを中身ごと消す。
    /// 再解析ポイントの日付フォルダーは消さずにログに残す。取り消しは各フォルダーの削除の直前に確かめる。
    /// </summary>
    /// <param name="verify">
    /// 保存先の目印の照合。2 件目からは各日付フォルダーの削除の直前に呼び、Ok 以外・例外ならその件と残りを消さずに止める
    /// (Warn を残し、消した分だけを返す)。null なら照合しない。
    /// </param>
    /// <exception cref="ArgumentException">
    /// deletedRoot が完全修飾でない、ドライブ・共有の直下、または末尾のフォルダー名が _deleted でない
    /// (取り違えた根で利用者の日付名フォルダーを中身ごと消さないため)。
    /// </exception>
    /// <exception cref="OperationCanceledException">取り消された (それまでに消したものは消えたまま)。</exception>
    public IReadOnlyList<string> PurgeDeleted(string deletedRoot, DateOnly today, int retentionDays, CancellationToken ct = default,
        Func<MarkerVerification>? verify = null)
    {
        // 以降の一覧・削除は、検証した正規化後のパスだけを使う (\\?\ を付けると Win32 の正規化を受けないため)
        var root = ValidateRoot(deletedRoot, DestinationLayout.DeletedDirName, nameof(deletedRoot));
        var targets = new List<string>();
        foreach (var (name, attributes) in ListEntries(root, directories: true))
        {
            if (!TryParseDay(name, out var day) || !IsExpired(day, today, retentionDays))
                continue;
            var path = Path.Combine(root, name);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                log.Warn(Module, $"再解析ポイントの退避フォルダーは削除しません: {path}");
                continue;
            }
            targets.Add(path);
        }

        var removed = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var path = targets[i];
            BeforeDelete(path, removed, ct);
            // 2 件目からは各件の直前に目印を照合する (1 件目は呼び出し側の確認がその直前)。一致しない・確かめられない
            // ときはこの件と残りを消さずに止める (消している間のドライブの差し替えに備える。消した分は戻り値に残す)。
            if (i > 0 && verify is not null && !StillSameDestination(verify, root, targets.Count - i))
                break;
            if (TryDeleteDirectory(path))
                removed.Add(path);
        }
        if (removed.Count > 0)
            log.Info(Module, $"古い退避フォルダーを削除しました: {removed.Count} 件");
        return removed;
    }

    /// <summary>
    /// logDir 直下の app-yyyyMMdd.log と、logDir\robocopy 直下の yyyyMMdd-*.log のうち古いものを消す。
    /// 取り消しは各ファイルの削除の直前に確かめる。
    /// </summary>
    /// <exception cref="ArgumentException">
    /// logDir が完全修飾でない、ドライブ・共有の直下、または末尾のフォルダー名が logs でない。
    /// </exception>
    /// <exception cref="OperationCanceledException">取り消された (それまでに消したものは消えたまま)。</exception>
    public IReadOnlyList<string> PurgeLogs(string logDir, DateOnly today, int logRetentionDays, CancellationToken ct = default)
    {
        var root = ValidateRoot(logDir, AppPaths.LogDirName, nameof(logDir));
        var removed = new List<string>();
        PurgeFiles(root, TryParseAppLogDay, today, logRetentionDays, removed, ct);
        PurgeFiles(Path.Combine(root, AppPaths.RobocopyLogDirName), TryParseRobocopyLogDay, today, logRetentionDays, removed, ct);
        if (removed.Count > 0)
            log.Info(Module, $"古いログを削除しました: {removed.Count} 件");
        return removed;
    }

    delegate bool DayParser(string fileName, out DateOnly day);

    void PurgeFiles(string dir, DayParser parse, DateOnly today, int retentionDays, List<string> removed, CancellationToken ct)
    {
        foreach (var (name, _) in ListEntries(dir, directories: false))
        {
            if (!parse(name, out var day) || !IsExpired(day, today, retentionDays))
                continue;
            var path = Path.Combine(dir, name);
            BeforeDelete(path, removed, ct);
            if (TryDeleteFile(path))
                removed.Add(path);
        }
    }

    /// <summary>削除の直前: 取り消されていたら、そこまでに消した件数をログに残してから投げる。続けてテスト用のフックを呼ぶ。</summary>
    void BeforeDelete(string path, List<string> removed, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            log.Warn(Module, $"整理を取り消しました: {removed.Count} 件を削除した時点");
            ct.ThrowIfCancellationRequested();
        }
        _beforeDelete?.Invoke(path);
    }

    /// <summary>途中の照合 (MirrorCleanup.Reverify と同じ形)。Ok なら true。それ以外・例外は Warn を残して false。</summary>
    bool StillSameDestination(Func<MarkerVerification> verify, string root, int remaining)
    {
        try
        {
            var verification = verify();
            if (verification == MarkerVerification.Ok)
                return true;
            log.Warn(Module, $"保存先の目印が途中で一致しなくなりました: 残り {remaining} 件の古い退避フォルダーを削除していません ({root}、{verification})");
        }
        catch (Exception e)
        {
            log.Warn(Module, $"保存先の目印を途中で確かめられませんでした: 残り {remaining} 件の古い退避フォルダーを削除していません ({root}、{e.Message})");
        }
        return false;
    }

    static bool IsExpired(DateOnly day, DateOnly today, int retentionDays)
        => today.DayNumber - day.DayNumber > retentionDays;

    /// <summary>
    /// 完全修飾で、ドライブ・共有の直下ではなく、末尾のフォルダー名が expectedName (大文字小文字は区別しない) であること。
    /// 戻り値は検証に使った正規化後のパス (末尾の区切りなし)。呼び出し側は以降これだけを使う。
    /// </summary>
    static string ValidateRoot(string root, string expectedName, string paramName)
    {
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException($"完全修飾のパスではありません: {root}", paramName);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var pathRoot = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(pathRoot)
            || string.Equals(Path.TrimEndingDirectorySeparator(pathRoot), full, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"ドライブや共有の直下は指定できません: {root}", paramName);
        if (!string.Equals(Path.GetFileName(full), expectedName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"{expectedName} フォルダーではありません: {root}", paramName);
        return full;
    }

    /// <summary>ちょうど 8 文字の ASCII 数字で、yyyyMMdd として実在する日付 (20260230 は不可)。</summary>
    static bool TryParseDay(string s, out DateOnly day)
    {
        day = default;
        if (s.Length != 8)
            return false;
        foreach (var c in s)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }
        return DateOnly.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    /// <summary>app-yyyyMMdd.log (AppPaths.LogFileName の形)。</summary>
    static bool TryParseAppLogDay(string name, out DateOnly day)
    {
        day = default;
        const string prefix = "app-", suffix = ".log";
        return name.Length == prefix.Length + 8 + suffix.Length
               && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
               && TryParseDay(name.Substring(prefix.Length, 8), out day);
    }

    /// <summary>yyyyMMdd-*.log。</summary>
    static bool TryParseRobocopyLogDay(string name, out DateOnly day)
    {
        day = default;
        const string suffix = ".log";
        return name.Length >= 8 + 1 + suffix.Length
               && name[8] == '-'
               && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
               && TryParseDay(name[..8], out day);
    }

    /// <summary>
    /// dir 直下のフォルダー (またはファイル) の名前と属性を名前順で返す。隠し・システム属性のものも含める。
    /// dir が無ければ空 (整理するものが無いことを Warn で 1 行残す。根を取り違えて黙って整理されないのを見逃さないため)。
    /// dir 自体が再解析ポイントなら中を見ずに空 (ログに残す)。
    /// 見に行けなかったときも空を返すが、「無い」とは扱わずログに残す。
    /// </summary>
    List<(string Name, FileAttributes Attributes)> ListEntries(string dir, bool directories)
    {
        try
        {
            var ext = LongPath.Extend(dir);
            if ((File.GetAttributes(ext) & FileAttributes.ReparsePoint) != 0)
            {
                log.Warn(Module, $"再解析ポイントのフォルダーは整理しません: {dir}");
                return [];
            }
            var info = new DirectoryInfo(ext);
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            var entries = directories
                ? info.EnumerateDirectories("*", options).Select(d => (d.Name, d.Attributes)).ToList()
                : info.EnumerateFiles("*", options).Select(f => (f.Name, f.Attributes)).ToList();
            entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
            return entries;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            log.Warn(Module, $"整理するフォルダーがありません: {dir}");
            return [];
        }
        catch (Exception e)
        {
            log.Warn(Module, $"一覧を取得できませんでした: {dir} ({e.Message})");
            return [];
        }
    }

    bool TryDeleteDirectory(string path)
    {
        var ext = LongPath.Extend(path);
        try
        {
            // 削除の実体 (読み取り専用の解除と再試行、再解析ポイントをたどらないこと) は SafeDelete が持つ
            SafeDelete.Directory(ext);
        }
        catch (Exception e)
        {
            log.Error(Module, $"古い退避フォルダーを削除できませんでした: {path}", e);
            return false;
        }
        return ConfirmGone(ext, path);
    }

    bool TryDeleteFile(string path)
    {
        var ext = LongPath.Extend(path);
        try
        {
            File.Delete(ext);
        }
        catch (Exception e)
        {
            log.Error(Module, $"古いログを削除できませんでした: {path}", e);
            return false;
        }
        return ConfirmGone(ext, path);
    }

    /// <summary>SafeDelete.ClearReadOnly への委譲 (既存のテストが直接呼ぶ)。</summary>
    internal static void ClearReadOnly(string extendedDir) => SafeDelete.ClearReadOnly(extendedDir);

    /// <summary>削除が返っても消えたとは限らない (削除保留など)。OS が「無い」と答えたときだけ true。</summary>
    bool ConfirmGone(string extendedPath, string path)
    {
        try
        {
            File.GetAttributes(extendedPath);
            log.Warn(Module, $"削除を要求しましたが残っています: {path}");
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e)
        {
            log.Warn(Module, $"削除を要求しましたが、消えたことを確認できません: {path} ({e.Message})");
            return false;
        }
    }
}
