namespace TNDBackup.Core.Sources;

/// <summary>フォルダーを見に行った結果。「無い」と「見に行けなかった」を分ける。</summary>
public enum DirectoryProbe
{
    Exists,
    Missing,
    Unreachable,
}

/// <summary>フォルダーの有無と到達性を調べる口。テストでは差し替える。</summary>
public interface IFileSystemProbe
{
    DirectoryProbe ProbeDirectory(string path);
}

/// <summary>
/// 実ファイルシステムを見る IFileSystemProbe。
/// Directory.Exists は使わない: 届かない共有・権限の無いフォルダーも false になり、
/// 「見に行けなかった」と「無かった」の区別がつかないため。
/// 属性の読み取りを試し、DirectoryNotFound / FileNotFound だけを不在とする。
/// それ以外の失敗 (切断、未準備のドライブ、アクセス拒否など) は到達不能とする。
/// 読み取りには File.GetAttributes を使う。new DirectoryInfo(path).Attributes は
/// 不在のときに例外を投げず (FileAttributes)(-1) (Directory を含む全ビット) を返し、
/// 不在を「ある」と誤る (.NET 10 で実測)。
/// </summary>
public sealed class RealFileSystemProbe : IFileSystemProbe
{
    private readonly Func<string, FileAttributes> _readAttributes;

    public RealFileSystemProbe() : this(File.GetAttributes)
    {
    }

    /// <summary>テスト用の差し込み口: 属性の読み取りを差し替えて、任意の例外を注入できる。</summary>
    internal RealFileSystemProbe(Func<string, FileAttributes> readAttributes)
    {
        _readAttributes = readAttributes;
    }

    public DirectoryProbe ProbeDirectory(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = _readAttributes(path);
        }
        catch (DirectoryNotFoundException)
        {
            return DirectoryProbe.Missing;
        }
        catch (FileNotFoundException)
        {
            return DirectoryProbe.Missing;
        }
        catch (Exception)
        {
            // 見に行けなかった。不在とは扱わない。
            return DirectoryProbe.Unreachable;
        }

        // 同名のファイルはフォルダーとしては無い。
        return attributes.HasFlag(FileAttributes.Directory) ? DirectoryProbe.Exists : DirectoryProbe.Missing;
    }
}
