using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using TNDBackup.Headless;

namespace TNDBackup.App.Services;

/// <summary>
/// ウインドウの最小サイズを決める (TND Shuttle の WindowSizeLimits と同じ)。Windows App SDK の AppWindow は
/// 最小サイズを DPI に合わせて持たないので、ウインドウ プロシージャを差し替えて WM_GETMINMAXINFO に答える。
/// 指定は論理ピクセルで、実際の制限はそのウインドウの DPI に合わせて拡大し、今のモニターの作業領域を上限にする
/// (高 DPI の小さい画面で、最小の大きさのせいで下が画面の外に出ないため)。DPI が変わったとき (WM_DPICHANGED) は、
/// Windows が勧める矩形を、その矩形のモニターの作業領域に収めて書き換えてから既定の処理に渡す (自前の SetWindowPos はしない)。
/// </summary>
internal static class WindowSizeLimits
{
    private const uint WmGetMinMaxInfo = 0x0024;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmDpiChanged = 0x02E0;
    private const uint MonitorDefaultToNearest = 0x00000002;

    // 差し替えた手続きは GC に回収されると呼び出し時に落ちるので、静的に握っておく。
    private static readonly SubclassProc Proc = OnMessage;

    private static readonly ConcurrentDictionary<IntPtr, (int Width, int Height)> Limits = new();

    /// <summary>WM_DPICHANGED の処理の途中 (既定の処理の中から入れ子で来た DPI 変更は、矩形を書き換えずにそのまま渡す)。</summary>
    [ThreadStatic]
    private static bool _inDpiChange;

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr data);

    /// <summary>最小サイズ (論理ピクセル) を適用する。同じウインドウに繰り返し呼んでもよい。</summary>
    public static void SetMinimumSize(IntPtr hWnd, int logicalWidth, int logicalHeight)
    {
        if (hWnd == IntPtr.Zero)
        {
            return;
        }

        var isFirst = !Limits.ContainsKey(hWnd);
        Limits[hWnd] = (logicalWidth, logicalHeight);
        if (isFirst)
        {
            SetWindowSubclass(hWnd, Proc, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>論理ピクセルをそのウインドウの物理ピクセルに直す。</summary>
    public static int Scale(IntPtr hWnd, int logical) =>
        (int)Math.Round(logical * ScaleFactor(hWnd), MidpointRounding.AwayFromZero);

    /// <summary>そのウインドウの拡大率 (96 dpi = 1.0)。</summary>
    public static double ScaleFactor(IntPtr hWnd)
    {
        var dpi = hWnd == IntPtr.Zero ? 96u : GetDpiForWindow(hWnd);
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    private static IntPtr OnMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr data)
    {
        switch (message)
        {
            case WmGetMinMaxInfo when Limits.TryGetValue(hWnd, out var limit) && lParam != IntPtr.Zero:
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                var work = WindowWorkArea(hWnd);
                var (minWidth, minHeight) = StatusPageRules.FitWindowSize(limit.Width, limit.Height, ScaleFactor(hWnd),
                    work?.Width ?? 0, work?.Height ?? 0);
                info.MinTrackSize.X = minWidth;
                info.MinTrackSize.Y = minHeight;
                Marshal.StructureToPtr(info, lParam, false);
                return IntPtr.Zero;

            case WmDpiChanged when lParam != IntPtr.Zero && !_inDpiChange:
                // Windows が勧める矩形 (lParam の RECT) を、その矩形がいちばん重なるモニターの作業領域に収めて書き戻し、
                // 既定の処理 (WinUI がこの矩形で窓を動かす) に 1 回だけ渡す。以前は既定の処理の後に自前で SetWindowPos を
                // 出していたため、MonitorFromWindow が 1.5 倍に広がった窓の重なりで別の DPI のモニターを選び、窓を位置ごと
                // そちらへ引き込んでいた (受け入れ 6-3)。既定の処理の中から入れ子で来た DPI 変更は書き換えずにそのまま渡す。
                _inDpiChange = true;
                try
                {
                    var suggested = Marshal.PtrToStructure<Rect>(lParam);
                    if (FitRectIntoWorkArea(suggested) is { } fitted)
                    {
                        Marshal.StructureToPtr(fitted, lParam, false);
                    }

                    return DefSubclassProc(hWnd, message, wParam, lParam);
                }
                finally
                {
                    _inDpiChange = false;
                }

            case WmNcDestroy:
                Limits.TryRemove(hWnd, out _);
                RemoveWindowSubclass(hWnd, Proc, IntPtr.Zero);
                break;
        }

        return DefSubclassProc(hWnd, message, wParam, lParam);
    }

    /// <summary>
    /// 矩形 (物理ピクセル) を、その矩形がいちばん重なるモニター (MonitorFromRect) の作業領域に収める: 幅と高さは作業領域で頭打ち、
    /// 位置は作業領域の中へ寄せる。既に収まっている・作業領域が分からないときは null (書き換えない)。
    /// </summary>
    private static Rect? FitRectIntoWorkArea(Rect rect)
    {
        if (MonitorWorkArea(MonitorFromRect(ref rect, MonitorDefaultToNearest)) is not { } work)
        {
            return null;
        }

        var width = Math.Min(rect.Right - rect.Left, work.Width);
        var height = Math.Min(rect.Bottom - rect.Top, work.Height);
        var x = Math.Clamp(rect.Left, work.X, work.X + work.Width - width);
        var y = Math.Clamp(rect.Top, work.Y, work.Y + work.Height - height);
        if (width == rect.Right - rect.Left && height == rect.Bottom - rect.Top && x == rect.Left && y == rect.Top)
        {
            return null;
        }

        return new Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    /// <summary>ウインドウがいちばん重なっているモニターの作業領域 (物理ピクセル)。分からなければ null。</summary>
    private static (int X, int Y, int Width, int Height)? WindowWorkArea(IntPtr hWnd)
        => MonitorWorkArea(MonitorFromWindow(hWnd, MonitorDefaultToNearest));

    /// <summary>モニターの作業領域 (物理ピクセル)。分からなければ null。</summary>
    private static (int X, int Y, int Width, int Height)? MonitorWorkArea(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            return null;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        var w = info.Work;
        return (w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaxSize;
        public Point MaxPosition;
        public Point MinTrackSize;
        public Point MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc callback, IntPtr id, IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc callback, IntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
