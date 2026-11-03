using CommunityToolkit.Mvvm.ComponentModel;
using TNDBackup.Headless;

namespace TNDBackup.App.ViewModels;

/// <summary>
/// 画面の 1 か所 (保存先 / 対象 / 予約 / 全体) の InfoBar に出す 1 行。操作した部品のそばに結果を出すため、場所ごとに 1 つ持つ。
/// 文は確かめた範囲だけを言う (設計書 §7-5)。重さは画面に依存しない <see cref="StatusLevel"/> で持ち、
/// InfoBar の種類への写しは画面の側 (<see cref="Views.InfoBarLevel"/>) が行う。UI スレッドから使う。
/// </summary>
public sealed class InfoMessage : ObservableObject
{
    private bool _isOpen;
    private string _text = string.Empty;
    private StatusLevel _level = StatusLevel.Normal;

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

    public StatusLevel Level
    {
        get => _level;
        private set => SetProperty(ref _level, value);
    }

    public void Show(StatusLevel level, string text)
    {
        Level = level;
        Text = text;
        IsOpen = true;
    }

    public void Clear() => IsOpen = false;
}
