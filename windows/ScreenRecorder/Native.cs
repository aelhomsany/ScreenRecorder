using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace ScreenRecorder;

/// <summary>A rectangle in physical pixels. Everything that isn't drawing UI uses these.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int MidX => X + Width / 2;
    public int MidY => Y + Height / 2;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

    public PixelRect Offset(int dx, int dy) => new(X + dx, Y + dy, Width, Height);

    public PixelRect Inflate(int by) => new(X - by, Y - by, Width + by * 2, Height + by * 2);

    public PixelRect Intersect(PixelRect other) =>
        FromEdges(Math.Max(X, other.X), Math.Max(Y, other.Y), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    public bool Contains(PixelRect other) =>
        other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>A connected display.</summary>
public sealed record MonitorInfo(nint Handle, string DeviceName, PixelRect Bounds, PixelRect WorkArea, double Scale, bool IsPrimary)
{
    /// <summary>What the menu shows, e.g. "Display 1 (2560 × 1440, main)".</summary>
    public string Title
    {
        get
        {
            var number = new string(DeviceName.Where(char.IsDigit).ToArray());
            return $"Display {number} ({Bounds.Width} × {Bounds.Height}{(IsPrimary ? ", main" : "")})";
        }
    }

    public static List<MonitorInfo> All()
    {
        var monitors = new List<MonitorInfo>();
        Native.EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(handle, ref info))
            {
                var scale = Native.GetDpiForMonitor(handle, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
                monitors.Add(new(handle, info.szDevice, info.rcMonitor.ToPixels(), info.rcWork.ToPixels(), scale, (info.dwFlags & 1) != 0));
            }
            return true;
        }, 0);
        return monitors;
    }

    public static MonitorInfo Primary()
    {
        var all = All();
        return all.Find(m => m.IsPrimary) ?? all.FirstOrDefault() ?? throw new InvalidOperationException("No display is available.");
    }

    public static MonitorInfo? Named(string? deviceName) => All().Find(m => m.DeviceName == deviceName);

    /// <summary>The display a rectangle is (mostly) on.</summary>
    public static MonitorInfo At(PixelRect rect)
    {
        var native = new Native.RECT { Left = rect.X, Top = rect.Y, Right = rect.Right, Bottom = rect.Bottom };
        var handle = Native.MonitorFromRect(ref native, 2);
        return All().Find(m => m.Handle == handle) ?? Primary();
    }

    public static MonitorInfo UnderCursor()
    {
        Native.GetCursorPos(out var point);
        return At(new(point.X, point.Y, 1, 1));
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixels() => PixelRect.FromEdges(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    public delegate bool MonitorEnumProc(nint monitor, nint hdc, nint rect, nint data);
    public delegate bool EnumWindowsProc(nint hwnd, nint data);

    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorEnumProc callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(nint monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll")] public static extern nint MonitorFromRect(ref RECT rect, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, nint data);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint MapVirtualKey(uint code, uint kind);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(nint icon);

    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(nint hwnd, ref DWM_BLURBEHIND blur);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_BLURBEHIND
    {
        public uint Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Enable;
        public nint Region;
        [MarshalAs(UnmanagedType.Bool)] public bool TransitionOnMaximized;
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder name, ref int size);

    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint milliseconds);

    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    private const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;

    public static string WindowText(nint hwnd)
    {
        var text = new StringBuilder(512);
        GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    public static string ClassName(nint hwnd)
    {
        var text = new StringBuilder(256);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>The window as you see it, without the invisible resize borders around it.</summary>
    public static PixelRect VisibleFrame(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out RECT frame, Marshal.SizeOf<RECT>()) == 0) return frame.ToPixels();
        return GetWindowRect(hwnd, out frame) ? frame.ToPixels() : default;
    }

    /// <summary>Cloaked windows count as visible but aren't drawn: other virtual desktops, suspended Store apps.</summary>
    public static bool IsCloaked(nint hwnd) => DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    public static string? ProcessPath(uint processId)
    {
        var process = OpenProcess(0x1000, false, processId);
        if (process == 0) return null;
        try
        {
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally { CloseHandle(process); }
    }

    public static nint Handle(Window window) => new WindowInteropHelper(window).EnsureHandle();

    public static void AddExStyle(nint hwnd, long style) =>
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)(GetWindowLongPtr(hwnd, GWL_EXSTYLE) | style));

    /// <summary>Keeps one of our own windows out of (or puts it back into) recordings and screenshots.</summary>
    public static bool SetExcludedFromCapture(nint hwnd, bool excluded) =>
        SetWindowDisplayAffinity(hwnd, excluded ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);

    /// <summary>Makes the see-through parts of a window without AllowsTransparency really see-through.</summary>
    public static void BlendWithDesktop(Window window)
    {
        var hwnd = Handle(window);
        HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = System.Windows.Media.Colors.Transparent;
        // Blurring an empty region turns on the alpha channel without blurring anything.
        var region = CreateRectRgn(0, 0, -1, -1);
        var blur = new DWM_BLURBEHIND { Flags = 1 | 2 /* DWM_BB_ENABLE | DWM_BB_BLURREGION */, Enable = true, Region = region };
        var result = DwmEnableBlurBehindWindow(hwnd, ref blur);
        if (result < 0) Log.Info($"{window.GetType().Name} can't be see-through: 0x{result:X8}");
        DeleteObject(region);
    }

    /// <summary>
    /// Puts a window exactly at `rect`. It's done twice because moving to a display with a different
    /// scale makes WPF resize the window to keep its size in DIPs.
    /// </summary>
    public static void Place(Window window, PixelRect rect)
    {
        var hwnd = Handle(window);
        for (var i = 0; i < 2; i++) SetWindowPos(hwnd, 0, rect.X, rect.Y, rect.Width, rect.Height, SWP_NOACTIVATE | 0x4);
    }

    public static void MoveTo(Window window, int x, int y)
    {
        var hwnd = Handle(window);
        for (var i = 0; i < 2; i++) SetWindowPos(hwnd, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | 0x4);
    }

    /// <summary>Back above other always-on-top windows.</summary>
    public static void BringToTop(Window window) =>
        SetWindowPos(Handle(window), -1, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
}
