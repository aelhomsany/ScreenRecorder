using System.Windows;
using System.Windows.Input;

namespace ScreenRecorder.UI;

/// <summary>The panel that opens from the notification area icon, like the menu on the Mac.</summary>
public partial class MenuPanel : Window
{
    private readonly PanelModel model;
    private long hiddenAt;

    public MenuPanel(Recorder recorder, LoginItem loginItem, Action quit)
    {
        Theme.Apply(Resources, Theme.IsDark);
        InitializeComponent();
        FontFamily = Theme.Font;
        DataContext = model = new PanelModel(recorder, loginItem, HidePanel, ShowPanel, quit);

        Deactivated += (_, _) => HidePanel();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HidePanel();
            else if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control) quit();
            else return;
            e.Handled = true;
        };
        // Out of the way once picking an area, the countdown or a recording begins.
        recorder.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(Recorder.State)
                && recorder.State is RecorderState.SelectingArea or RecorderState.CountingDown or RecorderState.Starting or RecorderState.Recording or RecorderState.Capturing) HidePanel();
        };
        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(Native.Handle(this), Native.WS_EX_TOOLWINDOW);
            Native.SetExcludedFromCapture(Native.Handle(this), true);
        };
    }

    internal PanelModel Model => model;

    /// <summary>For a click on the icon. That click already closed an open panel by taking the focus away, so it shouldn't open it again.</summary>
    public void Toggle()
    {
        if (IsVisible) HidePanel();
        else if (Environment.TickCount64 - hiddenAt > 300) ShowPanel();
    }

    public void ShowPanel()
    {
        Theme.Apply(Resources, Theme.IsDark);
        model.Refresh();

        // At the corner of the display with the icon, next to the taskbar. Full height, so the panel can grow without moving.
        var monitor = MonitorInfo.UnderCursor();
        var (area, width) = (monitor.WorkArea, (int)Math.Ceiling(Sheet.Width * monitor.Scale));
        Native.GetCursorPos(out var cursor);
        // Close to the icon if that was clicked, else in the usual corner.
        var onTaskbar = !area.Contains(cursor.X, cursor.Y);
        var x = onTaskbar ? Math.Clamp(cursor.X - width / 2, area.X, Math.Max(area.X, area.Right - width)) : area.Right - width;
        Sheet.VerticalAlignment = area.Y > monitor.Bounds.Y ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Scroller.MaxHeight = Math.Max(200, area.Height / monitor.Scale - 26);

        var frame = new PixelRect(x, area.Y, width, area.Height);
        Native.Place(this, frame);
        Show();
        Native.Place(this, frame);
        Activate();
        Native.SetForegroundWindow(Native.Handle(this));
        ActionButton.Focus();
    }

    public void HidePanel()
    {
        if (!IsVisible) return;
        hiddenAt = Environment.TickCount64;
        Hide();
    }
}
