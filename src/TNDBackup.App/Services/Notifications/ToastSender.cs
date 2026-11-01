using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace TNDBackup.App.Services.Notifications;

/// <summary>
/// Windows App SDK の AppNotification でトーストを出す (構成は TND Shuttle の AppNotificationToastSender と同じ)。
/// パッケージ化していない (Unpackaged) この形では <see cref="Register"/> が自分の exe を COM サーバーとして HKCU に登録する
/// (キーは exe のフルパスから決まる。消すのはアンインストーラーが呼ぶ <see cref="NotificationRegistration.UnregisterAll"/>)。
/// <para>
/// <b>Unregister は呼ばない。</b> 画面なしの実行 (予約) が出したトーストを、そのプロセスが終わったあとにクリックしたとき
/// exe を起動してもらうには登録が残っている必要がある。
/// </para>
/// </summary>
internal sealed class ToastSender
{
    /// <summary>通知センターに出る名前。</summary>
    private const string DisplayName = "TND Backup";

    public bool IsSupported => AppNotificationManager.IsSupported();

    /// <summary>
    /// このプロセスを通知の受け口として登録する。onInvoked はトーストがクリックされたときに呼ばれる (UI スレッドとは限らない)。
    /// <b>NotificationInvoked の購読は Register より前</b>に行う: 後にすると、アプリが閉じているときのクリックで起動された
    /// このプロセスに届くはずのクリックが失われる。画面なしの実行は onInvoked を渡さない (受け取る画面が無い)。
    /// </summary>
    public void Register(Action? onInvoked)
    {
        if (onInvoked is not null)
        {
            AppNotificationManager.Default.NotificationInvoked += (_, _) => onInvoked();
        }

        var icon = new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        AppNotificationManager.Default.Register(DisplayName, icon);
    }

    /// <summary>見出しと本文の 2 行のトーストを出す。戻ったことは「表示を要求した」でしかない (表示されたかは確かめられない)。</summary>
    public void Show(string title, string body)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(body);
        var notification = new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification();
        AppNotificationManager.Default.Show(notification);
    }
}
