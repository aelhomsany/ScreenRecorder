using System.Media;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenRecorder;

/// <summary>A screenshot on its way to being annotated, saved or copied. `Bounds` is where it was on screen, in physical pixels.</summary>
public sealed record CapturedShot(BitmapSource Image, PixelRect Bounds, MonitorInfo Monitor)
{
    public double Scale => Monitor.Scale;
}

/// <summary>Saving, copying and announcing a captured screenshot.</summary>
internal static class Screenshot
{
    /// <summary>PNG tagged with the display's scale, so it opens at its on-screen size.</summary>
    public static byte[] Png(BitmapSource image, double scale)
    {
        // Full-screen pictures have no transparency; a window's rounded corners do.
        var format = image.Format == PixelFormats.Bgr32 ? PixelFormats.Bgr24 : PixelFormats.Bgra32;
        var converted = new FormatConvertedBitmap(image, format, null, 0);
        var stride = (converted.PixelWidth * format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        var dpi = 96 * Math.Max(scale, 1);
        var tagged = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight, dpi, dpi, format, null, pixels, stride);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(tagged) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>PNG for modern apps (it keeps transparency), plus a plain bitmap for the rest.</summary>
    public static void Copy(byte[] png, BitmapSource image)
    {
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(png), autoConvert: false);
        data.SetImage(new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0));
        Clipboard.SetDataObject(data, copy: true); // retries while another app has the clipboard open
    }

    public static BitmapSource Crop(BitmapSource image, PixelRect rect)
    {
        var inside = rect.Intersect(new(0, 0, image.PixelWidth, image.PixelHeight));
        if (inside.IsEmpty) return image;
        // Copied, so the full-screen picture can be freed.
        var cropped = new WriteableBitmap(new CroppedBitmap(image, new Int32Rect(inside.X, inside.Y, inside.Width, inside.Height)));
        cropped.Freeze();
        return cropped;
    }

    private static SoundPlayer? shutter;

    public static void PlaySound()
    {
        try
        {
            shutter ??= new SoundPlayer(ShutterSound());
            shutter.Stream!.Position = 0;
            shutter.Play();
        }
        catch (Exception error) { Log.Error("Shutter sound", error); }
    }

    /// <summary>Two short clicks of fading noise, as a WAV file.</summary>
    private static MemoryStream ShutterSound()
    {
        const int rate = 44_100;
        var random = new Random(1);
        var samples = new short[rate / 5];
        var previous = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var time = (double)i / rate;
            var level = Math.Exp(-time * 90) + (time > 0.07 ? 0.7 * Math.Exp(-(time - 0.07) * 70) : 0);
            previous += (random.NextDouble() * 2 - 1 - previous) * 0.45; // softer than white noise
            samples[i] = (short)(previous * level * 9000);
        }
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            var bytes = samples.Length * 2;
            writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8);
            writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write("data"u8); writer.Write(bytes);
            foreach (var sample in samples) writer.Write(sample);
        }
        return stream;
    }
}
