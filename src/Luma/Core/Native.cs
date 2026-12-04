using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Luma.Core;

/// <summary>Win32 helpers for Luma's desktop surfaces. Physical pixels unless noted.</summary>
public static class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_APPWINDOW = 0x00040000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    public static IntPtr Handle(Window window) => new WindowInteropHelper(window).EnsureHandle();

    /// <summary>Applies tool-window/no-activate (and optionally click-through) extended styles.</summary>
    public static void MakeOverlay(Window window, bool clickThrough, bool noActivate = true)
    {
        var hwnd = Handle(window);
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        style |= WS_EX_TOOLWINDOW;
        style &= ~WS_EX_APPWINDOW;
        if (noActivate) style |= WS_EX_NOACTIVATE; else style &= ~WS_EX_NOACTIVATE;
        if (clickThrough) style |= WS_EX_TRANSPARENT | WS_EX_LAYERED; else style &= ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    public static void SetClickThrough(Window window, bool clickThrough)
    {
        var hwnd = Handle(window);
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        style = clickThrough ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, style);
    }

    public static void MoveWindowPx(Window window, int x, int y)
    {
        SetWindowPos(Handle(window), HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static RECT WindowRectPx(Window window)
    {
        GetWindowRect(Handle(window), out var r);
        return r;
    }

    public static System.Windows.Point CursorPx()
    {
        GetCursorPos(out var p);
        return new System.Windows.Point(p.X, p.Y);
    }

    public sealed record MonitorArea(string Device, RECT Bounds, RECT Work, double Scale);

    public static MonitorArea MonitorAt(int x, int y)
    {
        var monitor = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        return Describe(monitor);
    }

    public static MonitorArea MonitorOf(Window window) =>
        Describe(MonitorFromWindow(Handle(window), MONITOR_DEFAULTTONEAREST));

    public static MonitorArea Describe(IntPtr monitor)
    {
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        GetMonitorInfo(monitor, ref info);
        double scale = 1;
        if (GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0) scale = dpi / 96.0;
        return new MonitorArea(info.szDevice, info.rcMonitor, info.rcWork, scale);
    }

    public static IReadOnlyList<MonitorArea> AllMonitors() =>
        System.Windows.Forms.Screen.AllScreens.Select(s =>
        {
            var center = new POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
            return Describe(MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST));
        }).ToList();

    public static MonitorArea MonitorByDevice(string device) =>
        AllMonitors().FirstOrDefault(m => string.Equals(m.Device, device, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when a fullscreen app, game or presentation is in front (QUNS_BUSY/D3D/PRESENTATION).</summary>
    public static bool FullscreenAppActive()
    {
        if (SHQueryUserNotificationState(out var state) != 0) return false;
        return state is 2 or 3 or 4; // QUNS_BUSY, QUNS_RUNNING_D3D_FULL_SCREEN, QUNS_PRESENTATION_MODE
    }

    public static uint WindowProcessId(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid;
    }

    public static void ExcludeFromCapture(Window window)
    {
        try { SetWindowDisplayAffinity(Handle(window), WDA_EXCLUDEFROMCAPTURE); } catch { }
    }
}
