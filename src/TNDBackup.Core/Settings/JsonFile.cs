using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TNDBackup.Core.Settings;

/// <summary>
/// settings.json / state.json 共通の JSON 読み書き。
/// camelCase・インデント付き・enum は文字列・null は書かない・改行は LF。
/// </summary>
public static class JsonFile
{
    public static readonly JsonSerializerOptions Options = new()
    {
        // 読み込みは手書き JSON に寛容に (キーの大文字小文字・コメント・末尾カンマ)。書き込みは camelCase のまま。
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// ファイルを読んで T にする。ファイルが無ければ default。
    /// 壊れた JSON は JsonException のまま呼び出し側へ出す (握りつぶさない)。
    /// </summary>
    public static T? Read<T>(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            return default;
        }
        catch (DirectoryNotFoundException)
        {
            return default;
        }
        return JsonSerializer.Deserialize<T>(json, Options);
    }

    /// <summary>
    /// path + "." + GUID + ".tmp" に全部書いてから差し替える。書き込み途中で落ちても path は
    /// 「前回の完全な内容」か「今回の完全な内容」のどちらかになる。
    /// 一時ファイル名を書き込みごとに変えるのは、共有先で複数の PC が同時に書いても一時ファイルが
    /// 衝突しないようにするため (失敗時に片付けるのも自分の一時ファイルだけになる)。
    /// </summary>
    public static void WriteAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(value, Options);
        try
        {
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* 元の例外を優先する */ }
            throw;
        }
    }
}
