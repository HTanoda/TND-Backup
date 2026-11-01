namespace TNDBackup.App.Services;

/// <summary>
/// 画面なしの実行 (<c>--run</c> / <c>--dry-run</c>) のあいだだけ名前を開いておく名前付きミューテックス。
/// <para>
/// 目的は<b>インストーラーの <c>AppMutex</c> に「実行中」を見せることだけ</b>
/// (予約の実行中に上書きインストールして、動いている exe を差し替えないため)。
/// <c>AppMutex</c> は名前が在るかしか見ないので、所有権は取らない (待ちもしない)。
/// 実行どうしの排他には使わない。排他は Core の <c>RunLock</c> が受け持つ。
/// </para>
/// </summary>
internal static class HeadlessLock
{
    /// <summary>
    /// <see cref="SingleInstance"/> と同じ仮の GUID。Task 15 で AppId に採用する
    /// (インストーラーの <c>AppId</c> と一致させ、以後変えない)。
    /// </summary>
    private const string AppGuid = "2455A3C7-AF68-42B1-92B5-1786BEB6AD21";

    internal const string MutexName = @"Local\TNDBackup.Headless." + AppGuid;

    /// <summary>
    /// 名前を開く。返したものを実行が終わるまで保持し、終わったら Dispose すること
    /// (捨てるとファイナライザーが閉じ、実行中なのにインストーラーから見えなくなる)。
    /// 名前付きオブジェクトを作れない環境では null (実行そのものは止めない)。
    /// </summary>
    public static IDisposable? TryAcquire()
    {
        try
        {
            // initiallyOwned: false。所有すると、持ち主のスレッドが変わったときに「見捨てられた錠」の扱いが絡む。
            // 要るのは名前が在ることだけ。
            return new Mutex(initiallyOwned: false, MutexName);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[headless-lock] " + ex.Message);
            return null;
        }
    }
}
