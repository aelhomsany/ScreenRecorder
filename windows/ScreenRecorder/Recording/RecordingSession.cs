using Vortice.Direct3D11;
using Windows.Graphics.Capture;

namespace ScreenRecorder.Recording;

/// <summary>`Crop` is the part of a display to record, in pixels; null records all of the target.</summary>
public sealed record RecordingOptions(
    CaptureTarget Target, PixelRect? Crop, int Fps, VideoQuality Quality, bool Hevc,
    bool SystemAudio, bool Microphone, bool ShowCursor);

/// <summary>
/// One recording, from start to stop. Pausing really stops the capture; the file stays open and its clock
/// stands still, so there's a single MP4 with the pauses cut out.
/// </summary>
internal sealed class RecordingSession : IDisposable
{
    /// <summary>A still screen sends no frames. Repeating the last one this often keeps the video easy to seek in.</summary>
    private const long RepeatInterval = 5_000_000;

    private readonly RecordingOptions options;
    private readonly GraphicsDevice device;
    private readonly MovieWriter writer;
    private readonly AudioRecorder? audio;
    private readonly Timeline timeline = new();
    private readonly Thread encoder;
    private readonly long frameDuration;

    // Shared with the capture callback and the encoder thread.
    private readonly object gate = new();
    private ScreenCapture? capture;
    private Picture? pending, current;
    private TaskCompletionSource? firstFrame;
    private bool stopping, failed;
    private long lastTime = -1; // the last frame's timestamp
    private long nextDue;       // when the frame rate allows the next one
    private int dropped, written;

    /// <summary>Raised once, on a background thread, if the recording can't go on (e.g. the window was closed).</summary>
    public event Action<Exception>? Failed;

    public string Encoder => writer.Encoder;
    public string Path => writer.Path;
    public TimeSpan Position => TimeSpan.FromTicks(timeline.Position);
    public (int Width, int Height) Size { get; }

    private RecordingSession(RecordingOptions options, string path)
    {
        this.options = options;
        frameDuration = 10_000_000 / options.Fps;
        device = new GraphicsDevice();
        try
        {
            capture = NewCapture();
            // The capture's own first size for a window can include its invisible resize borders.
            var frame = options.Target.IsWindow ? Native.VisibleFrame(options.Target.Handle) : default;
            var source = options.Crop ?? (frame.IsEmpty ? new PixelRect(0, 0, capture.Size.Width, capture.Size.Height) : frame);
            Size = VideoQualityExtensions.OutputSize(source.Width, source.Height);
            var hasAudio = options.SystemAudio || options.Microphone;
            writer = MovieWriter.Create(device, path, Size.Width, Size.Height, options.Fps, options.Quality, options.Hevc, hasAudio);
            if (hasAudio)
            {
                audio = new AudioRecorder(timeline, writer, options.SystemAudio, options.Microphone);
                audio.Failed += Fail;
            }
        }
        catch
        {
            capture?.Dispose();
            writer?.Dispose();
            device.Dispose();
            throw;
        }
        encoder = new Thread(Encode) { IsBackground = true, Name = "Video encoder", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Starts recording to `path`. Returns once the first picture is in.</summary>
    public static Task<RecordingSession> StartAsync(RecordingOptions options, string path) => Task.Run(async () =>
    {
        var session = new RecordingSession(options, path);
        try
        {
            session.audio?.Start();
            session.encoder.Start();
            await session.BeginSegment();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    });

    private ScreenCapture NewCapture()
    {
        ScreenCapture? created = null;
        created = new ScreenCapture(device, options.Target, options.ShowCursor, frame => OnFrame(created, frame));
        created.Closed += () =>
        {
            bool isCurrent;
            lock (gate) isCurrent = capture == created;
            if (isCurrent) Fail(new InvalidOperationException(options.Target.IsWindow ? "the window was closed." : "the display was disconnected."));
        };
        return created;
    }

    private async Task BeginSegment()
    {
        Task arrived;
        lock (gate)
        {
            firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            arrived = firstFrame.Task;
        }
        capture!.Start();
        if (await Task.WhenAny(arrived, Task.Delay(5000)) != arrived)
            throw new TimeoutException("Windows didn't provide a picture of the screen.");
        await arrived;
    }

    // MARK: Pausing

    public Task PauseAsync() => Task.Run(() =>
    {
        ScreenCapture? old;
        lock (gate)
        {
            timeline.Pause(Timeline.Now);
            (old, capture) = (capture, null);
            pending?.Dispose();
            pending = null;
        }
        old?.Dispose();
        audio?.Flush(timeline.Position);
    });

    public Task ResumeAsync() => Task.Run(async () =>
    {
        // The target can be gone by now; that throws before anything changes.
        var next = NewCapture();
        lock (gate) capture = next;
        try { await BeginSegment(); }
        catch
        {
            lock (gate) capture = null;
            next.Dispose();
            throw;
        }
    });

    // MARK: Video

    private void OnFrame(ScreenCapture? sender, Direct3D11CaptureFrame frame)
    {
        lock (gate)
        {
            if (stopping || sender == null || sender != capture)
            {
                frame.Dispose();
                return;
            }
            pending?.Dispose();
            pending = new Picture(frame);
            // The clock starts with the first picture, so there's no black or frozen start.
            timeline.Start(Timeline.Now);
            firstFrame?.TrySetResult();
            Monitor.Pulse(gate);
        }
    }

    private void Encode()
    {
        Native.timeBeginPeriod(1);
        try
        {
            while (true)
            {
                Picture picture;
                long time;
                lock (gate)
                {
                    while (true)
                    {
                        if (stopping) return;
                        if (!timeline.IsRunning || (pending == null && current == null))
                        {
                            Monitor.Wait(gate);
                            continue;
                        }
                        var due = lastTime < 0 ? 0 : pending != null ? nextDue : lastTime + RepeatInterval;
                        var wait = due - timeline.Position;
                        if (wait <= 0) break;
                        Monitor.Wait(gate, (int)Math.Clamp(wait / 10_000, 1, 500));
                    }
                    time = timeline.Position;
                    // Steady steps keep the average at the chosen rate; after a gap they start over.
                    nextDue = time < nextDue + frameDuration ? nextDue + frameDuration : time + frameDuration * 3 / 4;
                    if (pending != null)
                    {
                        // Use the moment the picture was on screen rather than when we got to it.
                        var shown = timeline.Map(pending.Time) ?? time;
                        time = Math.Clamp(shown, lastTime < 0 ? 0 : Math.Min(time, lastTime + frameDuration / 2), time);
                        if (lastTime < 0) time = 0;
                        current?.Dispose();
                        (current, pending) = (pending, null);
                    }
                    picture = current!;
                }
                Write(picture, time);

                // Windows doesn't reliably say that a captured window is gone; its last picture would go on forever.
                if (options.Target.IsWindow && !Native.IsWindow(options.Target.Handle)) throw new InvalidOperationException("the window was closed.");
            }
        }
        catch (Exception error) { Fail(error); }
        finally { Native.timeEndPeriod(1); }
    }

    private void Write(Picture picture, long time)
    {
        // Clamped in case the display's resolution changed since the area was picked.
        var source = options.Crop?.Intersect(picture.Content) ?? picture.Content;
        if (source.IsEmpty) source = picture.Content;
        if (writer.WriteVideo(picture.Texture, source, time, frameDuration)) written++; else dropped++;
        lastTime = time;
    }

    /// <summary>A captured frame and its texture. Windows doesn't draw into the texture again until this is disposed.</summary>
    private sealed class Picture(Direct3D11CaptureFrame frame) : IDisposable
    {
        public ID3D11Texture2D Texture { get; } = GraphicsDevice.TextureOf(frame.Surface);
        public PixelRect Content { get; } = new(0, 0, frame.ContentSize.Width, frame.ContentSize.Height);
        /// <summary>When it was on screen, on the performance counter's clock.</summary>
        public long Time { get; } = frame.SystemRelativeTime.Ticks;

        public void Dispose()
        {
            Texture.Dispose();
            frame.Dispose();
        }
    }

    private void Fail(Exception error)
    {
        lock (gate)
        {
            if (failed || stopping) return;
            failed = true;
        }
        Log.Error("Recording stopped", error);
        Failed?.Invoke(error);
    }

    // MARK: Finishing

    /// <summary>Ends the recording and completes the file. Throws if there's nothing usable in it.</summary>
    public int FrameCount => written;

    public Task FinishAsync() => Task.Run(() =>
    {
        StopCapturing();
        if (written == 0) throw new InvalidOperationException("no video was saved.");
        var end = timeline.Position;
        // Hold the last picture until the moment it was stopped, so a still screen at the end isn't cut short.
        if (current != null && end - frameDuration > lastTime) Write(current, end - frameDuration);
        audio?.Flush(end);
        writer.Finish();
        Log.Info($"Recorded {TimeSpan.FromTicks(end):hh\\:mm\\:ss\\.ff}: {Size.Width}×{Size.Height} @ {options.Fps} fps, {Encoder}, {written} frames, {dropped} dropped");
    });

    private void StopCapturing()
    {
        ScreenCapture? old;
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            timeline.Pause(Timeline.Now);
            (old, capture) = (capture, null);
            Monitor.PulseAll(gate);
        }
        old?.Dispose();
        if (encoder.IsAlive && Thread.CurrentThread != encoder) encoder.Join();
    }

    /// <summary>Without FinishAsync first, this leaves an unusable file behind for the caller to delete.</summary>
    public void Dispose()
    {
        StopCapturing();
        audio?.Dispose();
        pending?.Dispose();
        current?.Dispose();
        (pending, current) = (null, null);
        writer.Dispose();
        device.Dispose();
    }
}
