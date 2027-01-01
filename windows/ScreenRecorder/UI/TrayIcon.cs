using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace ScreenRecorder.UI;

/// <summary>The icon in the notification area. Its badge shows what the app is doing.</summary>
internal sealed class TrayIcon : IDisposable
{
    public enum Badge { Idle, Selecting, Countdown, Recording, Paused, Capturing, Busy }

    private readonly Recorder recorder;
    private readonly Forms.NotifyIcon icon = new();
    private (Badge, int, CaptureMode)? shown;
    private System.Drawing.Icon? picture;

    public TrayIcon(Recorder recorder, Action onClick)
    {
        this.recorder = recorder;
        icon.MouseUp += (_, e) => { if (e.Button is Forms.MouseButtons.Left or Forms.MouseButtons.Right) onClick(); };
        recorder.PropertyChanged += (_, _) => Update();
        recorder.Settings.PropertyChanged += (_, _) => Update();
        Update();
        icon.Visible = true;
    }

    private void Update()
    {
        var badge = recorder.State switch
        {
            RecorderState.Recording => Badge.Recording,
            RecorderState.Paused => Badge.Paused,
            RecorderState.SelectingArea => Badge.Selecting,
            RecorderState.CountingDown => Badge.Countdown,
            RecorderState.Capturing => Badge.Capturing,
            RecorderState.Starting or RecorderState.Stopping => Badge.Busy,
            _ => Badge.Idle,
        };
        var text = badge switch
        {
            Badge.Recording => $"Screen Recorder: recording, {recorder.ElapsedText}",
            Badge.Paused => $"Screen Recorder: paused at {recorder.ElapsedText}",
            _ => "Screen Recorder",
        };
        if (icon.Text != text) icon.Text = text;

        var wanted = (badge, badge == Badge.Countdown ? recorder.CountdownValue : 0, recorder.Settings.Mode);
        if (shown == wanted) return;
        shown = wanted;
        var old = picture;
        icon.Icon = picture = MakeIcon(Picture(badge, wanted.Item2, wanted.Mode, Math.Max(16, Native.GetSystemMetrics(49))));
        old?.Dispose();
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        picture?.Dispose();
    }

    private static System.Drawing.Icon MakeIcon(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var png = new MemoryStream();
        encoder.Save(png);
        // An .ico file with a single PNG in it.
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)1);
        writer.Write((byte)image.PixelWidth); writer.Write((byte)image.PixelHeight); writer.Write((short)0);
        writer.Write((short)1); writer.Write((short)32); writer.Write((int)png.Length); writer.Write(22);
        writer.Write(png.ToArray());
        file.Position = 0;
        return new System.Drawing.Icon(file, image.PixelWidth, image.PixelHeight);
    }

    // MARK: Drawing

    private static readonly Color Green = Color.FromRgb(51, 204, 107), Teal = Color.FromRgb(26, 184, 199), Blue = Color.FromRgb(10, 115, 255),
        Red = Color.FromRgb(255, 59, 48), Orange = Color.FromRgb(255, 148, 0), Gray = Color.FromRgb(115, 120, 133);

    private static Color Lighter(Color color, double amount) => color + Color.Multiply(Color.Subtract(Colors.White, color), (float)amount);

    private static Color[] Gradient(Badge badge, CaptureMode mode) => badge switch
    {
        Badge.Idle => [Green, Teal, Blue],
        Badge.Recording => [Lighter(Red, 0.2), Red],
        Badge.Paused => [Lighter(Orange, 0.2), Orange],
        Badge.Busy => [Lighter(Gray, 0.2), Gray],
        // Green for Video and blue for Screenshot, like the tiles in the panel.
        _ => mode == CaptureMode.Video && badge != Badge.Capturing ? [Lighter(Green, 0.15), Green, Teal] : [Teal, Blue],
    };

    /// <summary>Drawn on an 18 × 18 grid.</summary>
    public static BitmapSource Picture(Badge badge, int value, CaptureMode mode, int pixels)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(pixels / 18.0, pixels / 18.0));
            var tile = new Rect(0.5, 0.5, 17, 17);
            var colors = Gradient(badge, mode);
            var fill = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            for (var i = 0; i < colors.Length; i++) fill.GradientStops.Add(new(colors[i], i / (colors.Length - 1.0)));
            context.DrawRoundedRectangle(fill, null, tile, 4.5, 4.5);
            // The same sheen as the app icon, on the top half.
            context.PushClip(new RectangleGeometry(tile, 4.5, 4.5));
            context.DrawRectangle(new LinearGradientBrush(Color.FromArgb(64, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90), null, new Rect(0.5, 0.5, 17, 8.5));
            context.Pop();

            var center = new Point(9, 9);
            switch (badge)
            {
                case Badge.Idle:
                    DrawViewfinder(context);
                    context.DrawEllipse(Brushes.White, null, center, 3.4, 3.4);
                    context.DrawEllipse(Theme.Solid(Red), null, center, 2.4, 2.4);
                    break;
                case Badge.Recording:
                    context.DrawRoundedRectangle(Brushes.White, null, new Rect(5.5, 5.5, 7, 7), 1.5, 1.5);
                    break;
                case Badge.Paused:
                    context.DrawRoundedRectangle(Brushes.White, null, new Rect(5.5, 5, 2.5, 8), 1, 1);
                    context.DrawRoundedRectangle(Brushes.White, null, new Rect(10, 5, 2.5, 8), 1, 1);
                    break;
                case Badge.Selecting:
                    DrawViewfinder(context);
                    break;
                case Badge.Countdown:
                    var text = new FormattedText(value.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(Theme.Font, FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal), value > 9 ? 10.5 : 13, Brushes.White, 1);
                    context.DrawText(text, new Point(9 - text.Width / 2, 9 - text.Height / 2));
                    break;
                case Badge.Capturing:
                    Icon.Draw(context, IconKind.Camera, center, 11, Brushes.White);
                    break;
                default:
                    Icon.Draw(context, IconKind.Hourglass, center, 10, Brushes.White);
                    break;
            }
        }
        var bitmap = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void DrawViewfinder(DrawingContext context)
    {
        var pen = new Pen(Brushes.White, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        context.DrawGeometry(null, pen, Geometry.Parse("M3.9,7.1 V3.9 H7.1 M10.9,3.9 H14.1 V7.1 M14.1,10.9 V14.1 H10.9 M7.1,14.1 H3.9 V10.9"));
    }
}
