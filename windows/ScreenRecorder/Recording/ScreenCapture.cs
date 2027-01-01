using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using WinRT;

namespace ScreenRecorder.Recording;

/// <summary>What to capture: a whole display or a single window (even when it's covered by others).</summary>
public readonly record struct CaptureTarget(nint Handle, bool IsWindow)
{
    public static CaptureTarget Display(MonitorInfo monitor) => new(monitor.Handle, false);
    public static CaptureTarget Window(nint hwnd) => new(hwnd, true);
}

/// <summary>Streams frames of a display or window with Windows.Graphics.Capture.</summary>
internal sealed class ScreenCapture : IDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const string SessionType = "Windows.Graphics.Capture.GraphicsCaptureSession";

    private readonly GraphicsDevice device;
    private readonly GraphicsCaptureItem item;
    private readonly Direct3D11CaptureFramePool pool;
    private readonly GraphicsCaptureSession session;
    private readonly Action<Direct3D11CaptureFrame> onFrame;
    private readonly Lock gate = new();
    private SizeInt32 poolSize;
    private bool disposed;

    /// <summary>The window was closed or the display disconnected.</summary>
    public event Action? Closed;

    public static bool IsSupported => GraphicsCaptureSession.IsSupported();

    /// <summary>`onFrame` runs on a background thread and owns (must dispose) the frame it gets.</summary>
    public ScreenCapture(GraphicsDevice device, CaptureTarget target, bool showCursor, Action<Direct3D11CaptureFrame> onFrame)
    {
        this.device = device;
        this.onFrame = onFrame;
        item = CreateItem(target);
        item.Closed += (_, _) => Closed?.Invoke();
        poolSize = item.Size;
        // One frame is kept as "the current picture", one may be waiting and one being encoded.
        pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device.WinRTDevice, Format, 4, poolSize);
        pool.FrameArrived += FrameArrived;
        session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = showCursor;
        // Windows 11 can hide the yellow outline it draws around what's being captured.
        if (ApiInformation.IsPropertyPresent(SessionType, "IsBorderRequired"))
        {
#pragma warning disable CA1416 // just checked
            try { session.IsBorderRequired = false; }
#pragma warning restore CA1416
            catch (Exception error) { Log.Info($"The capture outline can't be hidden: {error.Message}"); }
        }
    }

    public SizeInt32 Size => item.Size;

    public void Start() => session.StartCapture();

    private void FrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        Direct3D11CaptureFrame? frame;
        lock (gate)
        {
            if (disposed) return;
            frame = sender.TryGetNextFrame();
            if (frame == null) return;
            // The window was resized, or the display's resolution changed.
            var size = frame.ContentSize;
            if (size.Width > 0 && size.Height > 0 && (size.Width != poolSize.Width || size.Height != poolSize.Height))
            {
                poolSize = size;
                sender.Recreate(device.WinRTDevice, Format, 4, size);
            }
        }
        onFrame(frame);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        pool.FrameArrived -= FrameArrived;
        session.Dispose();
        pool.Dispose();
    }

    // MARK: Single pictures

    /// <summary>Takes one picture of the target at full resolution.</summary>
    public static Task<BitmapSource> GrabAsync(CaptureTarget target, bool showCursor) => Task.Run(async () =>
    {
        using var device = new GraphicsDevice();
        var first = new TaskCompletionSource<Direct3D11CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new ScreenCapture(device, target, showCursor, frame =>
        {
            if (!first.TrySetResult(frame)) frame.Dispose();
        });
        capture.Start();
        if (await Task.WhenAny(first.Task, Task.Delay(3000)) != first.Task && !first.TrySetCanceled())
        {
            // The frame arrived just as we gave up; use it after all.
        }
        if (first.Task.IsCanceled) throw new TimeoutException("Windows didn't provide a picture of the screen.");
        using var frame = await first.Task;
        return ReadBack(device, frame, opaque: !target.IsWindow);
    });

    private static BitmapSource ReadBack(GraphicsDevice device, Direct3D11CaptureFrame frame, bool opaque)
    {
        using var texture = GraphicsDevice.TextureOf(frame.Surface);
        var description = texture.Description;
        var width = Math.Min((int)description.Width, frame.ContentSize.Width);
        var height = Math.Min((int)description.Height, frame.ContentSize.Height);
        description.Usage = ResourceUsage.Staging;
        description.BindFlags = BindFlags.None;
        description.CPUAccessFlags = CpuAccessFlags.Read;
        description.MiscFlags = ResourceOptionFlags.None;
        using var staging = device.Device.CreateTexture2D(in description);
        device.Context.CopyResource(staging, texture);
        var map = device.Context.Map(staging, 0, MapMode.Read);
        try
        {
            var stride = (int)map.RowPitch;
            var bitmap = BitmapSource.Create(width, height, 96, 96, opaque ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null,
                map.DataPointer, stride * (height - 1) + width * 4, stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally { device.Context.Unmap(staging, 0); }
    }

    // MARK: Creating the capture item

    private static GraphicsCaptureItem CreateItem(CaptureTarget target)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var id = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); // IGraphicsCaptureItem
        var pointer = target.IsWindow ? interop.CreateForWindow(target.Handle, ref id) : interop.CreateForMonitor(target.Handle, ref id);
        try { return GraphicsCaptureItem.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, [In] ref Guid iid);
        nint CreateForMonitor(nint monitor, [In] ref Guid iid);
    }
}
