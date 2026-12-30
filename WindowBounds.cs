using System.Runtime.InteropServices;

namespace DesktopLayoutAssistant;

internal static class WindowBounds
{
    // WM_GETMINMAXINFO uses physical pixels, including with mixed-DPI displays.
    public static nint Hook(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != 0x24 || l == 0) return 0;
        var m = new Info { Size = Marshal.SizeOf<Info>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref m)) return 0;
        var limits = Marshal.PtrToStructure<Limits>(l);
        limits.MaxX = m.Work.Left - m.Bounds.Left;
        limits.MaxY = m.Work.Top - m.Bounds.Top;
        limits.MaxWidth = m.Work.Right - m.Work.Left;
        limits.MaxHeight = m.Work.Bottom - m.Work.Top;
        Marshal.StructureToPtr(limits, l, false);
        handled = true;
        return 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public int Size; public Rect Bounds, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits { public int X, Y, MaxWidth, MaxHeight, MaxX, MaxY, MinW, MinH, LimitW, LimitH; }
    [DllImport("user32")] private static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref Info info);
}
