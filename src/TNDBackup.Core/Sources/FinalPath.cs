using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TNDBackup.Core.Run;

namespace TNDBackup.Core.Sources;

/// <summary>
/// フォルダーの実体のパス (ジャンクション・シンボリック リンク・割り当てたドライブをたどった後)。
/// 文字列の包含判定では、別名 (D:\Alias → E:\Data のジャンクションなど) を通した元と保存先の重なりが見えないため、
/// OS に開いたハンドルから最終パスを答えさせる (GetFinalPathNameByHandleW)。
/// </summary>
internal static class FinalPath
{
    /// <summary>
    /// path を開き、最終パス (\\?\X:\... または \\?\UNC\server\share\...) を返す。比べるときは PathRelation.IsSameOrNested
    /// (\\?\ 表記を外してから正規化する) を使う。
    /// </summary>
    /// <exception cref="IOException">開けない・最終パスを取れない (InnerException は Win32 のコード)。「無い」もこれになる。</exception>
    public static string Resolve(string path)
    {
        var target = LongPath.Extend(Path.GetFullPath(path));
        using var handle = CreateFileW(target, 0 /* 属性の照会だけ */, FileShareReadWriteDelete, IntPtr.Zero,
                                       OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            throw Error("開けません", path);

        var buffer = new char[512];
        while (true)
        {
            // 0 = FILE_NAME_NORMALIZED | VOLUME_NAME_DOS
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0)
                throw Error("実体のパスを取れません", path);
            if (length < buffer.Length)
                return new string(buffer, 0, (int)length);
            buffer = new char[length]; // 足りないときは終端の null を含む必要な長さが返る
        }
    }

    static IOException Error(string what, string path)
    {
        var code = Marshal.GetLastPInvokeError();
        return new IOException($"{what}: {path}", new Win32Exception(code));
    }

    const uint FileShareReadWriteDelete = 0x1 | 0x2 | 0x4;
    const uint OpenExisting = 3;
    const uint FileFlagBackupSemantics = 0x02000000; // フォルダーを開くのに要る

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        [Out] char[] lpszFilePath,
        uint cchFilePath,
        uint dwFlags);
}
