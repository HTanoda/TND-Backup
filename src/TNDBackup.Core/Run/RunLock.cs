using System.Security.Cryptography;
using System.Text;

namespace TNDBackup.Core.Run;

/// <summary>
/// 保存先の PC 名フォルダーごとの実行の排他 (名前付き Mutex)。同じ複製先へ 2 つの実行が同時に書くと、
/// 片方の退避の後にもう片方の本番が上書きして、旧版を退避しないまま失いうる。
/// <para>
/// 名前は "TNDBackup-" + 正規化した MachineRoot の小文字の SHA-256 (16 進)。区切り (\) を含めない
/// (Mutex の名前の \ は名前空間の区切りになる)。名前空間はログオン セッション内 (Local) で、別の利用者・別のセッションの
/// 実行とは排他にならない (予約は「ログオン中のみ」で同じセッションに入る想定)。同じ共有を別の綴り
/// (割り当てたドライブ文字と UNC など) で指したものは別の名前になる。
/// </para>
/// <para>
/// Mutex はそれを取ったスレッドに属し、別のスレッドからは解放できない。RunAsync は await をまたいで別のスレッドで
/// 続くので、取得と解放は専用のスレッドで行う。放棄された Mutex (前の実行のプロセスが異常終了した) は取得できたものとする。
/// </para>
/// </summary>
internal sealed class RunLock : IDisposable
{
    readonly ManualResetEventSlim _release;
    readonly Thread _owner;
    bool _disposed;

    RunLock(ManualResetEventSlim release, Thread owner)
    {
        _release = release;
        _owner = owner;
    }

    public static string NameFor(string machineRoot)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(machineRoot)).ToLowerInvariant();
        return "TNDBackup-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>待たずに取る。別の実行が持っていれば null。</summary>
    /// <exception cref="Exception">Mutex を作れなかった (同名の別の種類のオブジェクト、権限など)。取れたとは扱わない。</exception>
    public static RunLock? TryAcquire(string machineRoot)
    {
        var name = NameFor(machineRoot);
        var decided = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var acquired = false;
        Exception? error = null;

        var owner = new Thread(() =>
        {
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, name);
            }
            catch (Exception e)
            {
                error = e;
                decided.Set();
                return;
            }
            using (mutex)
            {
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true; // 放棄されていた Mutex は、このスレッドが取得した状態で返る
                }
                catch (Exception e)
                {
                    error = e;
                }
                decided.Set();
                if (!acquired)
                    return;
                release.Wait();
                mutex.ReleaseMutex();
            }
        })
        {
            IsBackground = true, // 解放の前にプロセスが終わっても、OS が Mutex を放棄の扱いで手放す
            Name = "TNDBackup run lock",
        };
        owner.Start();
        decided.Wait();
        decided.Dispose();

        if (error is not null)
        {
            release.Dispose();
            throw error;
        }
        if (!acquired)
        {
            owner.Join();
            release.Dispose();
            return null;
        }
        return new RunLock(release, owner);
    }

    /// <summary>解放する (専用のスレッドが ReleaseMutex して終わるまで待つ)。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _release.Set();
        _owner.Join();
        _release.Dispose();
    }
}
