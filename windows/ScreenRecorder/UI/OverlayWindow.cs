using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ScreenRecorder.UI;

/// <summary>
/// A borderless window above everything that never takes the focus from the app you're recording. Kept out
/// of recordings and screenshots unless `recorded` is set.
/// </summary>
internal class OverlayWindow : Window
{
    private readonly bool clickThrough, recorded, composed;

    // Tooltips are windows of their own. Windows 10 can't hide them, but there they're gone again after a click.
    static OverlayWindow() => EventManager.RegisterClassHandler(typeof(ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler((tip, _) =>
    {
        if (PresentationSource.FromVisual((System.Windows.Controls.ToolTip)tip) is System.Windows.Interop.HwndSource source) Native.SetExcludedFromCapture(source.Handle, true);
    }));

    public OverlayWindow(bool clickThrough = false, bool recorded = false, bool transparent = true)
    {
        this.clickThrough = clickThrough;
        this.recorded = recorded;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        // Windows 10 can't keep WPF's usual see-through ("layered") windows out of recordings, so those that
        // may be on screen during one let the desktop compositor blend them. Only layered ones can let clicks
        // through, though: the countdown, which is gone by then, and the border, which is outside the area.
        composed = transparent && !clickThrough;
        AllowsTransparency = transparent && clickThrough;
        Background = transparent ? Brushes.Transparent : Brushes.Black;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = Theme.Font;
        UseLayoutRounding = true;
        Title = "Screen Recorder";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = Native.Handle(this);
        Native.AddExStyle(hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | (clickThrough ? Native.WS_EX_TRANSPARENT : 0));
        if (composed) Native.BlendWithDesktop(this);
        if (!recorded && !clickThrough && !Native.SetExcludedFromCapture(hwnd, true)) Log.Info($"{GetType().Name} can't be hidden from recordings: {System.Runtime.InteropServices.Marshal.GetLastPInvokeErrorMessage()}");
        if (!recorded && clickThrough) Native.SetExcludedFromCapture(hwnd, true); // works on Windows 11
    }

    /// <summary>Shows it exactly at `rect`, in physical pixels.</summary>
    public void ShowAt(PixelRect rect)
    {
        Native.Place(this, rect); // first, so it doesn't flash somewhere else
        Show();
        Native.Place(this, rect);
        Native.BringToTop(this);
    }

    /// <summary>The size its content wants, in the physical pixels of `monitor`.</summary>
    public (int Width, int Height) FittingSize(MonitorInfo monitor)
    {
        var content = (UIElement)Content;
        content.InvalidateMeasure();
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return ((int)Math.Ceiling(content.DesiredSize.Width * monitor.Scale), (int)Math.Ceiling(content.DesiredSize.Height * monitor.Scale));
    }

    public PixelRect Frame
    {
        get
        {
            Native.GetWindowRect(Native.Handle(this), out var rect);
            return rect.ToPixels();
        }
    }

    // MARK: Dragging

    private Native.POINT dragStart;
    private PixelRect dragFrame;
    private Action? moved;
    private bool dragging;

    /// <summary>Lets the window be dragged anywhere a button doesn't take the click. (Windows' own move loop needs the window to be active.)</summary>
    protected void MakeDraggable(Action? onMoved = null)
    {
        moved = onMoved;
        MouseLeftButtonDown += (_, _) =>
        {
            Native.GetCursorPos(out dragStart);
            dragFrame = Frame;
            dragging = CaptureMouse();
        };
        void Follow()
        {
            if (!dragging) return;
            Native.GetCursorPos(out var point);
            Native.MoveTo(this, dragFrame.X + point.X - dragStart.X, dragFrame.Y + point.Y - dragStart.Y);
        }
        MouseMove += (_, _) => Follow();
        MouseLeftButtonUp += (_, _) =>
        {
            Follow(); // the last move doesn't always arrive
            ReleaseMouseCapture();
        };
        LostMouseCapture += (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            moved?.Invoke();
        };
    }
}

/// <summary>The pieces the floating controls are made of.</summary>
internal static class Bar
{
    /// <summary>A dark capsule around `children`, with room for its shadow.</summary>
    public static FrameworkElement Capsule(Thickness padding, params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var child in children) row.Children.Add(child);
        return new Border
        {
            Background = Theme.Bar, BorderBrush = Theme.BarEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20),
            Padding = padding, Margin = new Thickness(ShadowRoom), Child = row, Effect = Shadow(),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
    }

    public const double ShadowRoom = 12;

    public static System.Windows.Media.Effects.Effect Shadow() =>
        new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.35 };

    public static TextBlock Text(double size, Brush brush, FontWeight weight)
    {
        var text = new TextBlock { FontSize = size, FontWeight = weight, Foreground = brush, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Documents.Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        return text;
    }

    /// <summary>A round button with just an icon.</summary>
    public static Button IconButton(IconKind kind, string help, Action action, double size = 28, double icon = 13) => new()
    {
        Style = (Style)Application.Current.FindResource("BarButton"), Width = size, Height = size, ToolTip = help,
        Content = new Icon { Kind = kind, Size = icon }, Command = new ActionCommand(action),
    };

    /// <summary>A filled capsule with an icon and a title.</summary>
    public static Button PillButton(IconKind kind, string title, Brush fill, string help, Action action)
    {
        var label = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        return new Button
        {
            Style = (Style)Application.Current.FindResource("PillButton"), Background = fill, ToolTip = help, Command = new ActionCommand(action),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Icon { Kind = kind, Size = 13 }, label } },
        };
    }
}

internal sealed class ActionCommand(Action action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
