using System.Diagnostics;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Sources;

/// <summary>概算の結果。Truncated が true のときは、時間切れまでに数えた分 (実際より小さい)。</summary>
public sealed record FolderSizeEstimate(long Bytes, long Files, bool Truncated);

/// <summary>
/// 設定画面が元フォルダーごとに出す「だいたいのサイズ」。時間予算つきで数え、読み取りだけを行う。
/// ジャンクション等の再解析ポイントには入らず、除外名とボリュームの特殊フォルダーは中を数えない
/// (バックアップ (robocopy) が複製しない範囲に合わせる)。
/// </summary>
public static class FolderSizeEstimator
{
    // 大きな平らなフォルダーでも止まれるよう、エントリ何件ごとに予算と取り消しを見るか。
    private const int CheckInterval = 64;

    /// <exception cref="OperationCanceledException">ct が取り消されたとき。</exception>
    /// <exception cref="IOException">path 自体を開けないとき (「数えられなかった」であり、0 件ではない)。</exception>
    public static FolderSizeEstimate Estimate(string path, IReadOnlyList<string> excludeDirNames, TimeSpan budget, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var skipNames = new HashSet<string>(excludeDirNames, StringComparer.OrdinalIgnoreCase);
        foreach (var name in RobocopyArgs.VolumeSystemDirNames)
            skipNames.Add(name);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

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
                foreach (var info in new DirectoryInfo(dirPath).EnumerateFileSystemInfos("*", options))
                {
                    if (++entries % CheckInterval == 0 && ShouldStop())
                        break;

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
}
