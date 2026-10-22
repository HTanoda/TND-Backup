namespace TNDBackup.Core.Robocopy;

/// <summary>
/// robocopy の終了コードはビットの組み合わせ。0〜7 は成功 (コピー有無・余分の有無など)、
/// 8 以上は失敗。16 は致命的な誤り (このアプリでは起動できなかったときにも使う)。
/// </summary>
public static class RobocopyExitCode
{
    /// <summary>起動できなかった・致命的な誤り。</summary>
    public const int Fatal = 16;

    public static bool IsSuccess(int code) => code is >= 0 and < 8;
}
