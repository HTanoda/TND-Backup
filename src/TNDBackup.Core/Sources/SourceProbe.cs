namespace TNDBackup.Core.Sources;

/// <summary>元フォルダーを見に行った結果。</summary>
public enum SourceStatus
{
    /// <summary>通常どおり複製してよい。</summary>
    Ok,

    /// <summary>元フォルダーが無い (見に行けて、無かった)。</summary>
    Missing,

    /// <summary>見に行けなかった (切断、権限など)。無いとも空とも言えない。</summary>
    Unreachable,

    /// <summary>元にファイルが 1 つも無く、複製側には有る。そのまま同期すると複製が空になる。</summary>
    Empty,
}

/// <summary>
/// 複製の前に元フォルダーの状態を判定する。
/// 「無い」と「見に行けなかった」は分ける (Directory.Exists は使わない)。
/// </summary>
public sealed class SourceProbe(IFileSystemProbe fs)
{
    /// <param name="sourcePath">元フォルダー。</param>
    /// <param name="mirrorHasFiles">複製側にファイルが有るか。無ければ「元が空」は危険ではないので Empty にしない。</param>
    public SourceStatus Check(string sourcePath, bool mirrorHasFiles)
    {
        switch (fs.ProbeDirectory(sourcePath))
        {
            case DirectoryProbe.Missing:
                return SourceStatus.Missing;
            case DirectoryProbe.Unreachable:
                return SourceStatus.Unreachable;
        }

        // 複製側が空なら、元が空でも失うものは無い。列挙の費用も払わない。
        if (!mirrorHasFiles) return SourceStatus.Ok;

        try
        {
            // サブフォルダーを含めて 1 つでもファイルが有れば Ok。
            return Directory.EnumerateFiles(sourcePath, "*", SearchOption.AllDirectories).Any()
                ? SourceStatus.Ok
                : SourceStatus.Empty;
        }
        catch (DirectoryNotFoundException)
        {
            // 判定のあとで消えた、または根が無い。
            return SourceStatus.Missing;
        }
        catch (Exception)
        {
            // 列挙できなかった (権限、切断など)。空とは言わない。
            // サブフォルダー 1 つの権限拒否でも全体を Unreachable にする (安全側の設計判断)。
            // 拒否されたフォルダーに届く前にファイルが見つかれば Ok になるため、結果は列挙順に依存しうる。
            return SourceStatus.Unreachable;
        }
    }
}
