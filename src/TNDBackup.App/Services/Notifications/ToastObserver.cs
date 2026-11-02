using TNDBackup.Core.Logging;
using TNDBackup.Core.Notifications;
using TNDBackup.Core.Run;
using TNDBackup.Core.Settings;
using TNDBackup.Core.State;
using TNDBackup.Headless;

namespace TNDBackup.App.Services.Notifications;

/// <summary>
/// 画面なしの実行 (予約の <c>--run</c> など) の結果からトーストを出す観測者。
/// 出すかどうかは <see cref="NotificationPolicy.Decide"/>、文は <see cref="ToastText.For"/> が決める。
/// <para>
/// 登録 (<see cref="ToastSender.Register"/>) は最初のトーストを出す直前に 1 回だけ行う (画面なしのプロセスでも登録が要る)。
/// 出すものが無い実行 (お試し実行を含む) では登録もしない。<b>解除はしない</b> (消すとクリックで exe を起動できなくなる)。
/// 登録の例外はそのまま投げる (HeadlessRun が詳細をログに書いて飲み込み、終了コードは変えない)。
/// 表示の例外は 1 件ごとにログに書いて、残りの通知を続ける。
/// </para>
/// </summary>
internal sealed class ToastObserver : IRunObserver
{
    private const string Module = "toast";

    private readonly ToastSender _sender;
    private readonly ILogger _log;
    private bool _registered;

    public ToastObserver(ToastSender sender, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(log);
        _sender = sender;
        _log = log;
    }

    public void Completed(BackupSettings settings, RunReport report, RunState stateAfter, bool recorded)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime);
        var alerts = NotificationPolicy.Decide(settings, report, stateAfter, today);
        if (alerts.Count == 0)
        {
            return;
        }

        if (!_sender.IsSupported)
        {
            _log.Warn(Module, $"この PC では通知の基盤が使えないため、通知 {alerts.Count} 件を出しません。");
            return;
        }

        if (!_registered)
        {
            _sender.Register(onInvoked: null);
            _registered = true;
        }

        foreach (var alert in alerts)
        {
            // 文の組み立ても 1 件ごとの try の中で行う (名前の無い列挙値などで組み立てが投げても、残りの通知は出す)。
            string? title = null;
            try
            {
                (title, var body) = ToastText.For(alert, report, settings);
                _sender.Show(title, body);
                // 表示されたかは確かめられないので「要求しました」と書く。
                _log.Info(Module, $"通知の表示を要求しました ({alert.Kind}): {title}");
            }
            catch (Exception ex)
            {
                // 1 件出せなくても、残りの通知は出す (詳細はログにだけ)。
                _log.Error(Module, title is null
                    ? $"通知の文を組み立てられませんでした ({alert.Kind})"
                    : $"通知を出せませんでした ({alert.Kind}): {title}", ex);
            }
        }
    }
}
