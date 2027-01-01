using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ScreenRecorder.Recording;

/// <summary>
/// Records what the PC is playing and/or the microphone and mixes them into one stereo track, so every
/// player hears both. Packets are placed by their timestamp, and gaps (nothing playing) become silence.
/// </summary>
internal sealed class AudioRecorder : IDisposable
{
    /// <summary>How long to wait for late packets before mixing a stretch.</summary>
    private const long Latency = 2_500_000;
    private const int BlockFrames = 1024;

    private readonly Timeline timeline;
    private readonly MovieWriter writer;
    private readonly List<AudioInput> inputs = [];
    private readonly Thread mixer;
    private readonly Lock gate = new();
    private readonly float[] mix = new float[BlockFrames * 2];
    private readonly short[] output = new short[BlockFrames * 2];
    private volatile bool stopping;
    private long mixedFrames;

    public event Action<Exception>? Failed;

    public AudioRecorder(Timeline timeline, MovieWriter writer, bool systemAudio, bool microphone)
    {
        this.timeline = timeline;
        this.writer = writer;
        if (systemAudio) inputs.Add(new AudioInput(DataFlow.Render, timeline));
        if (microphone) inputs.Add(new AudioInput(DataFlow.Capture, timeline));
        mixer = new Thread(Run) { IsBackground = true, Name = "Audio mixer", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Throws if the microphone can't be used at all.</summary>
    public static void CheckMicrophone()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console)) throw new InvalidOperationException("No microphone is connected");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        using var client = device.AudioClient;
        AudioInput.Initialize(client, DataFlow.Capture);
    }

    public void Start()
    {
        inputs.ForEach(input => input.Start());
        mixer.Start();
    }

    private void Run()
    {
        try
        {
            while (!stopping)
            {
                Thread.Sleep(20);
                MixUpTo(timeline.Position - Latency);
            }
        }
        catch (Exception error) { Failed?.Invoke(error); }
    }

    /// <summary>Writes everything up to `time`. Called when pausing or stopping, so no sound is left behind.</summary>
    public void Flush(long time) => MixUpTo(time, partialBlock: true);

    private void MixUpTo(long time, bool partialBlock = false)
    {
        lock (gate)
        {
            var target = time * MovieWriter.SampleRate / 10_000_000;
            while (target - mixedFrames >= (partialBlock ? 1 : BlockFrames))
            {
                var frames = (int)Math.Min(BlockFrames, target - mixedFrames);
                var block = mix.AsSpan(0, frames * 2);
                block.Clear();
                foreach (var input in inputs) input.AddTo(block, mixedFrames);
                for (var i = 0; i < block.Length; i++) output[i] = (short)(Math.Clamp(block[i], -1f, 1f) * short.MaxValue);
                writer.WriteAudio(output.AsSpan(0, block.Length), mixedFrames * 10_000_000 / MovieWriter.SampleRate);
                mixedFrames += frames;
            }
        }
    }

    public void Dispose()
    {
        stopping = true;
        if (mixer.IsAlive) mixer.Join(1000);
        inputs.ForEach(input => input.Dispose());
    }
}

/// <summary>One WASAPI source (speaker loopback or microphone), kept in a ring buffer indexed by recording time.</summary>
internal sealed class AudioInput : IDisposable
{
    private const int RingFrames = MovieWriter.SampleRate * 8;
    /// <summary>Packets this close to where the last one ended are treated as continuous, so clock jitter makes no clicks.</summary>
    private const int Tolerance = MovieWriter.SampleRate / 50;

    private readonly DataFlow flow;
    private readonly Timeline timeline;
    private readonly Thread thread;
    private readonly Lock gate = new();
    private readonly float[] ring = new float[RingFrames * 2];
    private volatile bool stopping;
    private long nextFrame = -1;

    public AudioInput(DataFlow flow, Timeline timeline)
    {
        this.flow = flow;
        this.timeline = timeline;
        thread = new Thread(Run) { IsBackground = true, Name = $"Audio {flow}", Priority = ThreadPriority.Highest };
    }

    public void Start() => thread.Start();

    /// <summary>Opens the device as 48 kHz stereo float; Windows converts from whatever it really uses.</summary>
    public static void Initialize(AudioClient client, DataFlow flow)
    {
        var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
        if (flow == DataFlow.Render) flags |= AudioClientStreamFlags.Loopback;
        client.Initialize(AudioClientShareMode.Shared, flags, 2_000_000, 0, WaveFormat.CreateIeeeFloatWaveFormat(MovieWriter.SampleRate, 2), Guid.Empty);
    }

    private void Run()
    {
        string? lastError = null;
        while (!stopping)
        {
            // Reopened when the device is unplugged or another one becomes the default.
            try { Capture(); }
            catch (Exception error) when (!stopping)
            {
                if (error.Message != lastError) Log.Info($"Audio ({flow}) isn't available: {error.Message}");
                lastError = error.Message;
                Thread.Sleep(500);
            }
            catch (Exception) { }
        }
    }

    private void Capture()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Console);
        using var client = device.AudioClient;
        Initialize(client, flow);
        using var capture = client.AudioCaptureClient;
        client.Start();
        Log.Info($"Audio ({flow}): {device.FriendlyName}");
        try
        {
            for (var polls = 1; !stopping; polls++)
            {
                Thread.Sleep(10);
                while (capture.GetNextPacketSize() > 0)
                {
                    var data = capture.GetBuffer(out var frames, out var flags, out _, out var time);
                    if (flags.HasFlag(AudioClientBufferFlags.TimestampError) || time == 0) time = Timeline.Now - frames * 10_000_000L / MovieWriter.SampleRate;
                    Store(data, frames, flags.HasFlag(AudioClientBufferFlags.Silent), time);
                    capture.ReleaseBuffer(frames);
                }
                if (polls % 100 == 0)
                {
                    using var current = enumerator.GetDefaultAudioEndpoint(flow, Role.Console);
                    if (current.ID != device.ID) return;
                }
            }
        }
        finally { client.Stop(); }
    }

    internal unsafe void Store(nint data, int frames, bool silent, long time)
    {
        if (timeline.Map(time) is not { } position || position < 0)
        {
            nextFrame = -1;
            return;
        }
        var start = position * MovieWriter.SampleRate / 10_000_000;
        lock (gate)
        {
            if (nextFrame >= 0 && Math.Abs(start - nextFrame) < Tolerance) start = nextFrame;
            nextFrame = start + frames;
            if (silent || frames > RingFrames) return;
            var samples = new ReadOnlySpan<float>((void*)data, frames * 2);
            var offset = (int)(start % RingFrames) * 2;
            var first = Math.Min(samples.Length, ring.Length - offset);
            samples[..first].CopyTo(ring.AsSpan(offset));
            samples[first..].CopyTo(ring);
        }
    }

    /// <summary>Adds the stretch starting at `frame` to `block` and clears it, so it isn't heard again when the ring wraps.</summary>
    public void AddTo(Span<float> block, long frame)
    {
        lock (gate)
        {
            var index = (int)(frame % RingFrames) * 2;
            for (var i = 0; i < block.Length; i++)
            {
                block[i] += ring[index];
                ring[index] = 0;
                if (++index == ring.Length) index = 0;
            }
        }
    }

    public void Dispose()
    {
        stopping = true;
        if (thread.IsAlive) thread.Join(1000);
    }
}
