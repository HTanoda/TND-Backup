using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace TNDBackup.App.Services;

/// <summary>
/// ウインドウの最小サイズを決める (TND Shuttle の WindowSizeLimits と同じ)。Windows App SDK の AppWindow は
/// 最小サイズを DPI に合わせて持たないので、ウインドウ プロシージャを差し替えて WM_GETMINMAXINFO に答える。
/// 指定は論理ピクセルで、実際の制限はそのウインドウの DPI に合わせて拡大する。
/// </summary>
internal static class WindowSizeLimits
{
    private const uint WmGetMinMaxInfo = 0x0024;
    private const uint WmNcDestroy = 0x0082;

    // 差し替えた手続きは GC に回収されると呼び出し時に落ちるので、静的に握っておく。
    private static readonly SubclassProc Proc = OnMessage;

    private static readonly ConcurrentDictionary<IntPtr, (int Width, int Height)> Limits = new();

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
                var scale = ScaleFactor(hWnd);
                info.MinTrackSize.X = (int)Math.Round(limit.Width * scale, MidpointRounding.AwayFromZero);
                info.MinTrackSize.Y = (int)Math.Round(limit.Height * scale, MidpointRounding.AwayFromZero);
                Marshal.StructureToPtr(info, lParam, false);
                return IntPtr.Zero;

            case WmNcDestroy:
                Limits.TryRemove(hWnd, out _);
                RemoveWindowSubclass(hWnd, Proc, IntPtr.Zero);
                break;
        }

        return DefSubclassProc(hWnd, message, wParam, lParam);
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

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc callback, IntPtr id, IntPtr data);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc callback, IntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);
}
