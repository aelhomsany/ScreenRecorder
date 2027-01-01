using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ScreenRecorder.UI;

public enum IconKind
{
    None, Video, Camera, Display, Window, Area, Record, Stop, Pause, Play, Return, Refresh, Folder, Warning, Photo, Film,
    Search, Close, Trash, Open, Pen, Undo, Redo, Copy, Check, Move, Select, Arrow, Rectangle, Ellipse, Highlighter, Text, Step, Pixelate, Hourglass, Grip, More,
}

/// <summary>A one-color symbol: from Windows' own icon font, or drawn here where that has none that fits.</summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(IconKind), typeof(Icon),
        new FrameworkPropertyMetadata(IconKind.None, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>Inherited, so an icon in a button has the color of its text.</summary>
    public static readonly DependencyProperty ForegroundProperty = System.Windows.Documents.TextElement.ForegroundProperty.AddOwner(typeof(Icon),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public IconKind Kind { get => (IconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext context) =>
        Draw(context, Kind, new Point(ActualWidth / 2, ActualHeight / 2), Size, Foreground);

    private static readonly Typeface Symbols = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static char Glyph(IconKind kind) => kind switch
    {
        IconKind.Video => '\uE714',
        IconKind.Camera => '\uE722',
        IconKind.Display => '\uE7F4',
        IconKind.Refresh => '\uE72C',
        IconKind.Folder => '\uE8B7',
        IconKind.Warning => '\uE7BA',
        IconKind.Photo => '\uE91B',
        IconKind.Film => '\uE8B2',
        IconKind.Search => '\uE721',
        IconKind.Trash => '\uE74D',
        IconKind.Open => '\uE8A7',
        IconKind.Pen => '\uE70F',
        IconKind.Undo => '\uE7A7',
        IconKind.Redo => '\uE7A6',
        IconKind.Copy => '\uE8C8',
        IconKind.Highlighter => '\uE7E6',
        IconKind.More => '\uE712',
        _ => '\0',
    };

    /// <summary>Lines and shapes on a 16 × 16 grid.</summary>
    private static (string? Lines, string? Shapes) Paths(IconKind kind) => kind switch
    {
        IconKind.Window => ("M3.5,2.75 H12.5 A1.5,1.5 0 0 1 14,4.25 V11.75 A1.5,1.5 0 0 1 12.5,13.25 H3.5 A1.5,1.5 0 0 1 2,11.75 V4.25 A1.5,1.5 0 0 1 3.5,2.75 Z M2,6 H14", null),
        IconKind.Area => ("M2,5.2 V3 H4.4 M6.6,3 H9.4 M11.6,3 H14 V5.2 M14,7 V9 M14,10.8 V13 H11.6 M9.4,13 H6.6 M4.4,13 H2 V10.8 M2,9 V7", null),
        IconKind.Record => ("M8,1.6 A6.4,6.4 0 1 1 7.99,1.6 Z", "M8,4.3 A3.7,3.7 0 1 1 7.99,4.3 Z"),
        IconKind.Stop => (null, "M4.5,3 H11.5 A1.5,1.5 0 0 1 13,4.5 V11.5 A1.5,1.5 0 0 1 11.5,13 H4.5 A1.5,1.5 0 0 1 3,11.5 V4.5 A1.5,1.5 0 0 1 4.5,3 Z"),
        IconKind.Pause => (null, "M4,2.5 H6.6 V13.5 H4 Z M9.4,2.5 H12 V13.5 H9.4 Z"),
        IconKind.Play => (null, "M4.5,2.4 L13.2,8 L4.5,13.6 Z"),
        IconKind.Return => ("M13,3.5 V8.5 H3.5 M6.5,5.5 L3.5,8.5 L6.5,11.5", null),
        IconKind.Close => ("M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5", null),
        IconKind.Check => ("M2.8,8.6 L6.3,12 L13.2,4.4", null),
        IconKind.Move => ("M8,1.5 V14.5 M1.5,8 H14.5 M5.8,3.7 L8,1.5 L10.2,3.7 M5.8,12.3 L8,14.5 L10.2,12.3 M3.7,5.8 L1.5,8 L3.7,10.2 M12.3,5.8 L14.5,8 L12.3,10.2", null),
        IconKind.Select => (null, "M3.8,1.8 V13 L6.7,10.4 L8.5,14.4 L10.3,13.6 L8.5,9.7 L12.4,9.4 Z"),
        IconKind.Arrow => ("M3,13 L13,3 M6.8,3 H13 V9.2", null),
        IconKind.Rectangle => ("M2,3.5 H14 V12.5 H2 Z", null),
        IconKind.Ellipse => ("M8,3 A6.2,5 0 1 1 7.99,3 Z", null),
        IconKind.Text => ("M3,5 V3 H13 V5 M8,3 V13.2 M6,13.2 H10", null),
        IconKind.Step => ("M8,1.6 A6.4,6.4 0 1 1 7.99,1.6 Z M6.6,6.3 L8.4,5 V11", null),
        IconKind.Pixelate => (null, "M2,2 H6 V6 H2 Z M10,2 H14 V6 H10 Z M6,6 H10 V10 H6 Z M2,10 H6 V14 H2 Z M10,10 H14 V14 H10 Z"),
        IconKind.Grip => (null, "M4.5,2 H6.5 V4 H4.5 Z M9.5,2 H11.5 V4 H9.5 Z M4.5,7 H6.5 V9 H4.5 Z M9.5,7 H11.5 V9 H9.5 Z M4.5,12 H6.5 V14 H4.5 Z M9.5,12 H11.5 V14 H9.5 Z"),
        IconKind.Hourglass => ("M3.5,2 H12.5 M3.5,14 H12.5 M5,2 C5,6 8,6.6 8,8 C8,9.4 5,10 5,14 M11,2 C11,6 8,6.6 8,8 C8,9.4 11,10 11,14", null),
        _ => (null, null),
    };

    public static void Draw(DrawingContext context, IconKind kind, Point center, double size, Brush brush)
    {
        if (Glyph(kind) is var glyph and not '\0')
        {
            var text = new FormattedText(glyph.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Symbols, size, brush, 2);
            context.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
            return;
        }
        var (lines, shapes) = Paths(kind);
        context.PushTransform(new MatrixTransform(size / 16, 0, 0, size / 16, center.X - size / 2, center.Y - size / 2));
        if (shapes != null) context.DrawGeometry(brush, null, Geometry.Parse(shapes));
        if (lines != null)
        {
            var pen = new Pen(brush, 1.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            context.DrawGeometry(null, pen, Geometry.Parse(lines));
        }
        context.Pop();
    }
}
