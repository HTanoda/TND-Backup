using System.Text;
using System.Text.Json;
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

/// <summary>目印ファイルは在るが、照合に使える中身ではない (壊れた JSON・中身が null・id が無い)。</summary>
public sealed class MarkerCorruptException(string path, string reason, Exception? inner = null)
    : Exception($"保存先の目印を照合できません ({reason}): {path}", inner)
{
    public string MarkerPath { get; } = path;
}

/// <summary>目印を作ろうとしたが、既に目印ファイルが在る (中身が壊れていても上書きしない)。</summary>
public sealed class MarkerExistsException(string path, Exception inner)
    : IOException($"保存先には既に目印があります: {path}", inner)
{
    public string MarkerPath { get; } = path;
}

/// <summary>
/// 保存先の目印の作成・読み取り・照合。アプリが書き込み・削除してよいのは、
/// 目印の id が settings の markerId と一致した保存先の中だけ。
/// </summary>
public static class DestinationMarker
{
    public const string DirName = ".tndbackup";
    public const string FileName = "marker.json";

    private const int ErrorFileExists = unchecked((int)0x80070050);    // ERROR_FILE_EXISTS
    private const int ErrorAlreadyExists = unchecked((int)0x800700B7); // ERROR_ALREADY_EXISTS

    public static string PathFor(string destinationRoot)
        => Path.Combine(destinationRoot, DirName, FileName);

    /// <summary>
    /// 新しい id で目印を作る。既に在れば (壊れた中身でも、別の PC が同時に作った直後でも)
    /// 上書きせず MarkerExistsException。上書きすると、同じ保存先を使う他の PC の照合が不一致になる。
    /// 既存の保存先には AddMachine でつなぐ。
    /// 手順: 自分だけが持つ一意名の一時ファイル (.tndbackup\marker.&lt;guid&gt;.tmp) に全部書き、
    /// File.Move(overwrite: false) で marker.json として公開する。失敗時に消すのは自分の一時ファイルだけで、
    /// marker.json には一切触れない (片付けが他の PC の目印を消す経路を作らない)。
    /// </summary>
    public static MarkerFile Create(string destinationRoot, string machineName, string appVersion)
        => Create(destinationRoot, machineName, appVersion, static (stream, bytes) => stream.Write(bytes));

    /// <summary>テスト用の差し込み口: 一時ファイルへの書き込みを差し替えて、途中の失敗や競合を再現する。</summary>
    internal static MarkerFile Create(string destinationRoot, string machineName, string appVersion, Action<Stream, byte[]> writeTemp)
    {
        var path = PathFor(destinationRoot);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        var marker = new MarkerFile(Guid.NewGuid(), DateTimeOffset.Now, machineName, appVersion, [machineName]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(marker, JsonFile.Options);
        var tmp = Path.Combine(dir, "marker." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writeTemp(stream, bytes);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(tmp, path, overwrite: false);
            }
            catch (IOException e) when (e.HResult is ErrorFileExists or ErrorAlreadyExists)
            {
                throw new MarkerExistsException(path, e);
            }
        }
        catch
        {
            // 自分の一時ファイルだけを片付ける。path (marker.json) には触れない。
            try { File.Delete(tmp); } catch { /* 元の例外を優先する */ }
            throw;
        }
        return marker;
    }

    /// <summary>
    /// 目印を読む。目印ファイルが無い (FileNotFound / DirectoryNotFound) ときだけ null。
    /// 在るが照合に使えない (壊れた JSON・中身が null・id が無い) ときは MarkerCorruptException。
    /// 読めなかった (切断・アクセス拒否など) は元の例外のまま返す。
    /// </summary>
    public static MarkerFile? TryRead(string destinationRoot)
    {
        var path = PathFor(destinationRoot);
        string json;
        try
        {
            json = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        MarkerFile? marker;
        try
        {
            marker = JsonSerializer.Deserialize<MarkerFile>(json, JsonFile.Options);
        }
        catch (JsonException e)
        {
            throw new MarkerCorruptException(path, "JSON として読めません", e);
        }
        if (marker is null) throw new MarkerCorruptException(path, "中身が null です");
        if (marker.Id == Guid.Empty) throw new MarkerCorruptException(path, "id がありません");
        return marker;
    }

    public static MarkerVerification Verify(string destinationRoot, Guid expectedId)
        => Evaluate(destinationRoot, expectedId).Result;

    /// <summary>
    /// 目印を読んで照合する (Verify と DestinationProbe.Check の共通の判定)。
    /// 目印ファイルが無い → Missing。在るが照合できない → Mismatch (Marker は null)。
    /// 読めなかった (IOException など) は例外のまま返す。
    /// </summary>
    internal static (MarkerVerification Result, MarkerFile? Marker) Evaluate(string destinationRoot, Guid expectedId)
    {
        MarkerFile? marker;
        try
        {
            marker = TryRead(destinationRoot);
        }
        catch (MarkerCorruptException)
        {
            return (MarkerVerification.Mismatch, null);
        }

        if (marker is null) return (MarkerVerification.Missing, null);
        return (Matches(marker, expectedId) ? MarkerVerification.Ok : MarkerVerification.Mismatch, marker);
    }

    /// <summary>
    /// id が一致するか。どちらかが Guid.Empty なら一致としない
    /// (markerId を省いた手書きの settings と id の無い目印がそろって一致になるのを防ぐ)。
    /// </summary>
    internal static bool Matches(MarkerFile marker, Guid expectedId)
        => marker.Id != Guid.Empty && expectedId != Guid.Empty && marker.Id == expectedId;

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
