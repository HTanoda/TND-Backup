using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;

namespace TNDBackup.Headless;

/// <summary>
/// 画面なし実行の結果を受け取る口 (配布物の exe はここに通知を出す観測者を渡す)。
/// HeadlessRun が報告を得たときにだけ 1 回呼ぶ。取り消し・例外・設定ファイルの読み込み失敗では呼ばない。
/// 観測者が投げた例外は HeadlessRun がログに書いて飲み込み、終了コードは変えない。
/// </summary>
public interface IRunObserver
{
    /// <param name="settings">今回の実行に使った設定。</param>
    /// <param name="report">今回の実行の報告 (お試し実行・実行せずを含む)。</param>
    /// <param name="stateAfter">
    /// recorded が true なら state.json に保存した状態。false なら実行の前に読み込んだ状態
    /// (読めなかったときは空の状態)。
    /// </param>
    /// <param name="recorded">
    /// 今回の結果を state.json に保存できたとき true。保存しなかった (お試し実行、別の実行が進行中) か、
    /// 保存に失敗したときは false。
    /// </param>
    void Completed(BackupSettings settings, RunReport report, RunState stateAfter, bool recorded);
}
