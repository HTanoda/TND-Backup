using System.Globalization;
using TNDBackup.Core.Robocopy;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;

namespace TNDBackup.Headless;

/// <summary>RunReport を標準出力の行にする (I/O はしない)。画面の「今回の結果」も同じ文言を使う。</summary>
public static class ReportText
{
    /// <summary>
    /// 対象ごとの行。複製した (またはお試しで見込んだ) 対象と失敗した対象を設定の順に、
    /// 次に飛ばした対象 (歯止め以外)、最後に歯止めで止めた対象。
    /// </summary>
    /// <param name="guardOverrideCommand">歯止めで止めた対象の行に添える、実行し直すためのコマンド (呼び出し側が HeadlessArguments.GuardOverrideCommand で組み立てる)。</param>
    public static IEnumerable<string> SourceLines(RunReport report, string guardOverrideCommand)
    {
        foreach (var s in report.Sources.Where(s => s.Skip == SkipReason.None))
            yield return ResultLine(s);
        foreach (var s in report.Sources.Where(s => s.Skip is not (SkipReason.None or SkipReason.GuardBlocked)))
            yield return $"{s.DisplayName}: 飛ばしました ({SkipText(s.Skip)})";
        foreach (var s in report.Sources.Where(s => s.Skip == SkipReason.GuardBlocked))
            yield return GuardLine(s, guardOverrideCommand);
    }

    /// <summary>
    /// 最後の 1 行 (全体の結果)。実行せずは理由を、失敗ありはログの案内を添える。
    /// 保存先が無いのか、在るが正しくないのかは設定を見て言い分ける。
    /// </summary>
    /// <param name="failureLogNote">失敗ありのときに添えるログの案内。ログに書けたかを確かめた呼び出し側が文を決める。</param>
    public static string FinalLine(RunReport report, BackupSettings settings, string failureLogNote) => report.Outcome switch
    {
        RunOutcome.NotRun => $"実行しませんでした ({NotRunText(report.NotRun, report.SettingsIssue, settings)})",
        RunOutcome.Failed => $"失敗あり。{failureLogNote}",
        RunOutcome.SuccessWithWarnings when report.DryRun => "お試し実行を終えました (警告あり。保存先には何も書いていません)",
        RunOutcome.SuccessWithWarnings => "完了 (警告あり)",
        _ when report.DryRun => "お試し実行を終えました (保存先には何も書いていません)",
        _ => "完了 (すべて成功)",
    };

    static string ResultLine(SourceReport s)
    {
        if (!RobocopyExitCode.IsSuccess(s.RobocopyExitCode))
        {
            if (s.Space is { } space)
                return $"{s.DisplayName}: 失敗しました (保存先の空き容量が足りません: 必要 {Size(space.RequiredBytes)} / 空き {Size(space.FreeBytes)})";
            var staging = s.StagingFailures > 0 ? $"、退避できなかった項目 {s.StagingFailures} 件" : "";
            return $"{s.DisplayName}: 失敗しました (終了コード {s.RobocopyExitCode}{staging})";
        }

        var copied = s.Summary is { } summary
            ? $"コピー {summary.FilesCopied} 件 {Size(summary.BytesCopied)}"
            : "コピー 件数不明";
        var staged = s.StagedExtras + s.StagedOverwrites;
        var unstaged = s.UnstagedChanges > 0
            ? $"。一覧の後に {s.UnstagedChanges} 件が変更され、旧版を退避できなかった可能性があります"
            : "";
        return $"{s.DisplayName}: {copied} / 退避 {staged} 件 (消える {s.StagedExtras}、書き換え {s.StagedOverwrites}){unstaged}";
    }

    static string GuardLine(SourceReport s, string guardOverrideCommand)
    {
        if (s.Guard is not { } g)
            return $"{s.DisplayName}: 変更が大きすぎるため止めました";
        var percent = (g.Ratio * 100).ToString("0", CultureInfo.InvariantCulture);
        return $"{s.DisplayName}: 変更が大きすぎるため止めました (退避 {g.StagedCount} 件 / 複製側 {g.MirrorFiles} 件、{percent}%)。"
               + $"確かめたうえで実行するには {guardOverrideCommand}";
    }

    /// <summary>1 GB 未満は MB、それ以上は GB。小数 1 桁 (1024 倍単位、InvariantCulture)。設定画面の概算サイズも同じ書式を使う。</summary>
    public static string Size(long bytes)
    {
        const double Mb = 1024d * 1024;
        const double Gb = Mb * 1024;
        return bytes >= Gb
            ? (bytes / Gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : (bytes / Mb).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }

    // 既定の腕 (_) は書かない: 理由を足したときに文言の書き忘れをビルドで止める (Directory.Build.props の CS8509)。
    // ToastText も同じ文を使う (文言の表を二重に持たない)。
    internal static string SkipText(SkipReason reason) => reason switch
    {
        SkipReason.SourceMissing => "元フォルダーがありません",
        SkipReason.SourceUnreachable => "元フォルダーを見に行けません",
        SkipReason.SourceEmpty => "元フォルダーが空です。外付けが外れていませんか",
        SkipReason.NestedWithDestination => "元フォルダーと保存先が重なっているか、表示名をフォルダー名に使えません",
        SkipReason.GuardBlocked => "変更が大きすぎます",
        SkipReason.None => "飛ばしていません",
    };

    internal static string NotRunText(NotRunReason reason, SettingsIssue issue, BackupSettings settings) => reason switch
    {
        NotRunReason.NoDestinationConfigured when settings.Destination is null => "保存先が設定されていません",
        NotRunReason.NoDestinationConfigured => "保存先の設定が正しくありません",
        NotRunReason.DestinationUnreachable => "保存先が見つかりません",
        NotRunReason.MarkerMissing => "保存先に目印がありません",
        NotRunReason.MarkerMismatch => "保存先の目印が違います",
        NotRunReason.Throttled => "前回の成功から間もないため",
        NotRunReason.InsufficientSpace => "保存先の空き容量が足りません",
        NotRunReason.NoSourcesConfigured => "対象が設定されていません",
        NotRunReason.InvalidSettings => SettingsIssueText(issue),
        NotRunReason.AnotherRunInProgress => "別の実行が進行中です",
        NotRunReason.None => "理由不明",
    };

    static string SettingsIssueText(SettingsIssue issue) => issue switch
    {
        SettingsIssue.DuplicateDisplayName or SettingsIssue.DuplicateId => "設定に同じ表示名か同じ Id の対象があります",
        SettingsIssue.MissingId => "設定に Id の無い対象があります",
        SettingsIssue.DataRootOverlap => "データの置き場が保存先のフォルダーと重なっています",
        SettingsIssue.None => "設定が正しくありません",
    };
}
