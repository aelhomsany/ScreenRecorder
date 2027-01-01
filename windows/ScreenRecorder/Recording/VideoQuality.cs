namespace ScreenRecorder;

public enum VideoQuality { Smaller, Balanced, High }

public static class VideoQualityExtensions
{
    /// <summary>
    /// Target bitrate. Screen content compresses very well, so these are far below what camera video
    /// needs. Scales with picture size (sub-linearly) and frame rate; H.264 needs ~50% more than HEVC
    /// for the same quality. The same numbers as the Mac app.
    /// </summary>
    public static int Bitrate(this VideoQuality quality, int width, int height, int fps, bool hevc)
    {
        // Mbps for a 1-megapixel picture at 60 fps, in HEVC.
        var mbps = quality switch { VideoQuality.Smaller => 0.9, VideoQuality.High => 3.0, _ => 1.6 };
        mbps *= Math.Pow(width * (double)height / 1_000_000, 0.75) * (fps >= 60 ? 1 : 0.7);
        if (!hevc) mbps *= 1.5;
        return (int)(mbps * 1_000_000);
    }

    /// <summary>Native size, scaled down if needed to stay inside H.264's 4096×2304 limit. Always even.</summary>
    public static (int Width, int Height) OutputSize(int width, int height)
    {
        var factor = Math.Min(1, Math.Min(4096.0 / width, Math.Min(4096.0 / height, Math.Sqrt(4096.0 * 2304 / ((double)width * height)))));
        // Encoders don't accept very small pictures.
        int Even(int value) => Math.Max(64, (int)(value * factor) & ~1);
        return (Even(width), Even(height));
    }
}
