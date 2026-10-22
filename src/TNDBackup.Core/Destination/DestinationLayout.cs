using System.Globalization;

namespace TNDBackup.Core.Destination;

/// <summary>
/// 保存先の中の階層。
/// 複製: &lt;保存先&gt;\&lt;PC名&gt;\&lt;displayName&gt;
/// 退避: &lt;保存先&gt;\&lt;PC名&gt;\_deleted\yyyyMMdd
/// PC 名と displayName は「保存先の中の 1 階層のフォルダー名」でなければならない (ValidateFolderName)。
/// 区切りや .. を通すと、書き込み・削除の対象が保存先の外や _deleted を指してしまう。
/// </summary>
public sealed class DestinationLayout(string destinationRoot, string machineName)
{
    public const string DeletedDirName = "_deleted";

    public string MachineRoot { get; } = Path.Combine(destinationRoot, ValidateFolderName(machineName, nameof(machineName)));

    public string DeletedRoot => Path.Combine(MachineRoot, DeletedDirName);

    public string MirrorPath(string displayName)
        => Path.Combine(MachineRoot, ValidateFolderName(displayName, nameof(displayName)));

    public string DeletedDayPath(DateOnly day)
        => Path.Combine(DeletedRoot, day.ToString("yyyyMMdd", CultureInfo.InvariantCulture));

    /// <summary>
    /// MachineRoot 直下のフォルダーのうち、_deleted でも既知の displayName でもないものの名前
    /// (大文字小文字は区別しない。. で始まる名前は対象外)。MachineRoot がまだ無ければ空。
    /// </summary>
    public IReadOnlyList<string> OrphanMirrors(IEnumerable<string> knownDisplayNames)
    {
        var known = new HashSet<string>(knownDisplayNames, StringComparer.OrdinalIgnoreCase) { DeletedDirName };

        IEnumerable<string> dirs;
        try
        {
            dirs = Directory.EnumerateDirectories(MachineRoot).ToList();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }

        return dirs
            .Select(d => Path.GetFileName(d))
            .Where(name => !name.StartsWith('.') && !known.Contains(name))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// name が保存先の中の 1 階層のフォルダー名として安全なら name を返し、そうでなければ ArgumentException。
    /// 拒否するもの: 空・空白のみ / 区切り (\ /) を含む / 完全修飾パス / . で始まる (. と .. を含む) /
    /// _deleted (大文字小文字は区別しない) / ファイル名に使えない文字 / 末尾がドットか空白。
    /// </summary>
    internal static string ValidateFolderName(string name, string paramName)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("フォルダー名が空です。", paramName);
        if (name.Contains('\\') || name.Contains('/') || Path.IsPathFullyQualified(name))
            throw new ArgumentException($"フォルダー名に区切りやパスは使えません: {name}", paramName);
        if (name.StartsWith('.'))
            throw new ArgumentException($"フォルダー名を . で始めることはできません: {name}", paramName);
        if (string.Equals(name, DeletedDirName, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"フォルダー名に {DeletedDirName} は使えません。", paramName);
        if (name.IndexOfAny(InvalidNameChars) >= 0)
            throw new ArgumentException($"フォルダー名に使えない文字が含まれています: {name}", paramName);
        if (name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException($"フォルダー名の末尾にドットや空白は使えません: {name}", paramName);
        return name;
    }
}
