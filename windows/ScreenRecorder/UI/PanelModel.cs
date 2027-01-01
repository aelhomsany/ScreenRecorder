using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ScreenRecorder.Recording;

namespace ScreenRecorder.UI;

/// <summary>What the panel shows: the recorder's state and the settings, put into words.</summary>
public sealed class PanelModel : INotifyPropertyChanged
{
    public sealed record Option(string Title, object Value);

    public static Option[] Delays { get; } = [new("None", 0), new("3 seconds", 3), new("5 seconds", 5), new("10 seconds", 10)];
    public static Option[] FrameRates { get; } = [new("30 fps", 30), new("60 fps", 60)];
    public static Option[] Qualities { get; } = Enum.GetValues<VideoQuality>().Select(quality => new Option(quality.ToString(), quality)).ToArray();

    public event PropertyChangedEventHandler? PropertyChanged;

    public Recorder Recorder { get; }
    public Settings Settings => Recorder.Settings;
    public LoginItem LoginItem { get; }

    public PanelModel(Recorder recorder, LoginItem loginItem, Action hide, Action show, Action quit)
    {
        (Recorder, LoginItem) = (recorder, loginItem);
        recorder.PropertyChanged += (_, _) => Changed();
        recorder.Settings.PropertyChanged += (_, _) => Changed();

        StartCommand = new ActionCommand(() => _ = IsScreenshot ? recorder.TakeScreenshot() : recorder.Start());
        PauseCommand = new ActionCommand(() => _ = recorder.TogglePause());
        StopCommand = new ActionCommand(() => _ = recorder.Stop());
        CancelCommand = new ActionCommand(() => _ = recorder.CancelCountdown());
        RefreshCommand = new ActionCommand(() => _ = recorder.RefreshSources());
        ChooseFolderCommand = new ActionCommand(() => { hide(); recorder.ChooseScreenshotFolder(); show(); });
        ResetFolderCommand = new ActionCommand(() => Settings.ScreenshotFolder = null);
        ErrorSettingsCommand = new ActionCommand(() => { if (recorder.ErrorSettings != null) Files.Open(recorder.ErrorSettings); });
        OpenCommand = new ActionCommand(() => { if (LastCapture != null) Files.Open(LastCapture); });
        RevealCommand = new ActionCommand(() => { if (LastCapture != null) Files.Reveal(LastCapture); });
        LoginSettingsCommand = new ActionCommand(LoginItem.OpenSettings);
        OpenFolderCommand = new ActionCommand(() => Files.OpenFolder(IsScreenshot ? recorder.ScreenshotFolder : Files.RecordingsFolder));
        QuitCommand = new ActionCommand(quit);
    }

    public ICommand StartCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ChooseFolderCommand { get; }
    public ICommand ResetFolderCommand { get; }
    public ICommand ErrorSettingsCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand LoginSettingsCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand QuitCommand { get; }

    /// <summary>Almost everything here depends on several things at once, so it's all read again.</summary>
    private void Changed() => PropertyChanged?.Invoke(this, new(""));

    public void Refresh()
    {
        LoginItem.Refresh();
        Changed();
        _ = Recorder.RefreshSources();
    }

    public bool IsScreenshot => Settings.Mode == CaptureMode.Screenshot;
    public bool IsVideo => !IsScreenshot;
    public bool IsPaused => Recorder.State == RecorderState.Paused;
    public bool IsRecording => Recorder.State is RecorderState.Recording or RecorderState.Paused;
    public bool IsCountingDown => Recorder.State == RecorderState.CountingDown;
    public bool ShowsSettings => !IsRecording && !IsCountingDown;

    public Brush Tint => IsScreenshot ? Theme.BlueBrush : Theme.GreenBrush;
    public string Shortcuts => IsScreenshot ? "Ctrl+Alt+Win+S" : "Ctrl+Alt+Win+R";
    public IconKind PauseIcon => IsPaused ? IconKind.Play : IconKind.Pause;
    public string PauseTitle => IsPaused ? "Resume" : "Pause";
    public string CountdownText => $"{(IsScreenshot ? "Capturing" : "Recording")} in {Recorder.CountdownValue}…";

    // MARK: The big button

    private bool NeedsWindow => Settings.Source == CaptureSource.Window && SelectedWindow == null;
    public bool CanStart => !Recorder.IsBusy && !NeedsWindow;

    public string ActionTitle =>
        Recorder.IsBusy ? (IsScreenshot ? "Capturing…" : Recorder.State == RecorderState.Stopping ? "Saving…" : "Starting…")
        : NeedsWindow ? "Choose a Window First"
        : Settings.Source == CaptureSource.Area ? "Select Area…"
        : IsScreenshot ? "Take Screenshot" : "Start Recording";

    public string ActionSubtitle =>
        Recorder.IsBusy ? ""
        : NeedsWindow ? "Pick one from the list below"
        : (Settings.Source, IsScreenshot) switch
        {
            (CaptureSource.Area, false) => "Pick a window or area, then record",
            (CaptureSource.Area, true) => "Click a window or drag an area",
            (CaptureSource.Display, false) => Settings.Countdown ? "Whole screen, after a 3 s countdown" : "Records the whole screen",
            (CaptureSource.Display, true) => "Captures the whole screen",
            (_, false) => "Records the selected window",
            (_, true) => "Captures the selected window",
        };

    public IconKind ActionIcon =>
        NeedsWindow ? IconKind.Window
        : Settings.Source == CaptureSource.Area ? IconKind.Area
        : IsScreenshot ? IconKind.Camera : IconKind.Record;

    // MARK: Sources. A list clears its selection while it's being refilled; those nulls are ignored.

    public IReadOnlyList<MonitorInfo> Displays => Recorder.Displays;
    public bool ShowsDisplays => Settings.Source == CaptureSource.Display && Displays.Count > 1;
    public MonitorInfo? SelectedDisplay
    {
        get => Displays.FirstOrDefault(display => display.DeviceName == Recorder.SelectedDisplay) ?? Displays.FirstOrDefault(display => display.IsPrimary);
        set { if (value != null) Recorder.SelectedDisplay = value.DeviceName; }
    }

    public IReadOnlyList<WindowInfo> Windows => Recorder.Windows;
    public WindowInfo? SelectedWindow
    {
        get => Windows.FirstOrDefault(window => window.Handle == Recorder.SelectedWindow);
        set { if (value != null) Recorder.SelectedWindow = value.Handle; }
    }

    public IReadOnlyList<CameraInfo> Cameras => Recorder.Cameras;
    public bool HasCameraChoice => Cameras.Count > 1;
    public CameraInfo? SelectedCamera
    {
        get => Cameras.FirstOrDefault(camera => camera.Id == Recorder.ActiveCamera);
        set { if (value != null) Settings.CameraId = value.Id; }
    }

    public bool HasArea => Settings.Area != null;
    public string AreaSize => Settings.Area is { } area ? $"{area.Rect.Width} × {area.Rect.Height}" : "";
    public string AreaHint =>
        IsScreenshot ? "Click a window, popup or part of a window to capture it, or drag any area."
        : Settings.ReuseLastArea && HasArea ? "Adjust it, or click a window to pick that instead."
        : "Click a window or popup to pick it, or drag any area.";

    public string? SizeEstimate => Recorder.EstimatedMegabytesPerMinute is { } megabytes
        ? $"Up to about {megabytes} MB per minute, less when the screen is still." : null;

    // MARK: Files

    public string Folder => Recorder.ScreenshotFolder;
    public string FolderName => Recorder.ScreenshotFolderName;
    public string FolderButton => IsScreenshot ? "Screenshots Folder" : "Recordings Folder";
    public string? LastCapture => Recorder.State != RecorderState.Idle ? null : IsScreenshot ? Recorder.LastScreenshot : Recorder.LastRecording;
    public string? LastName => Path.GetFileName(LastCapture);
    public IconKind LastIcon => IsScreenshot ? IconKind.Photo : IconKind.Film;

    // MARK: The rest

    public bool OpensAtSignIn
    {
        get => LoginItem.IsEnabled;
        set { LoginItem.SetEnabled(value); Changed(); }
    }

    public string? LoginNote =>
        LoginItem.NeedsApproval ? null
        : LoginItem.ErrorMessage ?? (LoginItem.IsInstalled ? null : "This opens the app from where it is now. Put it where it can stay first.");

    public string? HotKeyNote => Recorder.MissingHotKeys.Count == 0 ? null
        : $"{string.Join(", ", Recorder.MissingHotKeys)} {(Recorder.MissingHotKeys.Count == 1 ? "is" : "are")} already used by another app.";
}

/// <summary>A big radio button with an icon.</summary>
public sealed class IconTile : RadioButton
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(IconKind), typeof(IconTile));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(IconTile));
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(IconTile));
    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Brush), typeof(IconTile));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(IconTile));
    public IconKind Kind { get => (IconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public Brush Tint { get => (Brush)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
}

/// <summary>Whether a value is the parameter: for radio buttons, and for showing what belongs to a choice.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type target, object? parameter, CultureInfo culture) =>
        target == typeof(Visibility) ? Equals(value, parameter) ? Visibility.Visible : Visibility.Collapsed : Equals(value, parameter);

    public object? ConvertBack(object? value, Type target, object? parameter, CultureInfo culture) => value is true ? parameter : Binding.DoNothing;
}

/// <summary>Visible for true and for anything that isn't empty; the other way round with the parameter "not".</summary>
public sealed class ShownConverter : IValueConverter
{
    public object Convert(object? value, Type target, object? parameter, CultureInfo culture) =>
        (value is not (null or false or "")) != (parameter is "not") ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type target, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
