using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScreenRecorder.UI;

/// <summary>A big 3-2-1 in the middle of what's about to be captured. Clicks go through it.</summary>
internal sealed class CountdownOverlay
{
    private const double Side = 220;
    private OverlayWindow? window;
    private TextBlock? number;

    public void Show(int value, PixelRect over)
    {
        window ??= Create();
        number!.Text = value.ToString();
        var side = (int)(Side * MonitorInfo.At(over).Scale);
        window.ShowAt(new(over.MidX - side / 2, over.MidY - side / 2, side, side));
    }

    public void Hide() => window?.Hide();

    private OverlayWindow Create()
    {
        number = Bar.Text(110, Brushes.White, FontWeights.Bold);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        number.Margin = new Thickness(0, -12, 0, 0);
        return new OverlayWindow(clickThrough: true)
        {
            Content = new Grid
            {
                Width = Side - 20, Height = Side - 20,
                Children =
                {
                    new Ellipse { Fill = Theme.Black(0.6), Stroke = Theme.Solid(Color.FromArgb(0x40, 255, 255, 255)), StrokeThickness = 3 },
                    number,
                },
            },
        };
    }
}

/// <summary>A dashed outline just outside the area that's being recorded. Clicks go through it, and it isn't in the video.</summary>
internal sealed class AreaBorder
{
    private const int Margin = 4;
    private OverlayWindow? window;

    public void Show(PixelRect bounds, double scale)
    {
        window ??= new OverlayWindow(clickThrough: true)
        {
            Content = new Rectangle { Stroke = Theme.RedBrush, StrokeThickness = 2, StrokeDashArray = [3, 2], SnapsToDevicePixels = true },
        };
        window.ShowAt(bounds.Inflate((int)Math.Ceiling(Margin * scale)));
    }

    public void Hide() => window?.Hide();
}
