using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ScreenRecorder.UI;

/// <summary>Colors and fonts. The accents are fixed, like the app icon; the panel follows Windows' light or dark mode.</summary>
internal static class Theme
{
    public static readonly Color Blue = Color.FromRgb(0x00, 0x7A, 0xFF), Green = Color.FromRgb(0x34, 0xC7, 0x59),
        Red = Color.FromRgb(0xFF, 0x3B, 0x30), Orange = Color.FromRgb(0xFF, 0x95, 0x00);
    public static readonly Brush BlueBrush = Solid(Blue), GreenBrush = Solid(Green), RedBrush = Solid(Red), OrangeBrush = Solid(Orange);

    /// <summary>The dark capsule behind floating controls, and the text on it.</summary>
    public static readonly Brush Bar = Solid(Color.FromArgb(0xF2, 0x2B, 0x2B, 0x2E)), BarEdge = Solid(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        BarSecondary = Solid(Color.FromRgb(0xB4, 0xB4, 0xBA)), BarHover = Solid(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI");

    public static Brush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static Brush Black(double opacity) => Solid(Color.FromArgb((byte)Math.Round(opacity * 255), 0, 0, 0));

    public static bool IsDark
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is 0;
            }
            catch (Exception error) when (error is IOException or System.Security.SecurityException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The brushes that Styles.xaml looks up.</summary>
    public static void Apply(ResourceDictionary resources, bool dark)
    {
        void Add(string name, uint light, uint darkColor)
        {
            var argb = dark ? darkColor : light;
            resources[name] = Solid(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        }
        Add("Background", 0xFFF7F7F9, 0xFF2A2A2D);
        Add("Edge", 0x30000000, 0x50FFFFFF);
        Add("Text", 0xFF1C1C1E, 0xFFF5F5F7);
        Add("Secondary", 0xFF6A6A70, 0xFFA9A9B0);
        Add("Tile", 0x0A000000, 0x0DFFFFFF);
        Add("TileHover", 0x14000000, 0x1AFFFFFF);
        Add("Line", 0x1C000000, 0x24FFFFFF);
        Add("Control", 0xFFFFFFFF, 0xFF3A3A3E);
        Add("ControlHover", 0xFFF0F0F3, 0xFF47474C);
        Add("ControlEdge", 0x38000000, 0x38FFFFFF);
        Add("Warning", 0xFFB85C00, 0xFFFF9F0A);
        Add("Link", 0xFF0063D1, 0xFF5EB0FF);
    }
}
