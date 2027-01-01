using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace ScreenRecorder.UI;

public sealed record CameraInfo(string Id, string Name);

/// <summary>A round, draggable, always-on-top camera picture. Being on the screen is what puts it in the recording.</summary>
internal sealed class CameraBubble(Settings settings)
{
    private readonly SemaphoreSlim turn = new(1, 1); // starting and stopping a camera take a moment; one at a time
    private BubbleWindow? window;
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private int drawing;

    public string? ActiveCamera { get; private set; }

    public static async Task<IReadOnlyList<CameraInfo>> AvailableCameras()
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return devices.Where(device => device.IsEnabled).Select(device => new CameraInfo(device.Id, device.Name)).ToList();
        }
        catch (Exception error)
        {
            Log.Error("Listing cameras", error);
            return [];
        }
    }

    /// <summary>Shows the chosen camera, or the first one if that isn't connected.</summary>
    public async Task Show(string? cameraId)
    {
        await turn.WaitAsync();
        try
        {
            var cameras = await AvailableCameras();
            var camera = cameras.FirstOrDefault(c => c.Id == cameraId) ?? cameras.FirstOrDefault()
                ?? throw new InvalidOperationException("No camera found. Connect one and try again.");
            if (camera.Id != ActiveCamera || reader == null)
            {
                await StopCamera();
                try { await StartCamera(camera); }
                catch (UnauthorizedAccessException)
                {
                    await StopCamera();
                    throw new UnauthorizedAccessException("Camera access is off. Turn on “Let desktop apps access your camera” in Settings → Privacy & security → Camera.");
                }
                catch (Exception error)
                {
                    Log.Error($"Starting {camera.Name}", error);
                    await StopCamera();
                    throw new InvalidOperationException("That camera couldn’t be started. It may be in use by another app.");
                }
            }
            if (window == null)
            {
                window = new BubbleWindow(settings);
                window.ShowAt(SavedFrame());
            }
            window.Show();
            Native.BringToTop(window);
        }
        finally { turn.Release(); }
    }

    public async Task Hide()
    {
        window?.Hide();
        await turn.WaitAsync();
        try { await StopCamera(); }
        finally { turn.Release(); }
    }

    private async Task StartCamera(CameraInfo camera)
    {
        capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings
        {
            VideoDeviceId = camera.Id, StreamingCaptureMode = StreamingCaptureMode.Video,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu, SharingMode = MediaCaptureSharingMode.ExclusiveControl,
        });
        var source = capture.FrameSources.Values.Where(source => source.Info.SourceKind == MediaFrameSourceKind.Color)
            .OrderBy(source => source.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1).FirstOrDefault()
            ?? throw new InvalidOperationException("The camera has no color picture.");
        // 720p is plenty for a bubble this small; prefer a smooth picture over a bigger one.
        var format = source.SupportedFormats.Where(format => format.VideoFormat.Width >= 480)
            .OrderBy(format => Rate(format) >= 24 ? 0 : 1)
            .ThenBy(format => Math.Abs((int)format.VideoFormat.Height - 720))
            .ThenByDescending(Rate).FirstOrDefault();
        if (format != null) await source.SetFormatAsync(format);
        reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        reader.FrameArrived += FrameArrived;
        var status = await reader.StartAsync();
        if (status != MediaFrameReaderStartStatus.Success) throw new InvalidOperationException($"The camera didn't start: {status}");
        ActiveCamera = camera.Id;
    }

    private static double Rate(MediaFrameFormat format) =>
        format.FrameRate is { Denominator: > 0 } rate ? (double)rate.Numerator / rate.Denominator : 0;

    private async Task StopCamera()
    {
        var (oldReader, oldCapture) = (reader, capture);
        (reader, capture, ActiveCamera) = (null, null, null);
        if (oldReader != null)
        {
            oldReader.FrameArrived -= FrameArrived;
            try { await oldReader.StopAsync(); }
            catch (Exception error) { Log.Error("Stopping the camera", error); }
            oldReader.Dispose();
        }
        oldCapture?.Dispose();
    }

    private void FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (window is not { } target || Interlocked.Exchange(ref drawing, 1) == 1) return; // still busy with the last one
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            using var original = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (original == null) { drawing = 0; return; }
            using var picture = SoftwareBitmap.Convert(original, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var (width, height) = (picture.PixelWidth, picture.PixelHeight);
            var pixels = new byte[width * height * 4];
            picture.CopyToBuffer(pixels.AsBuffer());
            target.Dispatcher.BeginInvoke(() =>
            {
                target.Draw(pixels, width, height);
                drawing = 0;
            });
        }
        catch (Exception error)
        {
            drawing = 0;
            Log.Error("Camera picture", error);
        }
    }

    // MARK: Size and position

    private PixelRect SavedFrame()
    {
        if (settings.BubbleX is { } x && settings.BubbleY is { } y)
        {
            var side = Side(MonitorInfo.At(new(x, y, 1, 1)));
            var saved = new PixelRect(x, y, side, side);
            // Only if it's still on a connected display.
            if (MonitorInfo.All().Any(monitor => !monitor.Bounds.Intersect(saved).IsEmpty)) return saved;
        }
        var main = MonitorInfo.Primary();
        var (size, inset) = (Side(main), (int)(40 * main.Scale));
        return new(main.WorkArea.X + inset, main.WorkArea.Bottom - inset - size, size, size);
    }

    private int Side(MonitorInfo monitor) => (int)((int)settings.BubbleSize * monitor.Scale);

    /// <summary>Grows or shrinks around the middle, so it stays where it was put.</summary>
    public void ApplySize()
    {
        if (window == null) return;
        var old = window.Frame;
        var side = Side(MonitorInfo.At(old));
        Native.Place(window, new(old.MidX - side / 2, old.MidY - side / 2, side, side));
    }

    /// <summary>If it isn't fully inside the area, tucks it into the bottom-left corner.</summary>
    public void KeepInside(PixelRect area)
    {
        if (window is not { IsVisible: true } || area.Contains(window.Frame)) return;
        var side = window.Frame.Width;
        var inset = (int)(16 * MonitorInfo.At(area).Scale);
        if (area.Width < side + inset * 2 || area.Height < side + inset * 2) return;
        Native.MoveTo(window, area.X + inset, area.Bottom - inset - side);
    }

    public void SetExcluded(bool excluded)
    {
        if (window != null) Native.SetExcludedFromCapture(Native.Handle(window), excluded);
    }

    internal sealed class BubbleWindow : OverlayWindow
    {
        private readonly ImageBrush brush = new() { Stretch = Stretch.UniformToFill, RelativeTransform = new ScaleTransform(-1, 1, 0.5, 0.5) }; // like a mirror
        private WriteableBitmap? bitmap;

        public BubbleWindow(Settings settings) : base(recorded: true)
        {
            Title = "Camera";
            Cursor = System.Windows.Input.Cursors.SizeAll;
            Content = new System.Windows.Controls.Grid
            {
                Children =
                {
                    new Ellipse { Fill = Brushes.Black },
                    new Ellipse { Fill = brush, Stroke = Theme.Solid(Color.FromArgb(0xE6, 255, 255, 255)), StrokeThickness = 3 },
                },
            };
            MakeDraggable(() =>
            {
                var frame = Frame;
                (settings.BubbleX, settings.BubbleY) = (frame.X, frame.Y);
            });
        }

        public void Draw(byte[] pixels, int width, int height)
        {
            if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
            {
                bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                brush.ImageSource = bitmap;
            }
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        }
    }
}
