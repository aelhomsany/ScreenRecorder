using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenRecorder;

public enum CaptureMode { Video, Screenshot }
public enum CaptureSource { Display, Window, Area }
public enum BubbleSize { Small = 140, Medium = 200, Large = 280 }

/// <summary>A region of one display, in physical pixels from that display's top-left corner.</summary>
public sealed record AreaSelection(string DeviceName, PixelRect Rect);

/// <summary>Everything that's remembered between launches. Saved to %APPDATA%\ScreenRecorder\settings.json on every change.</summary>
public sealed class Settings : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public CaptureMode Mode { get; set => Set(ref field, value); } = CaptureMode.Video;
    public CaptureSource Source { get; set => Set(ref field, value); } = CaptureSource.Area;
    public bool SystemAudio { get; set => Set(ref field, value); } = true;
    public bool Microphone { get; set => Set(ref field, value); }
    public bool ShowCursor { get; set => Set(ref field, value); } = true;
    public int Fps { get; set => Set(ref field, value == 30 ? 30 : 60); } = 60;
    public bool Countdown { get; set => Set(ref field, value); } = true;
    public bool RevealWhenDone { get; set => Set(ref field, value); } = true;
    public VideoQuality Quality { get; set => Set(ref field, value); } = VideoQuality.Balanced;

    /// <summary>
    /// H.264 instead of HEVC. On by default, unlike on the Mac: many Windows PCs can't play HEVC
    /// until an extension is bought from the Microsoft Store.
    /// </summary>
    public bool CompatibleFormat { get; set => Set(ref field, value); } = true;

    /// <summary>Open the area picker with the last area already selected (otherwise it starts empty).</summary>
    public bool ReuseLastArea { get; set => Set(ref field, value); } = true;
    /// <summary>Highlight parts of windows (sidebars, toolbars…) in the area picker.</summary>
    public bool DetectElements { get; set => Set(ref field, value); } = true;
    public AreaSelection? Area { get; set => Set(ref field, value); }

    // Screenshots: saved to a file, copied to the clipboard, or both (never neither).
    public bool SaveScreenshot
    {
        get;
        set { Set(ref field, value); if (!value && !CopyScreenshot) CopyScreenshot = true; }
    } = true;

    public bool CopyScreenshot
    {
        get;
        set { Set(ref field, value); if (!value && !SaveScreenshot) SaveScreenshot = true; }
    } = true;

    /// <summary>Seconds to wait before capturing, so menus and hover states can be set up.</summary>
    public int ScreenshotDelay { get; set => Set(ref field, value is 3 or 5 or 10 ? value : 0); }
    /// <summary>Open the annotation tools on the screenshot, right where it was taken, before saving it.</summary>
    public bool AnnotateAfterCapture { get; set => Set(ref field, value); } = true;
    /// <summary>Where screenshots are saved; null means Pictures\ScreenRecorder.</summary>
    public string? ScreenshotFolder { get; set => Set(ref field, value); }

    public string? CameraId { get; set => Set(ref field, value); }
    public BubbleSize BubbleSize { get; set => Set(ref field, value); } = BubbleSize.Medium;
    public int? BubbleX { get; set => Set(ref field, value); }
    public int? BubbleY { get; set => Set(ref field, value); }

    /// <summary>Keep a small bar with the capture buttons on top of other windows.</summary>
    public bool FloatingBar { get; set => Set(ref field, value); } = true;
    /// <summary>The middle of the bar, once it's been moved.</summary>
    public int? BarX { get; set => Set(ref field, value); }
    public int? BarY { get; set => Set(ref field, value); }

    // Hotkeys; null means it's turned off.
    public Shortcut? RecordHotKey { get; set => Set(ref field, value); } = Shortcut.Default(HotKeyAction.Record);
    public Shortcut? AreaHotKey { get; set => Set(ref field, value); } = Shortcut.Default(HotKeyAction.Area);
    public Shortcut? PauseHotKey { get; set => Set(ref field, value); } = Shortcut.Default(HotKeyAction.Pause);
    public Shortcut? ScreenshotHotKey { get; set => Set(ref field, value); } = Shortcut.Default(HotKeyAction.Screenshot);

    public Shortcut? HotKey(HotKeyAction action) => action switch
    {
        HotKeyAction.Record => RecordHotKey,
        HotKeyAction.Area => AreaHotKey,
        HotKeyAction.Pause => PauseHotKey,
        _ => ScreenshotHotKey,
    };

    public void SetHotKey(HotKeyAction action, Shortcut? shortcut)
    {
        switch (action)
        {
            case HotKeyAction.Record: RecordHotKey = shortcut; break;
            case HotKeyAction.Area: AreaHotKey = shortcut; break;
            case HotKeyAction.Pause: PauseHotKey = shortcut; break;
            default: ScreenshotHotKey = shortcut; break;
        }
    }

    public static bool IsHotKey(string? property) => property is nameof(RecordHotKey) or nameof(AreaHotKey) or nameof(PauseHotKey) or nameof(ScreenshotHotKey);

    /// <summary>For the end of a tooltip: " (Ctrl+Alt+Win+R)", or nothing when the hotkey is off.</summary>
    public string HotKeyHint(HotKeyAction action) => HotKey(action) is { } shortcut ? $" ({shortcut.Label})" : "";

    /// <summary>"Open at sign-in" is turned on once, the first time the installed app runs; after that it's the user's choice.</summary>
    public bool LoginItemDefaultApplied { get; set => Set(ref field, value); }

    // MARK: Loading and saving

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private string? path;

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenRecorder", "settings.json");

    public static Settings Load(string path)
    {
        Settings? settings = null;
        try
        {
            if (File.Exists(path)) settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings couldn't be read, using the defaults", error);
        }
        settings ??= new Settings();
        settings.path = path; // from here on, changes are saved
        return settings;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
        Save();
    }

    private void Save()
    {
        if (path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, Options));
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings couldn't be saved", error);
        }
    }
}
