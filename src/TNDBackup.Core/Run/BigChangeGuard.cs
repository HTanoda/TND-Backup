using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Run;

/// <param name="Blocked">大量の変更として本番の複製を止めるなら true。</param>
/// <param name="StagedCount">退避する (本番で消える・上書きされる) ファイルの数 = Extras + Overwrites。</param>
/// <param name="MirrorFiles">複製側に今あるファイルの数。</param>
/// <param name="Ratio">StagedCount / MirrorFiles (MirrorFiles が 0 なら 0)。</param>
public sealed record GuardVerdict(bool Blocked, int StagedCount, int MirrorFiles, double Ratio);

/// <summary>一覧の結果が「複製側の大半を消す・上書きする」ものなら本番を止める歯止め。I/O はしない。</summary>
public static class BigChangeGuard
{
    /// <summary>
    /// 止めるのは、上書き指定が無く、歯止めが有効 (Ratio &gt; 0) で、退避する数が MinFiles を超え、
    /// 複製側にファイルがあり、退避する数が Ratio × 複製側の数を超えるときだけ (どれも「ちょうど」は止めない)。
    /// 複製側が空 (初回) は止めない。
    /// </summary>
    public static GuardVerdict Evaluate(ChangeSet cs, int mirrorFileCount, BigChangeGuardSettings g, bool overrideGuard)
    {
        var staged = cs.Extras.Count + cs.Overwrites.Count;
        var blocked = !overrideGuard
                      && g.Ratio > 0
                      && staged > g.MinFiles
                      && mirrorFileCount > 0
                      && staged > g.Ratio * mirrorFileCount;
        var ratio = mirrorFileCount == 0 ? 0 : staged / (double)mirrorFileCount;
        return new GuardVerdict(blocked, staged, mirrorFileCount, ratio);
    }
}
