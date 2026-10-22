namespace TNDBackup.Core.Run;

/// <param name="DryRun">お試し実行。一覧だけを取り、保存先には何も書かない (間引きもしない)。</param>
/// <param name="Force">間引きを無視する (画面の「今すぐバックアップ」)。</param>
/// <param name="OverrideGuard">大量の変更の歯止めを外す (状態画面の「このまま実行」)。</param>
/// <param name="MachineName">保存先の中の PC 名フォルダーの名前 (目印の Machines にも登録する)。</param>
/// <param name="AppVersion">アプリのバージョン (ログ用)。</param>
public sealed record RunOptions(bool DryRun, bool Force, bool OverrideGuard, string MachineName, string AppVersion);
