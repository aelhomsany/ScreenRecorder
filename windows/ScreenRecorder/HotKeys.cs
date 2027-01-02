using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ScreenRecorder;

[Flags]
public enum HotKeyModifiers : uint { None = 0, Alt = 1, Control = 2, Shift = 4, Win = 8 }

/// <summary>In Windows 11, Print Screen opens the Snipping Tool, even when an app has registered it.</summary>
public static class PrintScreenKey
{
    private const string SettingKey = @"Control Panel\Keyboard";
    private const string SettingName = "PrintScreenKeyForSnippingEnabled";

    public static bool OpensSnippingTool
    {
        get
        {
            try
            {
                using var keyboard = Registry.CurrentUser.OpenSubKey(SettingKey);
                // On unless it was turned off, since Windows 11 22H2. Windows 10 has it too, off unless it was turned on.
                return keyboard?.GetValue(SettingName) is int value ? value != 0 : Environment.OSVersion.Version.Build >= 22621;
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
    }

    public static void OpenSettings() => Files.Open("ms-settings:easeofaccess-keyboard");
}

/// <summary>System-wide hotkeys (RegisterHotKey), delivered on the UI thread.</summary>
public sealed class HotKeys : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private readonly HwndSource source;
    private readonly Dictionary<int, Action> actions = [];
    private int nextId = 1;

    public HotKeys()
    {
        // A message-only window: never shown, just receives WM_HOTKEY.
        source = new HwndSource(new HwndSourceParameters("ScreenRecorder.HotKeys") { ParentWindow = -3, WindowStyle = 0 });
        source.AddHook(OnMessage);
    }

    /// <summary>Returns null if another app already owns the combination. Dispose the result to release it.</summary>
    public IDisposable? Register(HotKeyModifiers modifiers, Key key, Action action, bool repeats = false)
    {
        var id = nextId++;
        var flags = (uint)modifiers | (repeats ? 0u : 0x4000u); // MOD_NOREPEAT
        if (!Native.RegisterHotKey(source.Handle, id, flags, (uint)KeyInterop.VirtualKeyFromKey(key)))
        {
            Log.Info($"Hotkey {modifiers}+{key} is taken (error {Marshal.GetLastWin32Error()})");
            return null;
        }
        actions[id] = action;
        return new Registration(this, id);
    }

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WM_HOTKEY || !actions.TryGetValue((int)wParam, out var action)) return 0;
        handled = true;
        action();
        return 0;
    }

    public void Dispose()
    {
        foreach (var id in actions.Keys) Native.UnregisterHotKey(source.Handle, id);
        actions.Clear();
        source.Dispose();
    }

    private sealed class Registration(HotKeys owner, int id) : IDisposable
    {
        public void Dispose()
        {
            if (owner.actions.Remove(id)) Native.UnregisterHotKey(owner.source.Handle, id);
        }
    }
}
