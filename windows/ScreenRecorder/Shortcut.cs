using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace ScreenRecorder;

/// <summary>What can be done from anywhere with a hotkey.</summary>
public enum HotKeyAction { Record, Area, Pause, Screenshot }

/// <summary>A key with its modifiers. Saved as text, e.g. "Ctrl+Alt+Win+R".</summary>
[JsonConverter(typeof(Converter))]
public sealed record Shortcut(HotKeyModifiers Modifiers, Key Key)
{
    private static readonly (HotKeyModifiers Modifier, string Name)[] Names =
        [(HotKeyModifiers.Control, "Ctrl"), (HotKeyModifiers.Alt, "Alt"), (HotKeyModifiers.Shift, "Shift"), (HotKeyModifiers.Win, "Win")];

    /// <summary>The same letters as on the Mac, with Ctrl+Alt+Win for ⌃⌥⌘.</summary>
    public static Shortcut Default(HotKeyAction action) => new(HotKeyModifiers.Control | HotKeyModifiers.Alt | HotKeyModifiers.Win, action switch
    {
        HotKeyAction.Record => Key.R,
        HotKeyAction.Area => Key.A,
        HotKeyAction.Pause => Key.P,
        _ => Key.S,
    });

    public static string Title(HotKeyAction action) => action switch
    {
        HotKeyAction.Record => "Start or stop recording",
        HotKeyAction.Area => "Record an area",
        HotKeyAction.Pause => "Pause or resume",
        _ => "Screenshot",
    };

    /// <summary>For people: "Ctrl+Alt+Win+R", with what's on the key in the current keyboard layout.</summary>
    public string Label => Join(KeyName);

    /// <summary>Why this can't be a hotkey, or null if it can.</summary>
    public string? Problem =>
        // The area picker and the annotation tools use these, and Tab switches windows.
        Key is Key.Escape or Key.Return or Key.Tab or Key.Back or Key.Delete or Key.Left or Key.Right or Key.Up or Key.Down or Key.None ? "That key can’t be used in a hotkey."
        // A hotkey works in every app, so Ctrl+C or Alt+F would take copying or menus away from all of them.
        : !TypesNothing && System.Numerics.BitOperations.PopCount((uint)Modifiers) < 2 ? "Use at least two of Ctrl, Alt, Shift and Win with that key."
        : Key == Key.F4 && Modifiers == HotKeyModifiers.Alt ? "Alt+F4 closes windows."
        : null;

    /// <summary>Keys that are fine without modifiers.</summary>
    private bool TypesNothing => Key is (>= Key.F1 and <= Key.F24) or Key.Snapshot or Key.Pause or Key.Scroll;

    private string KeyName => Key switch
    {
        Key.Snapshot => "Print Screen",
        Key.Scroll => "Scroll Lock",
        Key.Prior => "Page Up",
        Key.Next => "Page Down",
        >= Key.D0 and <= Key.D9 => $"{Key - Key.D0}",
        >= Key.NumPad0 and <= Key.NumPad9 => $"Num {Key - Key.NumPad0}",
        Key.Add => "Num +",
        Key.Subtract => "Num -",
        Key.Multiply => "Num *",
        Key.Divide => "Num /",
        Key.Decimal => "Num .",
        (>= Key.Oem1 and <= Key.Oem8) or Key.OemPlus or Key.OemComma or Key.OemMinus or Key.OemPeriod or Key.Oem102 => Character ?? Key.ToString(),
        _ => Key.ToString(),
    };

    private string? Character
    {
        get
        {
            var character = (char)(Native.MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(Key), 2) & 0x7FFF); // the high bit marks a dead key
            return character > ' ' ? char.ToUpper(character).ToString() : null;
        }
    }

    private string Join(string key)
    {
        var text = new StringBuilder();
        foreach (var (modifier, name) in Names) if (Modifiers.HasFlag(modifier)) text.Append(name).Append('+');
        return text.Append(key).ToString();
    }

    public override string ToString() => Join(Key.ToString());

    public static Shortcut? Parse(string? text)
    {
        var parts = (text ?? "").Split('+');
        var modifiers = HotKeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var modifier = Names.FirstOrDefault(known => known.Name == part).Modifier;
            if (modifier == HotKeyModifiers.None) return null;
            modifiers |= modifier;
        }
        return Enum.TryParse<Key>(parts[^1], out var key) && new Shortcut(modifiers, key) is { Problem: null } shortcut ? shortcut : null;
    }

    /// <summary>Something unreadable turns that hotkey off, rather than losing all the settings.</summary>
    private sealed class Converter : JsonConverter<Shortcut>
    {
        public override Shortcut? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return Parse(reader.GetString());
            reader.Skip();
            return null;
        }

        public override void Write(Utf8JsonWriter writer, Shortcut value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
