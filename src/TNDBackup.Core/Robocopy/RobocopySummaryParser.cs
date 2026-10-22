using System.Globalization;

namespace TNDBackup.Core.Robocopy;

/// <summary>robocopy の集計 (Files 行と Bytes 行)。列は Total / Copied / Skipped / Mismatch / FAILED / Extras。</summary>
public sealed record RobocopySummary(long FilesTotal, long FilesCopied, long FilesSkipped, long FilesFailed, long FilesExtras, long BytesTotal, long BytesCopied);

/// <summary>
/// /UNILOG: の末尾の集計を読む。/BYTES 無しの "15.347 g" 形式 (1024 倍単位の k / m / g / t) も読む。
/// Files 行と Bytes 行の両方がそろわなければ null。
/// </summary>
public static class RobocopySummaryParser
{
    const int Columns = 6;

    public static RobocopySummary? Parse(IEnumerable<string> logLines)
    {
        long[]? files = null, bytes = null;
        foreach (var line in logLines)
        {
            // 同じ見出しが複数あれば後ろを採る (ジョブの見出しの "Files : *.*" は数として読めないので落ちる)
            if (TryRow(line, "Files :", out var f))
                files = f;
            else if (TryRow(line, "Bytes :", out var b))
                bytes = b;
        }
        if (files is null || bytes is null)
            return null;
        return new RobocopySummary(files[0], files[1], files[2], files[4], files[5], bytes[0], bytes[1]);
    }

    static bool TryRow(string line, string heading, out long[] values)
    {
        values = [];
        var s = line.TrimStart();
        if (!s.StartsWith(heading, StringComparison.Ordinal))
            return false;

        var tokens = s[heading.Length..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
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
