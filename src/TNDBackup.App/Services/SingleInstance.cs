using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace TNDBackup.App.Services;

/// <summary>
/// 画面を出す起動を、利用者ごとに <b>1 つだけ</b>にする見張り (TND Shuttle の SingleInstance と同じ仕組み)。
/// <para>
/// 設定 (<c>%LOCALAPPDATA%\TND\TNDBackup\settings.json</c>) は利用者ごとに 1 つしかなく、設定画面は
/// 変更のたびに保存する。画面が 2 つ開くと、片方の古い内容でもう片方の変更を上書きしてしまう。
/// だから 2 つ目は<b>ログも設定も触らずに</b>、1 つ目に「前に出て」と頼んで終わる。
/// 画面なしの実行 (<c>--run</c> / <c>--dry-run</c>) はこの見張りを通らない (排他は Core の <c>RunLock</c>)。
/// </para>
/// <para>
/// 仕組みは名前付きミューテックス 1 本と、前面化を頼むための名前付きイベント 1 本だけ。
/// <b>「名前が在るか」ではなく「錠を持てたか」で決める</b> (理由は
/// <see cref="TryAcquire(string, string, out bool, out Waiter)"/>)。
/// <c>Local\</c> 名前空間はログオン セッションごとに分かれるので、別の利用者が同じ PC で
/// 同時に使っても互いを止めない (データの置き場も利用者ごとに分かれている)。
/// </para>
/// </summary>
internal sealed class SingleInstance
{
    /// <summary>名前の GUID は <see cref="AppIdentity.Guid"/> (<see cref="HeadlessLock"/> と同じ値)。</summary>
    internal const string MutexName = @"Local\TNDBackup.SingleInstance." + AppIdentity.Guid;

    private const string ActivateEventName = @"Local\TNDBackup.Activate." + AppIdentity.Guid;

    /// <summary>ASFW_ANY: 前面に出す権利を「どのプロセスにでも」渡す。</summary>
    private const int AllowAnyProcess = -1;

    /// <summary>
    /// 握ったままプロセスの終わりまで手放さない錠。<b>解放はプロセスの終了で行う</b>。
    /// <c>ReleaseMutex</c> は<b>どこからも呼ばない</b>。
    /// <para>
    /// ミューテックスの所有権は<b>スレッド単位</b>で、持ち主のスレッドが終わった時点で
    /// 「見捨てられた錠」になる。だから <see cref="TryAcquire(out bool, out Waiter)"/> と <see cref="Waiter.WaitForTurn"/> は
    /// <b>UI スレッド</b> (= <c>Main</c> のスレッド。プロセスと同じだけ生きる) から呼ぶこと。
    /// </para>
    /// </summary>
    private readonly Mutex _mutex;

    /// <summary>2 つ目の起動が「前に出して」と叩くイベント。作れなかったときは null。</summary>
    private readonly EventWaitHandle? _activate;

    /// <summary>見張りをやめるための合図 (手動リセット)。</summary>
    private readonly EventWaitHandle _stop = new(false, EventResetMode.ManualReset);

    private volatile bool _stopped;

    private SingleInstance(Mutex mutex, EventWaitHandle? activate)
    {
        _mutex = mutex;
        _activate = activate;
    }

    /// <summary>
    /// この起動を唯一のものにする。画面を出す起動の<b>いちばん最初</b>に、ログも設定も
    /// 読む前に、<b>UI スレッドから</b>呼ぶこと (所有権はスレッド単位。<see cref="_mutex"/> 参照)。
    /// </summary>
    /// <param name="alreadyRunning">既に別のインスタンスが動いていれば true。このときだけ起動を諦めること。</param>
    /// <returns>
    /// 唯一のインスタンスになれたときの見張り。<b>プロセスが終わるまで参照を保持すること</b>
    /// (捨てるとファイナライザーが錠を閉じ、2 つ目が起動できてしまう)。
    /// 名前付きの錠を作れない環境では <paramref name="alreadyRunning"/> を false にしたまま
    /// null を返す。単独起動の保証だけを諦め、起動そのものは妨げない。
    /// </returns>
    /// <param name="waiter">
    /// 生きた持ち主が居て取れなかったとき (alreadyRunning が true で、錠のハンドルは開けたとき) の待ち。2 つ目は前面化を頼んだあと
    /// <see cref="Waiter.WaitForTurn"/> で少しだけ待つ (1 つ目が閉じかけで受け口を止めていると、頼んでも何も開かないため)。
    /// それ以外は null。
    /// </param>
    public static SingleInstance? TryAcquire(out bool alreadyRunning, out Waiter? waiter) =>
        TryAcquire(MutexName, ActivateEventName, out alreadyRunning, out waiter);

    /// <summary>
    /// <see cref="TryAcquire(out bool, out Waiter)"/> の中身。
    /// <para>
    /// 決め手は「名前が在るか」<b>ではなく「錠を持てたか」</b>。名前は 1 つ目が死んだあとも
    /// 別の誰かがハンドルを開いていれば残るし、1 つ目を kill した直後の一瞬も残る。
    /// 「在る = 動いている」にすると、誰も居ないのに 2 つ目が黙って消える。
    /// </para>
    /// <list type="bullet">
    /// <item>作れた (<c>createdNew</c>) — <c>initiallyOwned</c> でこちらが持っている。唯一。</item>
    /// <item>在ったが <c>WaitOne(0)</c> で取れた / <c>AbandonedMutexException</c> になった —
    /// <b>所有できた = 前の持ち主は死んでいる</b>。唯一として続ける。</item>
    /// <item>在って取れない — 生きた持ち主が居る。2 つ目 (ハンドルは <paramref name="waiter"/> に渡す。前面化を頼んだあと
    /// 少しだけ待ち、取れなければ 2 つ目として終わる)。</item>
    /// <item>構築で <see cref="UnauthorizedAccessException"/> — <b>在るのに開けない = 誰かが持っている</b>
    /// (1 つ目が管理者権限で動いている等)。安全側 (2 つ目として終わる) に倒す。</item>
    /// <item>構築でそれ以外の例外 — 名前付きオブジェクトを作れない環境。単独起動の保証だけを諦め、起動は通す。</item>
    /// </list>
    /// </summary>
    internal static SingleInstance? TryAcquire(string mutexName, string activateEventName, out bool alreadyRunning, out Waiter? waiter)
    {
        alreadyRunning = false;
        waiter = null;

        Mutex mutex;
        bool createdNew;
        try
        {
            mutex = new Mutex(initiallyOwned: true, mutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // 在るのに開けない = 誰かが持っている。開けない以上、居ない証拠は取れない。
            alreadyRunning = true;
            return null;
        }
        catch (Exception)
        {
            // 名前付きオブジェクトを作れない (名前空間・ポリシー) 環境。起動は止めない。
            return null;
        }

        if (!createdNew && !TryTakeOwnership(mutex))
        {
            // 所有していないハンドルは待ちに渡す。待ちが終わったら (取れなければ) 必ず閉じる
            // (残すと、1 つ目が終わっても名前が生き続ける)。
            alreadyRunning = true;
            waiter = new Waiter(mutex, activateEventName);
            return null;
        }

        return Create(mutex, activateEventName);
    }

    /// <summary>錠を持てたあとで、前面化の受け口を作って見張りにする。</summary>
    private static SingleInstance Create(Mutex mutex, string activateEventName)
    {
        EventWaitHandle? activate = null;
        try
        {
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, activateEventName, out _);
        }
        catch (Exception)
        {
            // 前面化の受け口が作れなくても、単独起動そのものは成り立つ。
        }

        return new SingleInstance(mutex, activate);
    }

    /// <summary>
    /// 2 つ目の起動の待ち。1 つ目がウインドウを閉じてからプロセスが終わるまでの間は、前面化の受け口が止まっているのに錠は
    /// 握られたままなので、頼んでも何も開かない。そこで 2 つ目は前面化を頼んだあと、錠のハンドルを持ったまま少しだけ待ち、
    /// 取れたら (1 つ目が終わった) 1 つ目として起動を続ける。取れなければ従来どおり 2 つ目として終わる。
    /// <b>UI スレッド (Main のスレッド) から</b>呼ぶこと (取れた錠はこのスレッドに属する)。
    /// </summary>
    internal sealed class Waiter
    {
        private readonly Mutex _mutex;
        private readonly string _activateEventName;
        private bool _done;

        internal Waiter(Mutex mutex, string activateEventName)
        {
            _mutex = mutex;
            _activateEventName = activateEventName;
        }

        /// <summary>
        /// timeout まで待つ。取れた (または前の持ち主が手放さずに消えた) ら唯一の見張りを返す。取れなければハンドルを閉じて null。
        /// 1 回だけ呼ぶ。
        /// </summary>
        public SingleInstance? WaitForTurn(TimeSpan timeout)
        {
            if (_done)
            {
                throw new InvalidOperationException("WaitForTurn は 1 回だけ呼ぶ。");
            }

            _done = true;
            bool acquired;
            try
            {
                acquired = _mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true; // 所有権はこちらに移っている
            }
            catch (Exception)
            {
                acquired = false;
            }

            if (!acquired)
            {
                _mutex.Dispose();
                return null;
            }

            return Create(_mutex, _activateEventName);
        }
    }

    /// <summary>
    /// 既にある錠の持ち主になれるか、待たずに 1 回だけ試す。
    /// 取れた = 前の持ち主は死んでいる。取れない / 判断がつかない = 居るものとして扱う
    /// (迷ったら<b>起動を止める</b>側に倒す。2 つ目を通す代償が設定の上書きだから)。
    /// </summary>
    private static bool TryTakeOwnership(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // 前の持ち主が手放さずに消えた (強制終了・スレッド終了)。所有権はこちらに移っている。
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 既に動いているインスタンスに「前に出て」と頼む。2 つ目の起動が、終わる直前に 1 回だけ呼ぶ。
    /// 相手が居ない / 受け口が無いときは false を返すだけで、何も起きない。
    /// </summary>
    public static bool RequestActivation()
    {
        try
        {
            // 前面に出す権利をこちらから渡す。渡さないと、相手の SetForegroundWindow は
            // タスクバーのボタンを点滅させるだけで終わる (Windows の前面化の制限)。
            AllowSetForegroundWindow(AllowAnyProcess);
        }
        catch (Exception)
        {
            // 渡せなくても頼むことはできる。
        }

        try
        {
            if (!EventWaitHandle.TryOpenExisting(ActivateEventName, out var handle))
            {
                return false;
            }

            using (handle)
            {
                handle.Set();
                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 前面化の依頼を待ち受け始める。依頼は<b>専用のバックグラウンド スレッド</b>で待ち、
    /// 受けたら <paramref name="dispatcher"/> で UI スレッドへ載せ替えて
    /// <paramref name="activate"/> を呼ぶ。ウインドウを出したあとに 1 回だけ呼ぶこと。
    /// </summary>
    public void StartListening(DispatcherQueue dispatcher, Action activate)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(activate);

        if (_activate is null)
        {
            return;
        }

        var thread = new Thread(() => Listen(dispatcher, activate))
        {
            IsBackground = true,
            Name = "TNDBackup.SingleInstance",
        };
        thread.Start();
    }

    /// <summary>
    /// 待ち受けをやめる。<b>ウインドウを閉じたら呼ぶこと</b> (閉じたウインドウを前に出しに行かせない)。
    /// 何度呼んでもよい。錠は手放さない。
    /// </summary>
    public void StopListening()
    {
        _stopped = true;
        try
        {
            _stop.Set();
        }
        catch (ObjectDisposedException)
        {
            // 既に片付いている。
        }
    }

    /// <summary>
    /// 錠を手放して見張りを終う。<b>プロセスが本当に終わる直前にだけ</b>呼ぶこと。
    /// 呼ばれなくても、プロセスが終われば OS がすべて解放する。何度呼んでもよい。
    /// </summary>
    public void Release()
    {
        StopListening();

        foreach (var handle in new WaitHandle?[] { _mutex, _stop, _activate })
        {
            try
            {
                handle?.Dispose();
            }
            catch (Exception)
            {
                // 終わる直前の後片付け。失敗しても伝える相手が居ない。
            }
        }
    }

    /// <summary>
    /// ウインドウを利用者の前に出す。最小化されていれば元に戻す。それ以外のことはしない。
    /// UI スレッドから呼ぶこと。
    /// </summary>
    public static void BringToForeground(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var appWindow = window.AppWindow;
        if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        appWindow.Show();

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (handle != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
        }
    }

    private void Listen(DispatcherQueue dispatcher, Action activate)
    {
        var handles = new WaitHandle[] { _activate!, _stop };
        while (!_stopped)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch (Exception)
            {
                return;
            }

            // 1 番は「やめる」の合図。
            if (signaled != 0 || _stopped)
            {
                return;
            }

            try
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (!_stopped)
                    {
                        activate();
                    }
                });
            }
            catch (Exception)
            {
                // ディスパッチャが既に閉じている。待ち受ける理由も無い。
                return;
            }
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
