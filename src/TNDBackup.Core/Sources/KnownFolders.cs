using System.Runtime.InteropServices;

namespace TNDBackup.Core.Sources;

/// <summary>Windows の既知フォルダー (一覧に出す順)。</summary>
public enum KnownFolderKind { Documents, Desktop, Pictures, Videos, Music, Downloads, Contacts, Favorites }

public sealed record KnownFolder(KnownFolderKind Kind, string Path);

/// <summary>
/// 既知フォルダーの「実際の場所」。OneDrive の「既知のフォルダーの移動」や利用者による場所の変更で
/// %USERPROFILE%\Documents とは限らないので、SHGetKnownFolderPath に聞く。読み取りだけで、何も作らない。
/// </summary>
public static class KnownFolders
{
    // enum の順。この並びがそのまま一覧の順序になる。
    private static readonly (KnownFolderKind Kind, Guid Id)[] Table =
    [
        (KnownFolderKind.Documents, new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7")),
        (KnownFolderKind.Desktop, new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641")),
        (KnownFolderKind.Pictures, new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB")),
        (KnownFolderKind.Videos, new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC")),
        (KnownFolderKind.Music, new Guid("4BD8D571-6D19-48D3-BE97-422220080E43")),
        (KnownFolderKind.Downloads, new Guid("374DE290-123F-4565-9164-39C4925E467B")),
        (KnownFolderKind.Contacts, new Guid("56784854-C6CB-462B-8169-88E350ACB882")),
        (KnownFolderKind.Favorites, new Guid("1777F761-68AD-4D8A-87BD-30B759FA33DD")),
    ];

    /// <summary>この PC で取得できた既知フォルダーを enum の順に返す。取得に失敗したもの・パスが空のものは含めない。</summary>
    public static IReadOnlyList<KnownFolder> Resolve() => Resolve(GetPathFromShell);

    /// <summary>テスト用の差し込み口。getPath は失敗を null で返してよい (例外・負の HRESULT 相当・空白だけのパスも「無い」扱い)。</summary>
    internal static IReadOnlyList<KnownFolder> Resolve(Func<Guid, string?> getPath)
    {
        var result = new List<KnownFolder>();
        foreach (var (kind, id) in Table)
        {
            string? path;
            try
            {
                path = getPath(id);
            }
            catch (Exception)
            {
                // 1 つの既知フォルダーの取得失敗で、他の一覧まで失わない。
                continue;
            }

            if (string.IsNullOrWhiteSpace(path))
                continue;
            result.Add(new KnownFolder(kind, path));
        }

        return result;
    }

    private static string? GetPathFromShell(Guid id)
    {
        var hr = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var ptr);
        try
        {
            return hr >= 0 ? Marshal.PtrToStringUni(ptr) : null;
        }
        finally
        {
            // 失敗時も ptr が設定されていることがあるので、常に解放する (IntPtr.Zero なら何もしない)。
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
