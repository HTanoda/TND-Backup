namespace TNDBackup.Core.Robocopy;

/// <param name="Source">元フォルダー。</param>
/// <param name="Mirror">複製先フォルダー。</param>
/// <param name="ExcludeDirNames">名前で除外するフォルダー (どの階層でも)。</param>
/// <param name="ExcludePaths">完全パスで除外するフォルダー。</param>
/// <param name="LogPath">/UNILOG: の書き出し先 (UTF-16 LE)。</param>
public sealed record RobocopyJob(string Source, string Mirror, IReadOnlyList<string> ExcludeDirNames, IReadOnlyList<string> ExcludePaths, string LogPath);

/// <summary>
/// robocopy の引数を組み立てる。パスは引用せず配列の 1 要素として渡す
/// (引用は ProcessStartInfo.ArgumentList に任せる)。
/// </summary>
public static class RobocopyArgs
{
    /// <summary>
    /// どの階層でも常に除外するボリューム管理用のフォルダー名 (利用者の除外設定とは別)。
    /// ドライブの根 (D:\ など) を元フォルダーにしたときに、これらを読もうとして失敗するのを防ぐ。
    /// </summary>
    public static readonly IReadOnlyList<string> VolumeSystemDirNames = ["System Volume Information", "$RECYCLE.BIN"];

    /// <summary>
    /// 一覧だけを出す (何も変えない)。一覧の行は完全パスと大きさ (バイト) を含む。
    /// /R:1 /W:1 が無いと、届かない複製先で既定の再試行 (100 万回、30 秒ごと) に入り、事実上終わらない。
    /// </summary>
    public static IReadOnlyList<string> ForList(RobocopyJob j)
        => Build(j, "/L", "/MIR", "/XJ", "/R:1", "/W:1", "/NP", "/NJH", "/NDL", "/FP", "/BYTES", "/XA:SO", "/FFT", "/DST");

    /// <summary>本番の複製。</summary>
    public static IReadOnlyList<string> ForMirror(RobocopyJob j)
        => Build(j, "/MIR", "/XJ", "/R:1", "/W:1", "/NP", "/NDL", "/NFL", "/NJH", "/MT:8", "/XA:SO", "/FFT", "/DST");

    static IReadOnlyList<string> Build(RobocopyJob j, params string[] switches)
    {
        var args = new List<string> { j.Source, j.Mirror };
        args.AddRange(switches);
        args.Add("/UNILOG:" + j.LogPath);
        // /XD は常に出す。ドライブの根を元にしたとき、ボリュームの管理用フォルダーは読めず複製もしてはいけない。
        args.Add("/XD");
        args.AddRange(VolumeSystemDirNames);
        args.AddRange(j.ExcludeDirNames);
        args.AddRange(j.ExcludePaths);
        return args;
    }
}
