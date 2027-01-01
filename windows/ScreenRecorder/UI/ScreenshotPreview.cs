using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScreenRecorder.UI;

/// <summary>
/// A thumbnail in the corner of the screen after a screenshot: click it to annotate, drag it into another
/// app, or let it fade away after a few seconds.
/// </summary>
internal sealed class ScreenshotPreview
{
    private const double MaxWidth = 240, MaxHeight = 170, Room = 12;
    private OverlayWindow? window;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(6) };

    public ScreenshotPreview() => timer.Tick += (_, _) => Hide();

    public void Show(CapturedShot shot, string? path, Action onAnnotate)
    {
        timer.Stop();
        window?.Close();

        var image = shot.Image;
        var fit = Math.Min(1, Math.Min(MaxWidth / image.PixelWidth, MaxHeight / image.PixelHeight));
        var picture = new Border
        {
            Width = Math.Max(90, image.PixelWidth * fit), Height = Math.Max(60, image.PixelHeight * fit),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Theme.Solid(Color.FromArgb(0xE6, 255, 255, 255)),
            Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }, Cursor = Cursors.Hand,
            ToolTip = "Click to annotate · Drag into another app", Effect = Bar.Shadow(),
        };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);

        var buttons = new DockPanel { Margin = new Thickness(6), LastChildFill = false, VerticalAlignment = VerticalAlignment.Top };
        void AddButton(IconKind kind, string help, Dock side, Action action)
        {
            var button = Bar.IconButton(kind, help, action, 24, 11);
            button.Background = Theme.Black(0.7);
            DockPanel.SetDock(button, side);
            buttons.Children.Add(button);
        }
        AddButton(IconKind.Close, "Close", Dock.Left, Hide);
        if (path != null) AddButton(IconKind.Open, "Open", Dock.Right, () => { Files.Open(path); Hide(); });
        var label = new Border
        {
            Background = Theme.Black(0.7), CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 3, 10, 4), Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
            Child = new TextBlock { Text = "Annotate", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
        };
        var extras = new Grid { Visibility = Visibility.Hidden, Children = { buttons, label } };
        var root = new Grid { Opacity = 0, Margin = new Thickness(Room), Children = { picture, extras } };

        root.MouseEnter += (_, _) => { timer.Stop(); extras.Visibility = Visibility.Visible; };
        root.MouseLeave += (_, _) => { timer.Start(); extras.Visibility = Visibility.Hidden; };

        // A press that moves is a drag; one that doesn't is a click.
        Point? pressed = null;
        picture.MouseLeftButtonDown += (_, e) => pressed = e.GetPosition(picture);
        picture.MouseMove += (_, e) =>
        {
            if (pressed is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var distance = e.GetPosition(picture) - start;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressed = null;
            try { DragDrop.DoDragDrop(picture, new DataObject(DataFormats.FileDrop, new[] { path ?? TemporaryFile(shot) }), DragDropEffects.Copy); }
            catch (Exception error) { Log.Error("Dragging the screenshot", error); }
        };
        picture.MouseLeftButtonUp += (_, _) =>
        {
            if (pressed == null) return;
            pressed = null;
            Hide();
            onAnnotate();
        };

        window = new OverlayWindow { Content = root };
        var (width, height) = window.FittingSize(shot.Monitor);
        var visible = shot.Monitor.WorkArea;
        var inset = (int)(4 * shot.Scale); // plus the room around the picture
        window.ShowAt(new(visible.Right - width - inset, visible.Bottom - height - inset, width, height));
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.15)));
        timer.Start();
    }

    public void Hide()
    {
        timer.Stop();
        if (window is not { } closing) return;
        window = null;
        var fade = new DoubleAnimation(0, TimeSpan.FromSeconds(0.2));
        fade.Completed += (_, _) => closing.Close();
        closing.IsHitTestVisible = false;
        ((UIElement)closing.Content).BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>A screenshot that was only copied still needs a file to be dragged.</summary>
    private static string TemporaryFile(CapturedShot shot)
    {
        var file = Files.NewPath(Path.Combine(Path.GetTempPath(), "ScreenRecorder"), "Screenshot", ".png");
        File.WriteAllBytes(file, Screenshot.Png(shot.Image, shot.Scale));
        return file;
    }
}
