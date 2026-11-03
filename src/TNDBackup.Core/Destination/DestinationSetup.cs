using TNDBackup.Core.Settings;

namespace TNDBackup.Core.Destination;

/// <summary>利用者が選んだ保存先のフォルダーの状態 (設定画面の分岐に使う)。</summary>
public enum DestinationInspection
{
    /// <summary>見に行けなかった、または無い (選択ダイアログから来たパスが無いのは、抜かれたドライブなどと同じ扱い。作り直さない)。</summary>
    Unreachable,
    /// <summary>ファイルなど、フォルダーではない。</summary>
    NotAFolder,
    /// <summary>目印ファイルは在るが、照合に使える中身ではない (上書きしない)。</summary>
    MarkerCorrupt,
    /// <summary>目印がある (既存の保存先。採用できる)。</summary>
    HasMarker,
    /// <summary>目印が無く、空のフォルダー (ここに目印を作れる)。</summary>
    EmptyFolder,
    /// <summary>目印が無く、中身があるフォルダー (中に TND Backup フォルダーを作るのが既定)。</summary>
    NonEmptyFolder,
}

/// <summary>
/// 保存先の確認結果。Marker は HasMarker のときだけ目印。
/// HasThisMachine: 目印の Machines にこの PC 名がある (大文字小文字は区別しない)、または &lt;保存先&gt;\&lt;PC 名&gt; のフォルダーが有る。
/// </summary>
public sealed record DestinationInspected(DestinationInspection Kind, MarkerFile? Marker, bool HasThisMachine);

/// <summary>設定画面で利用者が選んだフォルダーの判定と、目印の作成・採用。</summary>
public static class DestinationSetup
{
    public const string SubfolderName = "TND Backup";

    /// <summary>
    /// path の状態を調べる。存在確認の false を「無い」と読まないため File.GetAttributes の例外で判定し、
    /// 見に行けなかったもの (無い場合を含む) はすべて Unreachable にする。書き込みは一切しない。
    /// </summary>
    /// <exception cref="ArgumentException">path が完全修飾でない、または machineName がフォルダー名として使えない。</exception>
    public static DestinationInspected Inspect(string path, string machineName)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException($"完全修飾のパスではありません: {path}", nameof(path));
        DestinationLayout.ValidateFolderName(machineName, nameof(machineName));

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception)
        {
            // FileNotFound / DirectoryNotFound も含めて到達不能 (選んだ直後に無いのは、抜かれた・切断されたと区別できない)
            return new DestinationInspected(DestinationInspection.Unreachable, null, false);
        }
        if ((attributes & FileAttributes.Directory) == 0)
            return new DestinationInspected(DestinationInspection.NotAFolder, null, false);

        try
        {
            MarkerFile? marker;
            try
            {
                marker = DestinationMarker.TryRead(path);
            }
            catch (MarkerCorruptException)
            {
                return new DestinationInspected(DestinationInspection.MarkerCorrupt, null, HasMachineFolder(path, machineName));
            }

            if (marker is not null)
            {
                var listed = (marker.Machines ?? []).Contains(machineName, StringComparer.OrdinalIgnoreCase);
                return new DestinationInspected(DestinationInspection.HasMarker, marker, listed || HasMachineFolder(path, machineName));
            }

            if (!Directory.EnumerateFileSystemEntries(path).Any())
                return new DestinationInspected(DestinationInspection.EmptyFolder, null, false);
            return new DestinationInspected(DestinationInspection.NonEmptyFolder, null, HasMachineFolder(path, machineName));
        }
        catch (Exception)
        {
            // 目印・一覧・PC 名フォルダーを読めなかった (切断・アクセス拒否など)
            return new DestinationInspected(DestinationInspection.Unreachable, null, false);
        }
    }

    /// <summary>既存の保存先 (目印あり) をそのまま使う設定。</summary>
    public static DestinationSettings Adopt(string path, MarkerFile marker)
        => new(path, marker.Id);

    /// <summary>path に新しい目印を作り、それを指す設定を返す。既に目印が在れば MarkerExistsException (上書きしない)。</summary>
    public static DestinationSettings CreateHere(string path, string machineName, string appVersion)
    {
        var marker = DestinationMarker.Create(path, machineName, appVersion);
        return new DestinationSettings(path, marker.Id);
    }

    /// <summary>
    /// parent\TND Backup を作り、その中に目印を作る。既にその名前のフォルダーが有って空でない・目印がある場合に
    /// Inspect し直すのは呼び出し側 (画面) の責務 (目印があれば CreateHere が MarkerExistsException)。
    /// </summary>
    public static DestinationSettings CreateSubfolder(string parent, string machineName, string appVersion)
    {
        var sub = Path.Combine(parent, SubfolderName);
        Directory.CreateDirectory(sub);
        return CreateHere(sub, machineName, appVersion);
    }

    /// <summary>
    /// &lt;path&gt;\&lt;machineName&gt; のフォルダーが有るか。無いと言われた (FileNotFound / DirectoryNotFound) ときだけ false。
    /// それ以外の例外は上に出す (見に行けなかったものを「無い」と読まない)。
    /// </summary>
    static bool HasMachineFolder(string path, string machineName)
    {
        try
        {
            return (File.GetAttributes(Path.Combine(path, machineName)) & FileAttributes.Directory) != 0;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
