using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using static Vortice.MediaFoundation.MediaFactory;

namespace ScreenRecorder.Recording;

/// <summary>Writes H.264/HEVC video and one AAC track to an MP4 with Media Foundation. All times are in 100 ns units.</summary>
internal sealed class MovieWriter : IDisposable
{
    public const int SampleRate = 48_000;

    private readonly IMFDXGIDeviceManager manager;
    private readonly IMFSinkWriter writer;
    private readonly IMFVideoSampleAllocatorEx frames;
    private readonly FrameConverter converter;
    private readonly Lock gate = new();
    private readonly int videoStream, audioStream = -1;
    private bool finished;

    /// <summary>What's really being used, e.g. "HEVC (hardware)".</summary>
    public string Encoder { get; }
    public string Path { get; }

    private sealed record Attempt(bool Hevc, bool Hardware)
    {
        public override string ToString() => $"{(Hevc ? "HEVC" : "H.264")} ({(Hardware ? "hardware" : "software")})";
    }

    private MovieWriter(GraphicsDevice device, string path, int width, int height, int fps, VideoQuality quality, bool audio, Attempt attempt)
    {
        Path = path;
        Encoder = attempt.ToString();
        try
        {
            manager = MFCreateDXGIDeviceManager();
            manager.ResetDevice(device.Device).CheckError();

            using var options = MFCreateAttributes(4);
            options.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, attempt.Hardware ? 1u : 0u).CheckError();
            // Never make capture wait for the encoder; the frame pool below limits how far it can fall behind.
            options.Set(SinkWriterAttributeKeys.DisableThrottling, 1u).CheckError();
            options.Set(SinkWriterAttributeKeys.D3DManager, (IUnknown)manager).CheckError();
            writer = MFCreateSinkWriterFromURL(path, null!, options);

            var bitrate = quality.Bitrate(width, height, fps, attempt.Hevc);
            using (var output = VideoType(attempt.Hevc ? VideoFormatGuids.Hevc : VideoFormatGuids.H264, width, height, fps))
            {
                output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate).CheckError();
                output.Set(Keys.Profile, attempt.Hevc ? 1u : 100u).CheckError(); // Main / High
                videoStream = writer.AddStream(output);
            }
            using (var input = VideoType(VideoFormatGuids.NV12, width, height, fps))
            {
                SetVideoInput(input, bitrate, fps);

                // The pictures handed to the encoder. They're reused once it's done with them.
                frames = new IMFVideoSampleAllocatorEx(MFCreateVideoSampleAllocatorEx(typeof(IMFVideoSampleAllocatorEx).GUID));
                frames.SetDirectXManager(manager);
                using var pool = MFCreateAttributes(2);
                pool.Set(Keys.PoolBindFlags, (uint)(BindFlags.RenderTarget | BindFlags.ShaderResource)).CheckError();
                pool.Set(Keys.PoolUsage, (uint)ResourceUsage.Default).CheckError();
                frames.InitializeSampleAllocatorEx(4, 24, pool, input);
            }
            if (audio) audioStream = AddAudio();
            converter = new FrameConverter(device, width, height);
            writer.BeginWriting();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Opens the file with the best encoder this PC has: HEVC if wanted, then H.264, in hardware before software.</summary>
    public static MovieWriter Create(GraphicsDevice device, string path, int width, int height, int fps, VideoQuality quality, bool hevc, bool audio)
    {
        MFStartup().CheckError();
        List<Attempt> attempts = [new(false, true), new(false, false)];
        if (hevc) attempts.Insert(0, new(true, true));

        Exception? last = null;
        foreach (var attempt in attempts)
        {
            try { return new MovieWriter(device, path, width, height, fps, quality, audio, attempt); }
            catch (Exception error)
            {
                Log.Info($"{attempt} at {width}×{height} isn't available: {error.Message}");
                last = error;
                try { File.Delete(path); } catch (IOException) { }
            }
        }
        throw new InvalidOperationException("This PC can't encode video with these settings.", last);
    }

    private static IMFMediaType VideoType(Guid format, int width, int height, int fps)
    {
        var type = MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        type.Set(MediaTypeAttributeKeys.Subtype, format).CheckError();
        type.Set(Keys.InterlaceMode, 2u).CheckError(); // progressive
        MFSetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height).CheckError();
        MFSetAttributeRatio(type, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1).CheckError();
        MFSetAttributeRatio(type, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1).CheckError();
        // BT.709, video range: what FrameConverter makes.
        type.Set(Keys.Primaries, 2u).CheckError();
        type.Set(Keys.TransferFunction, 5u).CheckError();
        type.Set(Keys.YuvMatrix, 1u).CheckError();
        type.Set(Keys.NominalRange, 2u).CheckError();
        return type;
    }

    private void SetVideoInput(IMFMediaType input, int bitrate, int fps)
    {
        using var encoding = MFCreateAttributes(3);
        // Spend bits only when something moves, and put a seek point every 2 seconds.
        encoding.Set(Keys.RateControlMode, 2u).CheckError(); // unconstrained VBR
        encoding.Set(Keys.MeanBitRate, (uint)bitrate).CheckError();
        encoding.Set(Keys.GopSize, (uint)fps * 2).CheckError();
        try { writer.SetInputMediaType(videoStream, input, encoding); }
        catch (SharpGenException error)
        {
            Log.Info($"{Encoder} doesn't take our tuning, using its defaults: {error.Message}");
            writer.SetInputMediaType(videoStream, input, null!);
        }
    }

    private int AddAudio()
    {
        using var output = AudioType(AudioFormatGuids.Aac);
        output.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, 20_000u).CheckError(); // 160 kbps
        var stream = writer.AddStream(output);
        using var input = AudioType(AudioFormatGuids.Pcm);
        input.Set(MediaTypeAttributeKeys.AudioBlockAlignment, 4u).CheckError();
        input.Set(MediaTypeAttributeKeys.AudioAvgBytesPerSecond, (uint)SampleRate * 4).CheckError();
        writer.SetInputMediaType(stream, input, null!);
        return stream;
    }

    private static IMFMediaType AudioType(Guid format)
    {
        var type = MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Audio).CheckError();
        type.Set(MediaTypeAttributeKeys.Subtype, format).CheckError();
        type.Set(MediaTypeAttributeKeys.AudioSamplesPerSecond, (uint)SampleRate).CheckError();
        type.Set(MediaTypeAttributeKeys.AudioNumChannels, 2u).CheckError();
        type.Set(MediaTypeAttributeKeys.AudioBitsPerSample, 16u).CheckError();
        return type;
    }

    /// <summary>Returns false if the encoder is too far behind, so this frame was dropped.</summary>
    public bool WriteVideo(ID3D11Texture2D picture, PixelRect source, long time, long duration)
    {
        IMFSample sample;
        try { sample = frames.AllocateSample(); }
        catch (SharpGenException error) when (error.ResultCode.Code == Keys.PoolIsEmpty) { return false; }

        using (sample)
        {
            using (var buffer = sample.GetBufferByIndex(0))
            {
                using (var dxgi = buffer.QueryInterface<IMFDXGIBuffer>())
                {
                    using var texture = new ID3D11Texture2D(dxgi.GetResource(typeof(ID3D11Texture2D).GUID));
                    converter.Convert(picture, source, texture, (int)dxgi.SubresourceIndex);
                }
                buffer.CurrentLength = buffer.MaxLength;
            }
            sample.SampleTime = time;
            sample.SampleDuration = duration;
            lock (gate)
            {
                if (!finished) writer.WriteSample(videoStream, sample);
            }
        }
        return true;
    }

    /// <summary>Interleaved 16-bit stereo.</summary>
    public unsafe void WriteAudio(ReadOnlySpan<short> samples, long time)
    {
        if (audioStream < 0 || samples.IsEmpty) return;
        var bytes = samples.Length * sizeof(short);
        using var buffer = MFCreateMemoryBuffer(bytes);
        buffer.Lock(out var pointer, out _, out _);
        samples.CopyTo(new Span<short>((void*)pointer, samples.Length));
        buffer.Unlock();
        buffer.CurrentLength = bytes;
        using var sample = MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = samples.Length / 2 * 10_000_000L / SampleRate;
        lock (gate)
        {
            if (!finished) writer.WriteSample(audioStream, sample);
        }
    }

    /// <summary>Completes the file. Throws if it couldn't be written.</summary>
    public void Finish()
    {
        lock (gate)
        {
            if (finished) return;
            finished = true;
            writer.Finalize();
        }
    }

    public void Dispose()
    {
        lock (gate) finished = true;
        converter?.Dispose();
        frames?.Dispose();
        writer?.Dispose();
        manager?.Dispose();
    }

    /// <summary>Media Foundation identifiers, from mfapi.h, mfidl.h and codecapi.h.</summary>
    private static class Keys
    {
        public const int PoolIsEmpty = unchecked((int)0xC00D4A3E); // MF_E_SAMPLEALLOCATOR_EMPTY
        public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
        public static readonly Guid Primaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
        public static readonly Guid TransferFunction = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
        public static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
        public static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
        public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
        public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        public static readonly Guid PoolBindFlags = new("eacf97ad-065c-4408-bee3-fdcbfd128be2");
        public static readonly Guid PoolUsage = new("e85fe442-2ca3-486e-a9c7-109dda609880");
    }
}
