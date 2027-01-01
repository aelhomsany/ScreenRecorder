using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace ScreenRecorder;

[Flags]
public enum HotKeyModifiers : uint { None = 0, Alt = 1, Control = 2, Shift = 4, Win = 8 }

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
