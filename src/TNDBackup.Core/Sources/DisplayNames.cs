using TNDBackup.Core.Destination;

namespace TNDBackup.Core.Sources;

/// <summary>
/// 元フォルダー名から、保存先の中の複製フォルダー名 (displayName) を作る。
/// Normalize の戻り値は常に DestinationLayout.MirrorPath の検証を通る。
/// </summary>
public static class DisplayNames
{
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Normalize(string folderName)
    {
        var chars = (folderName ?? string.Empty).ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            // \ と / は Windows では InvalidChars に含まれるが、環境に依らず区切りは必ず置換する。
            if (chars[i] == '\\' || chars[i] == '/' || Array.IndexOf(InvalidChars, chars[i]) >= 0)
                chars[i] = '_';
        }

        var name = new string(chars).TrimEnd('.', ' ');
        // MirrorPath は string.IsNullOrWhiteSpace で Unicode 空白 (全角空白、NBSP など) だけの名前も拒否する。
        // TrimEnd は ASCII の空白しか見ないので、ここでも同じ判定で Folder に落とす。
        if (string.IsNullOrWhiteSpace(name)) return "Folder";

        // . で始まる名前は MirrorPath が拒否する (. と .. も)。隠しフォルダーは _ 始まりにする。
        if (name[0] == '.') name = "_" + name[1..];

        if (ReservedNames.Contains(name)) return name + "_";

        // 退避先と衝突する名前。
        if (string.Equals(name, DestinationLayout.DeletedDirName, StringComparison.OrdinalIgnoreCase))
            return name + "_";

        return name;
    }

    /// <summary>
    /// 重複 (大文字小文字は区別しない) に " (2)"、" (3)" を付けて一意にする。順序は保つ。
    /// 付けた名前が別の名前と衝突するときは、空いている番号まで進める。
    /// </summary>
    public static IReadOnlyList<string> MakeUnique(IEnumerable<string> names)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in names)
        {
            var candidate = name;
            for (var n = 2; used.Contains(candidate); n++)
                candidate = $"{name} ({n})";
            used.Add(candidate);
            result.Add(candidate);
        }
        return result;
    }
}
