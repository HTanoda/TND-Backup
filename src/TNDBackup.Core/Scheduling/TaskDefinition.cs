namespace TNDBackup.Core.Scheduling;

/// <summary>
/// 予約 (タスク スケジューラ) に登録する内容。毎日 1 回 DailyAt に起動し、RunAtLogon のときはサインイン時にも起動する。
/// </summary>
/// <param name="ExePath">起動する exe のフルパス。</param>
/// <param name="Arguments">exe に渡す引数 (無ければ空文字)。</param>
/// <param name="DailyAt">毎日の起動時刻 (分まで。秒は XML に書かれない)。</param>
/// <param name="RunAtLogon">サインイン時にも起動するか。</param>
public sealed record TaskDefinition(string ExePath, string Arguments, TimeOnly DailyAt, bool RunAtLogon);
