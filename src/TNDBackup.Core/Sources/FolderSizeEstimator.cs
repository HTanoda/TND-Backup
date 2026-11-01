using System.Diagnostics;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Sources;

/// <summary>概算の結果。Truncated が true のときは、時間切れまでに数えた分 (実際より小さい)。</summary>
public sealed record FolderSizeEstimate(long Bytes, long Files, bool Truncated);

/// <summary>
/// 設定画面が元フォルダーごとに出す「だいたいのサイズ」。時間予算つきで数え、読み取りだけを行う。
/// ジャンクション等の実リンク (LinkTarget あり) には入らず、除外名とボリュームの特殊フォルダーは中を数えない
/// (バックアップ (robocopy) が複製しない範囲に合わせる)。OneDrive のプレースホルダーは再解析ポイント属性を持つが
/// 実リンクではなく、robocopy も複製するので数える。
/// </summary>
public static class FolderSizeEstimator
{
    // 大きな平らなフォルダーでも止まれるよう、エントリ何件ごとに予算と取り消しを見るか。
    private const int CheckInterval = 64;

    /// <exception cref="OperationCanceledException">ct が取り消されたとき。</exception>
    /// <exception cref="IOException">path 自体を開けないとき (「数えられなかった」であり、0 件ではない)。</exception>
    /// <exception cref="UnauthorizedAccessException">path 自体、または path の中の一覧をアクセス拒否で読めないとき (同上)。</exception>
    public static FolderSizeEstimate Estimate(string path, IReadOnlyList<string> excludeDirNames, TimeSpan budget, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var skipNames = new HashSet<string>(excludeDirNames, StringComparer.OrdinalIgnoreCase);
        foreach (var name in RobocopyArgs.VolumeSystemDirNames)
            skipNames.Add(name);

        var rootOptions = EnumerationOptionsFor(isRoot: true);
        var childOptions = EnumerationOptionsFor(isRoot: false);

        long bytes = 0, files = 0;
        var truncated = false;
        var pending = new Stack<(string Path, bool IsRoot)>();
        pending.Push((LongPath.Extend(path), true));

        // ディレクトリに入る前に必ず予算を見る。budget が 0 以下なら、何も数えずここで打ち切りになる (空のフォルダーでも Truncated)。
        while (pending.Count > 0 && !ShouldStop())
        {
            var (dirPath, isRoot) = pending.Pop();
            var entries = 0;
            try
            {
                foreach (var info in new DirectoryInfo(dirPath).EnumerateFileSystemInfos("*", isRoot ? rootOptions : childOptions))
                {
                    if (++entries % CheckInterval == 0 && ShouldStop())
                        break;

                    if (IsRealLink(info))
                        continue;

                    if (info is DirectoryInfo sub)
                    {
                        if (!skipNames.Contains(sub.Name))
                            pending.Push((sub.FullName, false));
                    }
                    else if (info is FileInfo file)
                    {
                        bytes += file.Length;
                        files++;
                    }
                }
            }
            catch (Exception e) when (!isRoot && (e is IOException or UnauthorizedAccessException))
            {
                // 数えている最中に消えた・開けなくなったサブフォルダーは概算から外す。
                // ルート自体を開けないときは握りつぶさず、呼び出し側に例外のまま出す。
            }
        }

        return new FolderSizeEstimate(bytes, files, truncated);

        bool ShouldStop()
        {
            ct.ThrowIfCancellationRequested();
            if (stopwatch.Elapsed >= budget)
                truncated = true;
            return truncated;
        }
    }

    /// <summary>
    /// 列挙の設定。根は見に行けないものを飛ばさない (根の中のアクセス拒否を握りつぶすと 0 件に見える。
    /// UnauthorizedAccessException のまま呼び出し側へ出す。RestoreCatalog の最上位と同じ)。子は飛ばす (概算から外す)。
    /// </summary>
    internal static EnumerationOptions EnumerationOptionsFor(bool isRoot) => new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = !isRoot,
        // ReparsePoint 属性では除外しない。OneDrive のプレースホルダーも持つ属性で、除外すると丸ごと 0 件に見える。
        // 実リンクだけを IsRealLink で個別に外す。
        AttributesToSkip = 0,
    };

    /// <summary>
    /// ジャンクション・シンボリックリンクのような「実リンク」か。再解析ポイント属性があり、かつリンク先 (LinkTarget) を持つものだけ。
    /// OneDrive Files On-Demand のプレースホルダーは再解析ポイント属性を持つがリンク先は無く、robocopy (/XJ はジャンクションだけを
    /// 除外する) も複製するので、概算でも数える。
    /// </summary>
    internal static bool IsRealLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0)
            return false;
        string? target;
        try
        {
            target = info.LinkTarget;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // リンク先を読めない変わったファイルシステムでも概算は止めない。リンクとは断定しない。
            return false;
        }

        return IsRealLink(info.Attributes, target);
    }

    /// <summary>判定の核。再解析ポイント属性 + リンク先あり、のときだけ実リンク。</summary>
    internal static bool IsRealLink(FileAttributes attributes, string? linkTarget)
        => (attributes & FileAttributes.ReparsePoint) != 0 && linkTarget != null;
}
