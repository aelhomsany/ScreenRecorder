using System.Diagnostics;

namespace ScreenRecorder;

/// <summary>Another app's window, in physical screen pixels.</summary>
public sealed record WindowInfo(nint Handle, PixelRect Bounds, string Title, string App)
{
    /// <summary>"Notepad — notes.txt", or just the app's name.</summary>
    public string Name => Title.Length == 0 || Title == App ? App : $"{App} — {Title}";

    public static WindowInfo? From(nint handle)
    {
        if (!Native.IsWindow(handle)) return null;
        Native.GetWindowThreadProcessId(handle, out var process);
        return new(handle, Native.VisibleFrame(handle), Native.WindowText(handle), AppName(process));
    }

    /// <summary>Everything on screen, front to back: windows, popups and menus, but not our own or the desktop.</summary>
    public static List<WindowInfo> OnScreen()
    {
        var windows = new List<WindowInfo>();
        var displays = MonitorInfo.All();
        foreach (var handle in Visible())
        {
            if (Native.ClassName(handle) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") continue;
            var bounds = Native.VisibleFrame(handle);
            if (bounds.Width < 40 || bounds.Height < 40) continue;
            // Invisible full-screen overlays (click-through) would swallow every hover.
            var style = (long)Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE);
            if ((style & Native.WS_EX_TRANSPARENT) != 0 && displays.Any(display => bounds.Contains(display.Bounds))) continue;
            if (From(handle) is { } window) windows.Add(window);
        }
        return windows;
    }

    /// <summary>Windows worth offering in the menu's list, by name.</summary>
    public static List<WindowInfo> Recordable() => Visible()
        .Where(handle => !Native.IsIconic(handle)
            && Native.GetWindow(handle, 4) == 0 // not a dialog or popup of another window
            && ((long)Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) == 0
            && Native.ClassName(handle) != "Progman")
        .Select(From)
        .OfType<WindowInfo>()
        .Where(window => window.Title.Length > 0 && window.Bounds.Width > 80 && window.Bounds.Height > 80)
        .OrderBy(window => window.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private static List<nint> Visible()
    {
        var handles = new List<nint>();
        Native.EnumWindows((handle, _) =>
        {
            Native.GetWindowThreadProcessId(handle, out var process);
            if (process != Environment.ProcessId && Native.IsWindowVisible(handle) && !Native.IsCloaked(handle)) handles.Add(handle);
            return true;
        }, 0);
        return handles;
    }

    private static readonly Dictionary<string, string> Names = [];

    private static string AppName(uint process)
    {
        var path = Native.ProcessPath(process);
        if (path == null) return "Unknown";
        lock (Names)
        {
            if (Names.TryGetValue(path, out var known)) return known;
            string? name = null;
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
            catch (IOException) { }
            return Names[path] = string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(path) : name;
        }
    }
}
