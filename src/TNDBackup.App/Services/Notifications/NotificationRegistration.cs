using System.Diagnostics;
using Microsoft.Win32;
using Microsoft.Windows.AppNotifications;
using TNDBackup.Core.Logging;

namespace TNDBackup.App.Services.Notifications;

/// <summary>
/// アンインストーラーが呼ぶ <c>--unregister-notifications</c> の中身 (TND Shuttle の同名の処理と同じ規則)。
/// 通知の登録 (HKCU の COM 登録) を消す。設定・状態・ログ・保存先には触れない。
/// </summary>
internal static class NotificationRegistration
{
    /// <summary>
    /// 登録の実体は 3 つ: <c>AppUserModelId\&lt;exe のフルパスの \ を . に置き換えた名前&gt;</c> (値は NotificationGUID)、
    /// <c>AppUserModelId\{その GUID}</c>、<c>CLSID\{アクティベーター}</c>。<c>UnregisterAll()</c> は後ろ 2 つしか消さず、
    /// exe パスのキーを消し残す (TND Shuttle での実測)。Inno Setup の定数には \ を . に置き換える手段が無く
    /// [Registry] では書けないので、自分で作った登録はここで自分で消す。
    /// <para>
    /// 先に「exe パスのキーが在るか」を見るのは、<b>登録が無い状態で <c>UnregisterAll()</c> を呼ぶと、消すどころか
    /// 空の <c>AppUserModelId\{新しい GUID}</c> を 1 本作って終わる</b>ため (呼ぶたびに別の GUID で増える。TND Shuttle での実測)。
    /// 一度も通知を出さずにアンインストールした場合にこれを踏む。触るのはこの 1 本だけで、キーの列挙はしない。
    /// </para>
    /// 例外は Debug 出力と log (あれば) に書き、常に 0 を返す (アンインストールを止めない。消せなくても残るのは値 1 個のキー)。
    /// </summary>
    /// <param name="log">失敗の書き出し先 (アンインストーラーからの起動では既定のデータの置き場のログ)。null なら Debug 出力だけ。</param>
    public static int UnregisterAll(DailyFileLogger? log)
    {
        try
        {
            // 変換は「すべての \ を . に」だけ (TND Shuttle で実機のキー名と序数比較で一致を確認済み)。
            if (Environment.ProcessPath is { Length: > 0 } exePath)
            {
                var keyPath = @"Software\Classes\AppUserModelId\" + exePath.Replace('\\', '.');

                bool registered;
                using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
                {
                    registered = key is not null;
                }

                if (registered)
                {
                    try
                    {
                        AppNotificationManager.Default.UnregisterAll();
                    }
                    catch (Exception ex)
                    {
                        // 消せなくても、このあとキーごと消すので進む。
                        Debug.WriteLine("[unregister-notifications] UnregisterAll: " + ex.Message);
                        log?.Warn(Module, $"通知の登録 (COM) を解除できませんでした。登録のキーは続けて消します: {ex.GetType().Name}: {ex.Message}");
                    }

                    Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
                }
            }
        }
        catch (Exception ex)
        {
            // 解除できなくてもアンインストールを止めない。理由はログに残す (README の案内)。
            Debug.WriteLine("[unregister-notifications] " + ex.Message);
            log?.TryError(Module, "通知の登録を解除できませんでした。", ex);
        }

        return 0;
    }

    private const string Module = "uninstall";
}
