using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Destination;

/// <summary>
/// 保存先の目印 &lt;保存先&gt;\.tndbackup\marker.json の中身。
/// Machines はこの保存先を使っている PC 名の一覧。
/// </summary>
public sealed record MarkerFile(Guid Id, DateTimeOffset CreatedAt, string CreatedBy, string AppVersion, IReadOnlyList<string> Machines);

public enum MarkerVerification
{
    Ok,
    Missing,
    Mismatch,
}

/// <summary>
/// 保存先の目印の作成・読み取り・照合。アプリが書き込み・削除してよいのは、
/// 目印の id が settings の markerId と一致した保存先の中だけ。
/// </summary>
public static class DestinationMarker
{
    public const string DirName = ".tndbackup";
    public const string FileName = "marker.json";

    public static string PathFor(string destinationRoot)
        => Path.Combine(destinationRoot, DirName, FileName);

    /// <summary>
    /// 新しい id で目印を作る。既に目印がある保存先では作り直さず InvalidOperationException
    /// (作り直すと、同じ保存先を使っている他の PC の照合が不一致になる。既存の保存先には AddMachine でつなぐ)。
    /// </summary>
    public static MarkerFile Create(string destinationRoot, string machineName, string appVersion)
    {
        if (TryRead(destinationRoot) is not null)
            throw new InvalidOperationException($"保存先には既に目印があります: {PathFor(destinationRoot)}");

        var marker = new MarkerFile(Guid.NewGuid(), DateTimeOffset.Now, machineName, appVersion, [machineName]);
        JsonFile.WriteAtomic(PathFor(destinationRoot), marker);
        return marker;
    }

    /// <summary>
    /// 目印を読む。目印が無い (FileNotFound / DirectoryNotFound) ときだけ null。
    /// 読めなかった (切断・アクセス拒否など) や壊れた JSON は例外のまま返す。
    /// </summary>
    public static MarkerFile? TryRead(string destinationRoot)
        => JsonFile.Read<MarkerFile>(PathFor(destinationRoot));

    public static MarkerVerification Verify(string destinationRoot, Guid expectedId)
    {
        var marker = TryRead(destinationRoot);
        if (marker is null) return MarkerVerification.Missing;
        return marker.Id == expectedId ? MarkerVerification.Ok : MarkerVerification.Mismatch;
    }

    /// <summary>PC 名を一覧に加える。登録済み (大文字小文字は区別しない) なら何もしない。</summary>
    public static void AddMachine(string destinationRoot, string machineName)
    {
        var marker = TryRead(destinationRoot)
            ?? throw new InvalidOperationException($"保存先に目印がありません: {PathFor(destinationRoot)}");

        var machines = marker.Machines ?? [];
        if (machines.Contains(machineName, StringComparer.OrdinalIgnoreCase)) return;

        JsonFile.WriteAtomic(PathFor(destinationRoot), marker with { Machines = [.. machines, machineName] });
    }
}
