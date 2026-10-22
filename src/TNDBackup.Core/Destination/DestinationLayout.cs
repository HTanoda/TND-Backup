using System.Globalization;

namespace TNDBackup.Core.Destination;

/// <summary>
/// 保存先の中の階層。
/// 複製: &lt;保存先&gt;\&lt;PC名&gt;\&lt;displayName&gt;
/// 退避: &lt;保存先&gt;\&lt;PC名&gt;\_deleted\yyyyMMdd
/// </summary>
public sealed class DestinationLayout(string destinationRoot, string machineName)
{
    public const string DeletedDirName = "_deleted";

    public string MachineRoot { get; } = Path.Combine(destinationRoot, machineName);

    public string DeletedRoot => Path.Combine(MachineRoot, DeletedDirName);

    public string MirrorPath(string displayName) => Path.Combine(MachineRoot, displayName);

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
}
