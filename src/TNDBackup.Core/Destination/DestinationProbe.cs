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

/// <summary>保存先の確認結果。Marker と FreeBytes は Ok のときだけ意味を持つ (それ以外は null / 0)。</summary>
public sealed record DestinationCheck(DestinationStatus Status, MarkerFile? Marker, long FreeBytes);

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

        MarkerFile? marker;
        try
        {
            marker = DestinationMarker.TryRead(d.Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // フォルダーは見えたが目印を読めなかった (直後の切断、アクセス拒否など)。
            // 「目印が無い」とは扱わない。
            return Unreachable;
        }

        if (marker is null) return new DestinationCheck(DestinationStatus.MarkerMissing, null, 0);
        if (marker.Id != d.MarkerId) return new DestinationCheck(DestinationStatus.MarkerMismatch, marker, 0);
        return new DestinationCheck(DestinationStatus.Ok, marker, FreeBytes(d.Path));
    }

    private static readonly DestinationCheck Unreachable = new(DestinationStatus.Unreachable, null, 0);

    /// <summary>
    /// 呼び出し元が使える空き容量。DriveInfo は UNC パスを扱えないため GetDiskFreeSpaceExW を使う。
    /// 取れなければ 0。
    /// </summary>
    private static long FreeBytes(string path)
    {
        // UNC の場合は末尾の \ が必須 (ドライブ文字のパスでも付けて問題ない)。
        var dir = path.EndsWith('\\') ? path : path + "\\";
        if (!GetDiskFreeSpaceExW(dir, out var available, out _, out _)) return 0;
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
