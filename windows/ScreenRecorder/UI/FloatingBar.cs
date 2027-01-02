using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ScreenRecorder.UI;

/// <summary>
/// A small bar on top of other windows with the capture buttons, so you don't need the notification area.
/// It can be dragged anywhere, makes way while something is being picked, recorded or annotated, and is
/// never in a capture.
/// </summary>
internal sealed class FloatingBar : OverlayWindow
{
    private readonly Recorder recorder;
    private readonly DispatcherTimer returning = new() { Interval = TimeSpan.FromMilliseconds(300) };

    internal readonly Button Record, Area, Screenshot, More, Dismiss;
    internal readonly FrameworkElement Grip;

    private Settings Settings => recorder.Settings;

    public FloatingBar(Recorder recorder, Action togglePanel)
    {
        this.recorder = recorder;
        Grip = new Border
        {
            Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.SizeAll, Padding = new Thickness(5, 7, 6, 7), ToolTip = "Drag to move",
            Child = new Icon { Kind = IconKind.Grip, Size = 14, Foreground = Theme.BarSecondary },
        };
        Record = Bar.PillButton(IconKind.Record, "Record", Theme.RedBrush, "Record this screen", () => _ = recorder.RecordDisplay(MonitorInfo.At(Frame)));
        Area = Bar.IconButton(IconKind.Area, "", () => _ = recorder.RecordArea(), 32, 16);
        Screenshot = Bar.IconButton(IconKind.Camera, "", () => _ = recorder.TakeScreenshot(pickArea: true), 32, 16);
        More = Bar.IconButton(IconKind.More, "All options", togglePanel, 28, 14);
        Dismiss = Bar.IconButton(IconKind.Close, "Hide this bar. To get it back, turn on “Floating bar” in the panel.", () => Settings.FloatingBar = false, 24, 9);
        Dismiss.Foreground = Theme.BarSecondary;
        Area.Margin = new Thickness(6, 0, 0, 0);
        Content = Bar.Capsule(new Thickness(4, 4, 6, 4), Grip, Record, Area, Screenshot,
            new Rectangle { Width = 1, Height = 18, Fill = Theme.BarEdge, Margin = new Thickness(5, 0, 4, 0) }, More, Dismiss);

        MakeDraggable(() =>
        {
            var frame = Frame;
            (Settings.BarX, Settings.BarY) = (frame.MidX, frame.MidY);
            Native.Place(this, Place()); // back inside the display, in the size for its scale
        });

        // The state is idle for a moment between picking an area and recording it, so the bar waits before it comes back.
        returning.Tick += (_, _) =>
        {
            returning.Stop();
            if (Wanted) ShowAt(Place());
        };
        recorder.PropertyChanged += (_, change) => { if (change.PropertyName == nameof(Recorder.State)) Update(); };
        Settings.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(Settings.FloatingBar)) Update();
            if (Settings.IsHotKey(change.PropertyName)) UpdateTips();
        };
        UpdateTips();
        recorder.Annotation.IsOpenChanged += Update;
        SystemEvents.DisplaySettingsChanged += DisplaysChanged;
        Closed += (_, _) =>
        {
            returning.Stop();
            recorder.Annotation.IsOpenChanged -= Update;
            SystemEvents.DisplaySettingsChanged -= DisplaysChanged;
        };
        Update();
    }

    private bool Wanted => Settings.FloatingBar && recorder.State == RecorderState.Idle && !recorder.Annotation.IsOpen;

    private void Update()
    {
        returning.Stop();
        if (!Wanted) Hide();
        else if (!IsVisible) returning.Start();
    }

    private void UpdateTips()
    {
        Area.ToolTip = "Record an area or window" + Settings.HotKeyHint(HotKeyAction.Area);
        Screenshot.ToolTip = "Screenshot" + Settings.HotKeyHint(HotKeyAction.Screenshot);
    }

    private void DisplaysChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { if (IsVisible) ShowAt(Place()); });

    /// <summary>Around the point it was dragged to, or at the bottom of the main display; always fully on a display.</summary>
    private PixelRect Place()
    {
        var monitor = Settings is { BarX: { } savedX, BarY: { } savedY } ? MonitorInfo.At(new(savedX, savedY, 1, 1)) : MonitorInfo.Primary();
        var (width, height) = FittingSize(monitor);
        var area = monitor.WorkArea;
        // The window is bigger than the bar by the room for its shadow, which may hang over the edge.
        var room = (int)(Bar.ShadowRoom * monitor.Scale);
        var x = (Settings.BarX ?? area.MidX) - width / 2;
        var y = (Settings.BarY ?? area.Bottom - (int)(12 * monitor.Scale) - height / 2 + room) - height / 2;
        int Inside(int value, int from, int to) => Math.Clamp(value, from, Math.Max(from, to));
        return new(Inside(x, area.X - room, area.Right + room - width), Inside(y, area.Y - room, area.Bottom + room - height), width, height);
    }
}
