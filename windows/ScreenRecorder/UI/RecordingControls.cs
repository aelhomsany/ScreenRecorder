using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ScreenRecorder.UI;

/// <summary>
/// A small draggable pill with the timer, Discard, Pause and Stop, shown while recording so you don't need
/// to go back to the notification area. It's never in the recording.
/// </summary>
internal sealed class RecordingControls : OverlayWindow
{
    private readonly Recorder recorder;
    private readonly TextBlock time;
    private readonly Ellipse dot = new() { Width = 9, Height = 9, Fill = Theme.RedBrush };
    private readonly Icon pausedMark = new() { Kind = IconKind.Pause, Size = 10, Foreground = Theme.OrangeBrush };
    private readonly Icon pauseIcon = new() { Size = 12 };
    private readonly Button pause, stop;

    public RecordingControls(Recorder recorder)
    {
        this.recorder = recorder;
        time = Bar.Text(13, Brushes.White, FontWeights.SemiBold);
        time.MinWidth = 44;
        time.Margin = new Thickness(9, 0, 8, 1);
        pause = Bar.IconButton(IconKind.Pause, "", () => _ = recorder.TogglePause());
        pause.Content = pauseIcon;
        pause.Background = Theme.BarHover;
        pause.Margin = new Thickness(4, 0, 8, 0);
        var discard = Bar.IconButton(IconKind.Trash, "Stop and delete this recording", () => _ = recorder.Discard());
        discard.Foreground = Theme.BarSecondary;

        stop = Bar.PillButton(IconKind.Stop, "Stop", Theme.RedBrush, "", () => _ = recorder.Stop());

        Content = Bar.Capsule(new Thickness(14, 5, 5, 5),
            new Grid { Width = 10, VerticalAlignment = VerticalAlignment.Center, Children = { dot, pausedMark } },
            time, discard, pause, stop);
        MakeDraggable();
        recorder.PropertyChanged += Update;
        Update(null, new(null));
    }

    private void Update(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName is null or nameof(Recorder.ElapsedText)) time.Text = recorder.ElapsedText;
        if (change.PropertyName is not (null or nameof(Recorder.State))) return;
        var paused = recorder.State == RecorderState.Paused;
        pausedMark.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        dot.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        time.Foreground = paused ? Theme.BarSecondary : Brushes.White;
        pauseIcon.Kind = paused ? IconKind.Play : IconKind.Pause;
        pause.ToolTip = (paused ? "Resume" : "Pause") + " recording" + recorder.Settings.HotKeyHint(HotKeyAction.Pause);
        stop.ToolTip = "Stop recording" + recorder.Settings.HotKeyHint(HotKeyAction.Record);
        dot.BeginAnimation(OpacityProperty, recorder.State == RecorderState.Recording
            ? new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }
            : null);
    }

    /// <summary>Just below what's being recorded when there's room, otherwise inside its bottom edge.</summary>
    public void Show(PixelRect region, MonitorInfo monitor)
    {
        var (width, height) = FittingSize(monitor);
        var (visible, scale) = (monitor.WorkArea, monitor.Scale);
        // The window is bigger than the pill by the room for its shadow.
        var room = (int)(Bar.ShadowRoom * scale);
        var edge = (int)(8 * scale) - room;
        var x = Math.Clamp(region.MidX - width / 2, visible.X + edge, Math.Max(visible.X + edge, visible.Right - width - edge));
        var y = region.Bottom + (int)(14 * scale) - room;
        if (y + height > visible.Bottom - edge) y = Math.Min(region.Bottom, visible.Bottom) - (int)(24 * scale) - height + room;
        ShowAt(new(x, y, width, height));
    }
}
