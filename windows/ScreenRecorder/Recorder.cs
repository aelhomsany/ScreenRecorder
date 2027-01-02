using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenRecorder.Recording;
using ScreenRecorder.UI;

namespace ScreenRecorder;

public enum RecorderState { Idle, SelectingArea, CountingDown, Starting, Recording, Paused, Stopping, Capturing }

/// <summary>
/// Runs everything the menu, the hotkeys and the floating controls can do: recording, pausing and
/// screenshots. Lives on the UI thread.
/// </summary>
public sealed class Recorder : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public Settings Settings { get; }
    public RecorderState State { get; private set => Set(ref field, value); }
    public int CountdownValue { get; private set => Set(ref field, value); }
    public string ElapsedText { get; private set => Set(ref field, value); } = "00:00";
    public string? LastRecording { get; private set => Set(ref field, value); }
    public string? LastScreenshot { get; private set => Set(ref field, value); }
    public string? ErrorMessage { get; private set => Set(ref field, value); }
    /// <summary>A page in Windows Settings that helps with the error, if there is one.</summary>
    public string? ErrorSettings { get; private set => Set(ref field, value); }

    public IReadOnlyList<MonitorInfo> Displays { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<WindowInfo> Windows { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<CameraInfo> Cameras { get; private set => Set(ref field, value); } = [];
    /// <summary>Hotkeys that another app already uses, e.g. "Ctrl+Alt+Win+R".</summary>
    public IReadOnlyList<string> MissingHotKeys { get; private set => Set(ref field, value); } = [];

    /// <summary>The chosen display's name; null means the main one.</summary>
    public string? SelectedDisplay { get; set => Set(ref field, value); }
    public nint SelectedWindow { get; set => Set(ref field, value); }
    /// <summary>The camera actually in use (may differ from the chosen one if that's unplugged).</summary>
    public string? ActiveCamera { get; private set => Set(ref field, value); }

    /// <summary>Always starts off, so the camera light doesn't come on at launch.</summary>
    public bool ShowCamera
    {
        get;
        set { if (field != value) { Set(ref field, value); _ = ApplyCamera(); } }
    }

    private readonly HotKeys hotKeys;
    private readonly AreaPicker picker;
    private readonly CountdownOverlay countdownOverlay = new();
    private readonly AreaBorder border = new();
    private readonly RecordingControls controls;
    private readonly CameraBubble bubble;
    private readonly ScreenshotPreview preview = new();
    private readonly AnnotationOverlay annotation = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };

    internal AreaPicker Picker => picker;
    internal AnnotationOverlay Annotation => annotation;

    private RecordingSession? session;
    private string? outputPath;
    private Task switching = Task.CompletedTask; // a pause or resume in progress

    public Recorder(Settings settings)
    {
        Settings = settings;
        hotKeys = new HotKeys();
        picker = new AreaPicker(hotKeys);
        controls = new RecordingControls(this);
        bubble = new CameraBubble(settings);
        clock.Tick += (_, _) => UpdateElapsed();
        settings.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(Settings.CameraId)) _ = ApplyCamera();
            if (change.PropertyName == nameof(Settings.BubbleSize)) bubble.ApplySize();
            if (Settings.IsHotKey(change.PropertyName)) RegisterHotKeys();
        };
        RegisterHotKeys();
    }

    private readonly List<IDisposable> registrations = [];

    private Action<Shortcut>? captureHotKey;
    internal bool ChoosingHotKey => captureHotKey != null;

    /// <summary>
    /// Turns the hotkeys off while new keys are being chosen, so the current ones can be pressed too.
    /// Print Screen is the exception: Windows may keep it from the panel, so it comes as a hotkey.
    /// </summary>
    internal void BeginChoosingHotKey(Action<Shortcut> capture)
    {
        captureHotKey = capture;
        RegisterHotKeys();
    }

    /// <summary>Turns the hotkeys on again, once the chosen key is up: holding it would set off its new hotkey.</summary>
    internal async Task EndChoosingHotKey(Key chosen = Key.None)
    {
        captureHotKey = null;
        ReleaseHotKeys();
        while (chosen != Key.None && Native.GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(chosen)) < 0) await Task.Delay(30);
        if (!ChoosingHotKey) RegisterHotKeys();
    }

    private void ReleaseHotKeys()
    {
        foreach (var registration in registrations) registration.Dispose();
        registrations.Clear();
    }

    private void RegisterHotKeys()
    {
        ReleaseHotKeys();
        if (captureHotKey is { } capture)
        {
            var printScreen = new Shortcut(HotKeyModifiers.None, Key.Snapshot);
            if (hotKeys.Register(printScreen.Modifiers, printScreen.Key, () => { Log.Info("Print Screen came as a hotkey"); capture(printScreen); }) is { } registration) registrations.Add(registration);
            return;
        }
        var missing = new List<string>();
        foreach (var action in Enum.GetValues<HotKeyAction>())
        {
            if (Settings.HotKey(action) is not { } shortcut) continue;
            if (hotKeys.Register(shortcut.Modifiers, shortcut.Key, () => Perform(action)) is { } registration) registrations.Add(registration);
            else missing.Add(shortcut.Label);
        }
        MissingHotKeys = missing;
    }

    private void Perform(HotKeyAction action) => _ = action switch
    {
        HotKeyAction.Record => Toggle(),
        HotKeyAction.Area => RecordArea(),
        HotKeyAction.Pause => TogglePause(),
        _ => TakeScreenshot(pickArea: true),
    };

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }

    public void Report(string? message, string? settingsPage = null)
    {
        ErrorMessage = message;
        ErrorSettings = settingsPage;
    }

    public bool IsBusy => State is RecorderState.Starting or RecorderState.Stopping or RecorderState.Capturing or RecorderState.SelectingArea;

    // MARK: Sources

    public async Task RefreshSources()
    {
        Displays = MonitorInfo.All();
        if (SelectedDisplay != null && Displays.All(display => display.DeviceName != SelectedDisplay)) SelectedDisplay = null;
        Windows = await Task.Run(WindowInfo.Recordable);
        if (Windows.All(window => window.Handle != SelectedWindow)) SelectedWindow = 0;
        Cameras = await CameraBubble.AvailableCameras();
    }

    private MonitorInfo Display => MonitorInfo.Named(SelectedDisplay) ?? MonitorInfo.Primary();

    private WindowInfo RequireWindow()
    {
        var window = SelectedWindow == 0 ? null : WindowInfo.From(SelectedWindow);
        if (window == null) throw new InvalidOperationException("Pick a window first (it may have been closed).");
        if (Native.IsIconic(window.Handle)) throw new InvalidOperationException("That window is minimized. Open it and try again.");
        return window;
    }

    private static MonitorInfo RequireDisplay(AreaSelection? area) => MonitorInfo.Named(area?.DeviceName)
        ?? throw new InvalidOperationException("The display for the selected area isn’t connected. Select the area again.");

    /// <summary>What's about to be captured, in screen pixels, and the display it's on.</summary>
    private (PixelRect Bounds, MonitorInfo Monitor) Region(CaptureSource source, AreaSelection? area)
    {
        switch (source)
        {
            case CaptureSource.Window:
                var window = RequireWindow();
                return (window.Bounds, MonitorInfo.At(window.Bounds));
            case CaptureSource.Area:
                var monitor = RequireDisplay(area);
                return (area!.Rect.Offset(monitor.Bounds.X, monitor.Bounds.Y).Intersect(monitor.Bounds), monitor);
            default:
                return (Display.Bounds, Display);
        }
    }

    /// <summary>A rough upper bound for the file size with the current settings; null if nothing's been picked yet.</summary>
    public int? EstimatedMegabytesPerMinute
    {
        get
        {
            PixelRect size;
            if (Settings.Source == CaptureSource.Area)
            {
                if (Settings.Area == null) return null;
                size = Settings.Area.Rect;
            }
            else if (Settings.Source == CaptureSource.Window)
            {
                if (Windows.FirstOrDefault(window => window.Handle == SelectedWindow) is not { } window) return null;
                size = window.Bounds;
            }
            else size = Display.Bounds;
            if (size.IsEmpty) return null;
            var (width, height) = VideoQualityExtensions.OutputSize(size.Width, size.Height);
            var video = Settings.Quality.Bitrate(width, height, Settings.Fps, hevc: !Settings.CompatibleFormat);
            return Math.Max(1, (int)Math.Round((video + 160_000) * 60.0 / 8 / 1_000_000));
        }
    }

    // MARK: Camera bubble

    private async Task ApplyCamera()
    {
        if (!ShowCamera)
        {
            await bubble.Hide();
            return;
        }
        try
        {
            await bubble.Show(Settings.CameraId);
            ActiveCamera = bubble.ActiveCamera;
        }
        catch (Exception error)
        {
            Log.Error("Camera", error);
            ShowCamera = false;
            Report(error.Message, error is UnauthorizedAccessException ? "ms-settings:privacy-webcam" : null);
        }
    }

    // MARK: Recording

    public Task Toggle() => State switch
    {
        RecorderState.Idle => Start(),
        RecorderState.Recording or RecorderState.Paused => Stop(),
        _ => CancelCountdown(),
    };

    public Task RecordArea()
    {
        if (State != RecorderState.Idle) return Task.CompletedTask;
        Settings.Source = CaptureSource.Area;
        return Start();
    }

    public Task RecordDisplay(MonitorInfo monitor)
    {
        if (State != RecorderState.Idle) return Task.CompletedTask;
        Settings.Source = CaptureSource.Display;
        SelectedDisplay = monitor.DeviceName;
        return Start();
    }

    public Task TogglePause() => State switch
    {
        RecorderState.Recording => Pause(),
        RecorderState.Paused => Resume(),
        _ => Task.CompletedTask,
    };

    public async Task Start()
    {
        if (State != RecorderState.Idle || annotation.IsOpen) return;
        Report(null);
        try
        {
            // Area mode always shows the picker (optionally with the last area selected), so you can
            // see exactly what will be recorded and confirm it with Enter or the Record button.
            var source = Settings.Source;
            if (source == CaptureSource.Area)
            {
                if (await PickArea(Settings.ReuseLastArea ? Settings.Area : null, PickerPurpose.Record) is not { } picked) return;
                Settings.Area = picked.Area;
            }
            var (bounds, monitor) = Region(source, Settings.Area);

            var microphone = Settings.Microphone && await MicrophoneWorks();
            // Make sure the camera bubble ends up inside the recorded area.
            if (source == CaptureSource.Area) bubble.KeepInside(bounds);
            if (Settings.Countdown && !await RunCountdown(3, bounds)) return;

            State = RecorderState.Starting;
            await Task.Delay(100); // until the panel and the countdown are really off the screen
            outputPath = Files.NewPath(Files.RecordingsFolder, "Recording", ".mp4");
            // Written under a hidden temporary name, so a half-finished file never looks like a recording.
            var work = Path.Combine(Files.RecordingsFolder, $".recording-{Guid.NewGuid():N}.mp4");
            var options = new RecordingOptions(
                source == CaptureSource.Window ? CaptureTarget.Window(SelectedWindow) : CaptureTarget.Display(monitor),
                source == CaptureSource.Area ? bounds.Offset(-monitor.Bounds.X, -monitor.Bounds.Y) : null,
                Settings.Fps, Settings.Quality, !Settings.CompatibleFormat, Settings.SystemAudio, microphone, Settings.ShowCursor);
            try { session = await RecordingSession.StartAsync(options, work); }
            catch { Files.TryDelete(work); throw; }
            try { File.SetAttributes(work, FileAttributes.Hidden); } catch (IOException) { }
            var started = session;
            started.Failed += error => controls.Dispatcher.BeginInvoke(() => { if (session == started) _ = EndEarly(error); });

            State = RecorderState.Recording;
            UpdateElapsed();
            clock.Start();
            if (source == CaptureSource.Area) border.Show(bounds, monitor.Scale);
            controls.Show(bounds, monitor);
            Log.Info($"Recording {source} {bounds} with {started.Encoder}");
        }
        catch (Exception error)
        {
            Log.Error("Start failed", error);
            Report($"Couldn’t start recording: {error.Message}");
            CleanUp();
        }
    }

    private async Task<bool> MicrophoneWorks()
    {
        try
        {
            await Task.Run(AudioRecorder.CheckMicrophone);
            return true;
        }
        catch (Exception error)
        {
            Log.Error("Microphone", error);
            var denied = error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005);
            if (denied) Report("Microphone access is off, so this recording has no mic audio.", "ms-settings:privacy-microphone");
            else if (error is InvalidOperationException) Report($"{error.Message}, so this recording has no mic audio.");
            else Report("The microphone couldn’t be used, so this recording has no mic audio.", "ms-settings:sound");
            return false;
        }
    }

    /// <summary>Capture really stops while paused.</summary>
    public async Task Pause()
    {
        if (State != RecorderState.Recording || !switching.IsCompleted || session == null) return;
        State = RecorderState.Paused;
        switching = session.PauseAsync();
        await Settle();
        UpdateElapsed();
    }

    /// <summary>Goes on with the same source and settings. No countdown or area picker.</summary>
    public async Task Resume()
    {
        if (State != RecorderState.Paused || !switching.IsCompleted || session == null) return;
        var resuming = session.ResumeAsync();
        switching = resuming;
        try
        {
            await resuming;
            // If Stop was pressed meanwhile, it finishes the recording.
            if (State == RecorderState.Paused) State = RecorderState.Recording;
        }
        catch (Exception error)
        {
            Log.Error("Resume failed", error);
            if (State != RecorderState.Paused) return;
            await Finish();
            Report($"Couldn’t resume recording ({error.Message.TrimEnd('.')}). What was recorded before the pause was saved.");
        }
    }

    private async Task Settle()
    {
        try { await switching; }
        catch (Exception error) { Log.Error("Pause or resume", error); }
    }

    public Task Stop() => State is RecorderState.Recording or RecorderState.Paused ? Finish() : Task.CompletedTask;

    /// <summary>Stops the recording and deletes it.</summary>
    public Task Discard() => State is RecorderState.Recording or RecorderState.Paused ? Finish(discard: true) : Task.CompletedTask;

    private async Task EndEarly(Exception error)
    {
        if (State is not (RecorderState.Recording or RecorderState.Paused)) return;
        await Finish();
        if (LastRecording != null && ErrorMessage == null) Report($"Recording ended early: {error.Message}");
    }

    private async Task Finish(bool discard = false)
    {
        if (session == null || outputPath == null) return;
        State = RecorderState.Stopping;
        clock.Stop();
        border.Hide();
        controls.Hide();
        await Settle(); // let a pause or resume that's in progress finish first
        var (ending, path) = (session, outputPath);
        try
        {
            if (!discard) await ending.FinishAsync();
            await Task.Run(ending.Dispose);
            if (discard)
            {
                Files.TryDelete(ending.Path);
                return;
            }
            File.SetAttributes(ending.Path, FileAttributes.Normal);
            File.Move(ending.Path, path);
            LastRecording = path;
            if (Settings.RevealWhenDone) Files.Reveal(path);
        }
        catch (Exception error)
        {
            Log.Error("Finishing failed", error);
            await Task.Run(ending.Dispose);
            Files.TryDelete(ending.Path);
            Report($"Recording failed: {error.Message}");
        }
        finally { CleanUp(); }
    }

    private void CleanUp()
    {
        clock.Stop();
        border.Hide();
        controls.Hide();
        session = null;
        outputPath = null;
        State = RecorderState.Idle;
    }

    /// <summary>Counts recorded time only, not the pauses.</summary>
    private void UpdateElapsed()
    {
        var time = session?.Position ?? TimeSpan.Zero;
        ElapsedText = time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : time.ToString("mm\\:ss");
    }

    /// <summary>Saves a running recording before the app goes away. Blocks, for when Windows is shutting down.</summary>
    public void FinishNow()
    {
        if (session == null || outputPath == null) return;
        try
        {
            session.FinishAsync().Wait(TimeSpan.FromSeconds(10));
            session.Dispose();
            File.SetAttributes(session.Path, FileAttributes.Normal);
            File.Move(session.Path, outputPath);
        }
        catch (Exception error) { Log.Error("Finishing at shutdown failed", error); }
        session = null;
    }

    // MARK: Picking and counting down

    private async Task<PickedArea?> PickArea(AreaSelection? initial, PickerPurpose purpose)
    {
        State = RecorderState.SelectingArea;
        // The bubble is part of recordings, but not of the picture the picker shows for a screenshot.
        bubble.SetExcluded(purpose == PickerPurpose.Screenshot);
        try { return await picker.Pick(initial, Settings.DetectElements, purpose, Settings.ShowCursor && purpose == PickerPurpose.Screenshot); }
        finally
        {
            bubble.SetExcluded(false);
            State = RecorderState.Idle;
        }
    }

    public Task CancelCountdown()
    {
        if (State == RecorderState.CountingDown) State = RecorderState.Idle;
        return Task.CompletedTask;
    }

    /// <summary>Shows 3-2-1 over what's about to be captured. Returns false if it was cancelled.</summary>
    private async Task<bool> RunCountdown(int seconds, PixelRect over)
    {
        State = RecorderState.CountingDown;
        try
        {
            for (var value = seconds; value >= 1; value--)
            {
                CountdownValue = value;
                countdownOverlay.Show(value, over);
                // Wait in short slices so cancelling feels instant.
                for (var i = 0; i < 20; i++)
                {
                    await Task.Delay(50);
                    if (State != RecorderState.CountingDown) return false;
                }
            }
        }
        finally { countdownOverlay.Hide(); }
        return true;
    }

    // MARK: Screenshots

    /// <summary>
    /// Captures the current source as a PNG. `pickArea` always opens the picker instead, where a click
    /// takes a window or part of one and a drag takes any area.
    /// </summary>
    public async Task TakeScreenshot(bool pickArea = false)
    {
        if (State != RecorderState.Idle || annotation.IsOpen) return;
        Report(null);
        try
        {
            var source = pickArea ? CaptureSource.Area : Settings.Source;
            PickedArea? picked = null;
            if (source == CaptureSource.Area)
            {
                picked = await PickArea(null, PickerPurpose.Screenshot);
                if (picked == null) return;
            }
            var (bounds, monitor) = Region(source, picked?.Area);
            if (Settings.ScreenshotDelay > 0 && !await RunCountdown(Settings.ScreenshotDelay, bounds)) return;

            State = RecorderState.Capturing;
            BitmapSource image;
            if (picked != null && Settings.ScreenshotDelay == 0)
            {
                // The picker froze the screen; use that picture, so open menus and popups are in it.
                image = Screenshot.Crop(picked.Screen, picked.Area.Rect);
            }
            else
            {
                // None of our windows, including the camera bubble, belong in a screenshot.
                bubble.SetExcluded(true);
                try
                {
                    await Task.Delay(150); // let the menu finish closing
                    image = await ScreenCapture.GrabAsync(
                        source == CaptureSource.Window ? CaptureTarget.Window(SelectedWindow) : CaptureTarget.Display(monitor), Settings.ShowCursor);
                }
                finally { bubble.SetExcluded(false); }
                if (source == CaptureSource.Area) image = Screenshot.Crop(image, bounds.Offset(-monitor.Bounds.X, -monitor.Bounds.Y));
            }
            Screenshot.PlaySound();
            Log.Info($"Screenshot {image.PixelWidth}×{image.PixelHeight}");

            var shot = new CapturedShot(image, bounds, monitor);
            if (Settings.AnnotateAfterCapture) await Annotate(shot, null, Settings.ScreenshotDelay == 0 ? picked?.Screen : null);
            else await Deliver(shot, AnnotationOutcome.Save, null);
        }
        catch (Exception error)
        {
            Log.Error("Screenshot failed", error);
            Report($"Couldn’t take the screenshot: {error.Message}");
        }
        finally { State = RecorderState.Idle; }
    }

    /// <summary>
    /// Opens the annotation tools on the shot where it was taken. `savedAt` is the file it was already
    /// saved to (when annotating from the thumbnail), which Save then overwrites. `backdrop` is the display
    /// around it; without one, it's captured as it is now.
    /// </summary>
    private async Task Annotate(CapturedShot shot, string? savedAt, BitmapSource? backdrop = null)
    {
        preview.Hide();
        try { backdrop ??= await ScreenCapture.GrabAsync(CaptureTarget.Display(shot.Monitor), showCursor: false); }
        catch (Exception error) { Log.Error("No backdrop", error); } // then it's black
        if (annotation.IsOpen) return;
        annotation.Open(shot, backdrop, Settings.SaveScreenshot ? "Save" : "Copy", showsCopy: Settings.SaveScreenshot,
            (outcome, result) => _ = Deliver(shot with { Image = result }, outcome, savedAt));
    }

    /// <summary>Saves and/or copies the shot as the settings say (Copy only copies), then shows the thumbnail.</summary>
    private async Task Deliver(CapturedShot shot, AnnotationOutcome outcome, string? savedAt)
    {
        if (outcome == AnnotationOutcome.Discard) return;
        try
        {
            var png = await Task.Run(() => Screenshot.Png(shot.Image, shot.Scale));
            if (outcome == AnnotationOutcome.Save && Settings.SaveScreenshot)
            {
                savedAt ??= Files.NewPath(ScreenshotFolder, "Screenshot", ".png");
                await File.WriteAllBytesAsync(savedAt, png);
                LastScreenshot = savedAt;
            }
            if (outcome == AnnotationOutcome.Copy || Settings.CopyScreenshot || !Settings.SaveScreenshot) Screenshot.Copy(png, shot.Image);
            preview.Show(shot, savedAt, () => _ = Annotate(shot, savedAt));
        }
        catch (Exception error)
        {
            Log.Error("Saving the screenshot failed", error);
            Report($"Couldn’t save the screenshot: {error.Message}");
        }
    }

    public string ScreenshotFolder => Settings.ScreenshotFolder ?? Files.DefaultScreenshotFolder;

    /// <summary>The folder for the menu, e.g. "Pictures\ScreenRecorder".</summary>
    public string ScreenshotFolderName
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;
            return ScreenshotFolder.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? ScreenshotFolder[home.Length..] : ScreenshotFolder;
        }
    }

    public void ChooseScreenshotFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where screenshots are saved" };
        if (Directory.Exists(ScreenshotFolder)) dialog.InitialDirectory = ScreenshotFolder;
        if (dialog.ShowDialog() == true)
            Settings.ScreenshotFolder = dialog.FolderName == Files.DefaultScreenshotFolder ? null : dialog.FolderName;
    }

    public void Dispose()
    {
        hotKeys.Dispose();
        _ = bubble.Hide();
    }
}
