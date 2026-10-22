using System.Runtime.InteropServices;
using TNDBackup.Core.Settings;
using TNDBackup.Core.Sources;

namespace TNDBackup.Core.Destination;

public enum DestinationStatus
{
    Ok,
    Unreachable,
    MarkerMissing,
    MarkerMismatch,
}

/// <summary>
/// 保存先の確認結果。
/// Marker: Ok のときは目印。MarkerMismatch で id が違うときは読めた目印、目印が壊れていて照合できないときは null。それ以外は null。
/// FreeBytes: Ok で空き容量を取れたときだけ 0 以上。取れなかった・測っていないときは -1 (UnknownFreeBytes = 不明)。
/// -1 を「空きが無い」と読まないこと。
/// </summary>
public sealed record DestinationCheck(DestinationStatus Status, MarkerFile? Marker, long FreeBytes)
{
    public const long UnknownFreeBytes = -1;
}

/// <summary>保存先に届くか、目印が settings と一致するかを確かめる。</summary>
public sealed class DestinationProbe(IFileSystemProbe fs)
{
    public DestinationCheck Check(DestinationSettings d)
    {
        switch (fs.ProbeDirectory(d.Path))
        {
            case DirectoryProbe.Unreachable:
                return Unreachable;
            case DirectoryProbe.Missing:
                // 抜かれた外付けドライブや未接続のドライブ文字は「無い」に見える。
                // 保存先をアプリが作り直してはいけないので、到達不能として扱う。
                return Unreachable;
        }

        MarkerVerification result;
        MarkerFile? marker;
        try
        {
            (result, marker) = DestinationMarker.Evaluate(d.Path, d.MarkerId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // フォルダーは見えたが目印を読めなかった (直後の切断、アクセス拒否など)。
            // 「目印が無い」とは扱わない。
            return Unreachable;
        }

        return result switch
        {
            MarkerVerification.Ok => new DestinationCheck(DestinationStatus.Ok, marker, QueryFreeBytes(d.Path)),
            MarkerVerification.Missing => new DestinationCheck(DestinationStatus.MarkerMissing, null, DestinationCheck.UnknownFreeBytes),
            _ => new DestinationCheck(DestinationStatus.MarkerMismatch, marker, DestinationCheck.UnknownFreeBytes),
        };
    }

    private static readonly DestinationCheck Unreachable = new(DestinationStatus.Unreachable, null, DestinationCheck.UnknownFreeBytes);

    /// <summary>
    /// 呼び出し元が使える空き容量。DriveInfo は UNC パスを扱えないため GetDiskFreeSpaceExW を使う。
    /// 取れなければ -1 (不明)。0 は「本当に空きが 0」のときだけ返る。
    /// </summary>
    internal static long QueryFreeBytes(string path)
    {
        // UNC の場合は末尾の \ が必須 (ドライブ文字のパスでも付けて問題ない)。
        var dir = path.EndsWith('\\') ? path : path + "\\";
        if (!GetDiskFreeSpaceExW(dir, out var available, out _, out _)) return DestinationCheck.UnknownFreeBytes;
        return available > long.MaxValue ? long.MaxValue : (long)available;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(
        string lpDirectoryName,
        out ulong lpFreeBytesAvailableToCaller,
        out ulong lpTotalNumberOfBytes,
        out ulong lpTotalNumberOfFreeBytes);
}
