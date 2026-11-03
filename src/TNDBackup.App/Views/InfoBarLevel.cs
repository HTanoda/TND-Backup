using Microsoft.UI.Xaml.Controls;
using TNDBackup.Headless;

namespace TNDBackup.App.Views;

/// <summary>
/// 画面の重さ (<see cref="StatusLevel"/>) を InfoBar の種類に写す (x:Bind の関数として使う)。
/// ViewModel が XAML の型 (InfoBarSeverity) を持たないための口。
/// </summary>
public static class InfoBarLevel
{
    public static InfoBarSeverity Severity(StatusLevel level) => level switch
    {
        StatusLevel.Normal => InfoBarSeverity.Informational,
        StatusLevel.Success => InfoBarSeverity.Success,
        StatusLevel.Warning => InfoBarSeverity.Warning,
        StatusLevel.Error => InfoBarSeverity.Error,
    };
}
