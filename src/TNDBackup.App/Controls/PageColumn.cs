using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TNDBackup.App.Controls;

/// <summary>
/// 画面の内容の列。ScrollViewer の直下に置き、MaxWidth で幅を抑えて中央に寄せる縦の StackPanel
/// (状態・設定・初回の案内の 3 画面で使う)。違いは 1 つだけで、求める幅 (DesiredSize) を
/// 中身の最も広い行ではなく、与えられた幅いっぱいとして返す。
/// <para>
/// 理由: ScrollViewer は中身の求める幅を広がり (ExtentWidth) とし、表示域より狭い中身をその広がりで
/// 中央に寄せる。並べ終えた幅 (MaxWidth の 880) では寄せない。中身が短い文字列ばかりだと、求める幅
/// (例: 613.6) で寄せた位置から 880 の列が描かれ、列は (880 - 求める幅) / 2 だけ右へずれて右端が
/// 窓の外へ切れた (1.0.0 の状態の画面。表示域の幅や DPI を変えてもずれの量は変わらない)。
/// 求める幅を与えられた幅 (= min(表示域, MaxWidth)) にそろえると、広がりと並べ終えた幅が一致し、
/// 正しく (表示域 - 880) / 2 に寄る。
/// </para>
/// </summary>
public sealed partial class PageColumn : StackPanel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        return double.IsInfinity(availableSize.Width)
            ? size
            : new Size(System.Math.Max(size.Width, availableSize.Width), size.Height);
    }
}
