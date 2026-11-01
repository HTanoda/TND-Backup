using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 画面の 1 か所 (保存先 / 対象 / 予約 / 全体) の InfoBar に出す 1 行。操作した部品のそばに結果を出すため、場所ごとに 1 つ持つ。
/// 文は確かめた範囲だけを言う (設計書 §7-5)。UI スレッドから使う。
/// </summary>
public sealed class InfoMessage : ObservableObject
{
    private bool _isOpen;
    private string _text = string.Empty;
    private InfoBarSeverity _severity = InfoBarSeverity.Informational;

    /// <summary>InfoBar の閉じるボタンからも書かれる (TwoWay)。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    public InfoBarSeverity Severity
    {
        get => _severity;
        private set => SetProperty(ref _severity, value);
    }

    public void Show(InfoBarSeverity severity, string text)
    {
        Severity = severity;
        Text = text;
        IsOpen = true;
    }

    public void Clear() => IsOpen = false;
}
