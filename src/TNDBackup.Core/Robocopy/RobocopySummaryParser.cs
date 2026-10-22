using System.Globalization;

namespace TNDBackup.Core.Robocopy;

/// <summary>robocopy の集計 (Files 行と Bytes 行)。列は Total / Copied / Skipped / Mismatch / FAILED / Extras。</summary>
public sealed record RobocopySummary(long FilesTotal, long FilesCopied, long FilesSkipped, long FilesFailed, long FilesExtras, long BytesTotal, long BytesCopied);

/// <summary>
/// /UNILOG: の末尾の集計を読む。/BYTES 無しの "15.347 g" 形式 (1024 倍単位の k / m / g / t) も読む。
/// <para>
/// 見出しの語はコンソールのコードページで言語が変わる (932 では "ファイル:" / "バイト:"、437 / 65001 では "Files :" / "Bytes :")。
/// 行は次の 2 通りで探し、どちらでも Files 行と Bytes 行がそろわなければ null を返す:
/// (1) 語: ":" の左が Files / ファイル、Bytes / バイト の行 (後ろに出たものを採る)。
/// (2) 位置: 最後の区切り線 (-----) の後ろの空でない行を 見出し / Dirs / Files / Bytes / Times / Ended の固定順とみなし、
///     3 行目を Files、4 行目を Bytes として読む (語が未知の言語でも読めるように)。
/// </para>
/// </summary>
public static class RobocopySummaryParser
{
    const int Columns = 6;

    static readonly string[] FilesLabels = { "Files", "ファイル" };
    static readonly string[] BytesLabels = { "Bytes", "バイト" };

    public static RobocopySummary? Parse(IEnumerable<string> logLines)
    {
        var lines = logLines as IList<string> ?? logLines.ToList();
        long[]? files = null, bytes = null;

        // (1) 語で探す
        foreach (var line in lines)
        {
            if (!TryRow(line, out var label, out var values))
                continue;
            if (FilesLabels.Contains(label))
                files = values;
            else if (BytesLabels.Contains(label))
                bytes = values;
        }

        // (2) 語で見つからなかった行は、区切り線の後ろの位置で探す
        if (files is null || bytes is null)
        {
            int dash = -1;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                if (lines[i].TrimStart().StartsWith("-----", StringComparison.Ordinal))
                {
                    dash = i;
                    break;
                }
            }
            if (dash >= 0)
            {
                var rows = lines.Skip(dash + 1).Where(l => l.Trim().Length > 0).ToList();
                if (files is null && rows.Count > 2 && TryRow(rows[2], out _, out var f))
                    files = f;
                if (bytes is null && rows.Count > 3 && TryRow(rows[3], out _, out var b))
                    bytes = b;
            }
        }

        if (files is null || bytes is null)
            return null;
        return new RobocopySummary(files[0], files[1], files[2], files[4], files[5], bytes[0], bytes[1]);
    }

    /// <summary>"ラベル : 数×6" の行を読む。数のあとに単位 (k / m / g / t) が続いてもよい。</summary>
    static bool TryRow(string line, out string label, out long[] values)
    {
        label = "";
        values = [];
        var colon = line.IndexOf(':');
        if (colon <= 0)
            return false;
        label = line[..colon].Trim();

        var tokens = line[(colon + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<long>(Columns);
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!double.TryParse(tokens[i].Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                return false;
            double mul = 1;
            if (i + 1 < tokens.Length && UnitOf(tokens[i + 1]) is { } u)
            {
                mul = u;
                i++;
            }
            list.Add((long)Math.Round(n * mul));
        }
        if (list.Count != Columns)
            return false;
        values = list.ToArray();
        return true;
    }

    static double? UnitOf(string token) => token switch
    {
        "k" => 1024d,
        "m" => 1024d * 1024,
        "g" => 1024d * 1024 * 1024,
        "t" => 1024d * 1024 * 1024 * 1024,
        _ => null,
    };
}
