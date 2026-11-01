using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace TNDBackup.App.Services;

/// <summary>
/// アプリ全体の配色 (システム追従 / ライト / ダーク)。正は settings.json の <c>theme</c>
/// (<c>system</c> / <c>light</c> / <c>dark</c>)。取り付けたルート要素の <see cref="FrameworkElement.RequestedTheme"/> に写す。
/// <para>
/// ContentDialog や Flyout はルート要素の子ではなく <see cref="XamlRoot"/> のポップアップ層に乗るため、
/// ルートの設定が届かない。ポップアップを作る側は <see cref="Theme"/> を自分で設定すること。
/// </para>
/// <para>切り替えは設定画面から <see cref="Apply"/> で行う (保存は SettingsViewModel)。</para>
/// </summary>
public sealed class ThemeService
{
    public const string SystemValue = "system";
    public const string LightValue = "light";
    public const string DarkValue = "dark";

    private FrameworkElement? _root;

    public ThemeService(string? value)
    {
        Value = Normalize(value);
    }

    /// <summary>設定値 ("system" / "light" / "dark")。未知の値は "system"。</summary>
    public string Value { get; private set; }

    /// <summary>設定値に対応する WinUI のテーマ。"system" は <see cref="ElementTheme.Default"/> (OS の設定に追従)。</summary>
    public ElementTheme Theme => Value switch
    {
        LightValue => ElementTheme.Light,
        DarkValue => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    /// <summary>配色を反映するルート要素 (ウインドウの内容) を登録し、現在の値をその場で適用する。</summary>
    public void Attach(FrameworkElement root)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _root.RequestedTheme = Theme;
    }

    /// <summary>
    /// 設定画面で選ばれた配色に切り替える (UI スレッドで呼ぶ)。保存は呼び出し側 (SettingsViewModel) が先に済ませる。
    /// 未知の値は "system"。
    /// </summary>
    public void Apply(string? value)
    {
        Value = Normalize(value);
        if (_root is not null)
        {
            _root.RequestedTheme = Theme;
        }
    }

    private static string Normalize(string? raw) => raw switch
    {
        LightValue => LightValue,
        DarkValue => DarkValue,
        _ => SystemValue,
    };

    /// <summary>
    /// キャプション ボタン (最小化 / 最大化 / 閉じる) の色を、実際に効いている配色で塗る (TND Shuttle と同じ値)。
    /// 拡張タイトルバーではボタンの色は AppWindow.TitleBar 側の既定 (アプリ / システムのテーマ) に従うため、
    /// 設定で「ライト」を選ぶと中身だけがライトになり、白いボタンが背景に溶けて見えなくなる。
    /// 背景は必ず透明にする (Mica を透かすため)。閉じかけで TitleBar が無ければ何もしない。
    /// </summary>
    public static void ApplyCaptionButtonColors(AppWindow? appWindow, ElementTheme actual)
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var bar = appWindow?.TitleBar;
        if (bar is null)
        {
            return;
        }

        var palette = PaletteFor(actual);

        bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = palette.Foreground;
        bar.ButtonInactiveForegroundColor = palette.InactiveForeground;
        bar.ButtonHoverBackgroundColor = palette.HoverBackground;
        bar.ButtonHoverForegroundColor = palette.Foreground;
        bar.ButtonPressedBackgroundColor = palette.PressedBackground;
        bar.ButtonPressedForegroundColor = palette.Foreground;
    }

    /// <summary>
    /// 配色ごとのキャプション ボタンの色。<see cref="ElementTheme.Default"/> は来ない想定
    /// (<see cref="FrameworkElement.ActualTheme"/> は必ずどちらかに解決される) だがライト扱いにする。
    /// </summary>
    private static CaptionButtonPalette PaletteFor(ElementTheme actual) => actual == ElementTheme.Dark
        ? new CaptionButtonPalette(
            Foreground: Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF),
            InactiveForeground: Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A),
            HoverBackground: Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF),
            PressedBackground: Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF))
        : new CaptionButtonPalette(
            Foreground: Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A),
            InactiveForeground: Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A),
            HoverBackground: Color.FromArgb(0x0F, 0x00, 0x00, 0x00),
            PressedBackground: Color.FromArgb(0x1A, 0x00, 0x00, 0x00));

    /// <summary>ホバー / 押下の前景は通常時と同じ (形が消えないよう、変えるのは背景の薄い被せだけ)。</summary>
    private readonly record struct CaptionButtonPalette(
        Color Foreground,
        Color InactiveForeground,
        Color HoverBackground,
        Color PressedBackground);
}
