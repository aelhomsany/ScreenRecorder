using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScreenRecorder.Recording;
using Windows.Storage;

namespace ScreenRecorder.SmokeTest;

/// <summary>Screenshots and recordings of a window whose colors and movement are known.</summary>
internal static class CaptureTests
{
    public static readonly Color Background = Color.FromRgb(0x20, 0x60, 0xC0), Block = Color.FromRgb(0xE0, 0x40, 0x20);

    public static async Task Run(Report report)
    {
        var monitor = MonitorInfo.Primary();
        await report.Check("displays", () => Task.FromResult(string.Join("; ", MonitorInfo.All().Select(m => $"{m.Title} scale {m.Scale}"))));

        var window = TestWindow();
        window.Show();
        await Task.Delay(1000);
        var hwnd = Native.Handle(window);
        var frame = Native.VisibleFrame(hwnd);

        await report.Check("screenshot of the display", async () =>
        {
            var image = await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false);
            Save(image, report, "display.png");
            Report.Require(image.PixelWidth == monitor.Bounds.Width && image.PixelHeight == monitor.Bounds.Height, $"wrong size {image.PixelWidth}×{image.PixelHeight}");
            RequireColor(image, frame.X - monitor.Bounds.X + 20, frame.Bottom - monitor.Bounds.Y - 20, Background, 3);
            return $"{image.PixelWidth}×{image.PixelHeight}";
        });

        await report.Check("screenshot of a covered window", async () =>
        {
            var cover = new Window { Left = window.Left, Top = window.Top, Width = window.Width, Height = window.Height, Topmost = true, ShowActivated = false, WindowStyle = WindowStyle.None, Background = Brushes.Black };
            cover.Show();
            await Task.Delay(300);
            try
            {
                var image = await ScreenCapture.GrabAsync(CaptureTarget.Window(hwnd), showCursor: false);
                Save(image, report, "window.png");
                RequireColor(image, 20, image.PixelHeight - 20, Background, 3);
                return $"{image.PixelWidth}×{image.PixelHeight}";
            }
            finally { cover.Close(); }
        });

        await report.Check("own windows stay out of pictures", async () =>
        {
            Report.Require(Native.SetExcludedFromCapture(hwnd, true), "SetWindowDisplayAffinity failed");
            await Task.Delay(300);
            try
            {
                var image = await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false);
                var color = Pixel(image, frame.X - monitor.Bounds.X + 20, frame.Bottom - monitor.Bounds.Y - 20);
                Report.Require(Distance(color, Background) > 30, $"the window is still visible ({color})");
                return $"something else there: {color}";
            }
            finally { Native.SetExcludedFromCapture(hwnd, false); await Task.Delay(300); }
        });

        var area = frame.Offset(-monitor.Bounds.X, -monitor.Bounds.Y).Intersect(new(0, 0, monitor.Bounds.Width, monitor.Bounds.Height));
        await Record(report, "area with a pause", "area.mp4", new(CaptureTarget.Display(monitor), area, 60, VideoQuality.Balanced, false, true, false, true), pause: true);
        await Record(report, "display", "display.mp4", new(CaptureTarget.Display(monitor), null, 30, VideoQuality.Smaller, false, false, false, false), pause: false);
        await Record(report, "window, HEVC wanted", "window.mp4", new(CaptureTarget.Window(hwnd), null, 60, VideoQuality.High, true, true, true, true), pause: false);

        await report.Check("the recorded window closes", async () =>
        {
            var path = System.IO.Path.Combine(report.Folder, "closed.mp4");
            using var session = await RecordingSession.StartAsync(new(CaptureTarget.Window(hwnd), null, 30, VideoQuality.Balanced, false, false, false, true), path);
            var failed = new TaskCompletionSource<Exception>();
            session.Failed += error => failed.TrySetResult(error);
            await Task.Delay(1500);
            window.Close();
            Report.Require(await Task.WhenAny(failed.Task, Task.Delay(5000)) == failed.Task, "no notification");
            await session.FinishAsync();
            return $"\"{(await failed.Task).Message}\", kept {await Duration(path):0.00} s";
        });
    }

    private static Task Record(Report report, string name, string file, RecordingOptions options, bool pause) => report.Check($"recording: {name}", async () =>
    {
        var path = System.IO.Path.Combine(report.Folder, file);
        using var session = await RecordingSession.StartAsync(options, path);
        await Task.Delay(2500);
        if (pause)
        {
            await session.PauseAsync();
            await Task.Delay(1500);
            await session.ResumeAsync();
            await Task.Delay(2000);
        }
        var expected = session.Position.TotalSeconds;
        await session.FinishAsync();
        var duration = await Duration(path);
        Report.Require(Math.Abs(duration - expected) < 0.3, $"it lasts {duration:0.00} s instead of {expected:0.00} s");
        var rate = session.FrameCount / duration;
        Report.Require(rate <= options.Fps * 1.1, $"{rate:0} pictures per second instead of {options.Fps}");
        if (options.Target.IsWindow)
        {
            var frame = Native.VisibleFrame(options.Target.Handle);
            Report.Require(Math.Abs(session.Size.Width - frame.Width) < 2 && Math.Abs(session.Size.Height - frame.Height) < 2, $"{session.Size} instead of {frame.Width}×{frame.Height}");
        }
        return $"{session.Size.Width}×{session.Size.Height}, {duration:0.00} s at {rate:0} fps, {new FileInfo(path).Length / 1024} KB, {session.Encoder}";
    });

    public static async Task<double> Duration(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        return (await file.Properties.GetVideoPropertiesAsync()).Duration.TotalSeconds;
    }

    /// <summary>A block going from left to right every 2 seconds.</summary>
    public static Window TestWindow()
    {
        var block = new Rectangle { Width = 80, Height = 80, Fill = new SolidColorBrush(Block) };
        var canvas = new Canvas { Background = new SolidColorBrush(Background), Children = { block } };
        Canvas.SetTop(block, 100);
        block.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(0, 420, TimeSpan.FromSeconds(2)) { RepeatBehavior = RepeatBehavior.Forever });
        return new Window { Title = "Smoke test", Left = 100, Top = 100, Width = 500, Height = 360, Topmost = true, Content = canvas };
    }

    public static void Save(BitmapSource image, Report report, string name)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using var file = File.Create(System.IO.Path.Combine(report.Folder, name));
        encoder.Save(file);
    }

    public static Color Pixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    public static int Distance(Color a, Color b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static void RequireColor(BitmapSource image, int x, int y, Color expected, int tolerance)
    {
        var color = Pixel(image, x, y);
        Report.Require(Distance(color, expected) <= tolerance, $"pixel {x},{y} is {color} instead of {expected}");
    }
}
