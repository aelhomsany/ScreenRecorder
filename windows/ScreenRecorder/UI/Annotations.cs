using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenRecorder.UI;

public enum AnnotationTool { Select, Arrow, Rectangle, Ellipse, Pen, Highlighter, Text, Step, Pixelate }
public enum StrokeSize { Small, Medium, Large }

/// <summary>
/// One mark on the screenshot, in DIPs from its top-left corner. `Points` is the stroke for the pen and
/// highlighter, start and end for arrows and shapes, and just the anchor for text and steps.
/// </summary>
internal sealed record Annotation(int Id, AnnotationTool Kind, IReadOnlyList<Point> Points, Color Color, StrokeSize Size, string Text = "", int Number = 0)
{
    public double LineWidth => Size switch { StrokeSize.Small => 2, StrokeSize.Medium => 4, _ => 8 };
    public double FontSize => Size switch { StrokeSize.Small => 18, StrokeSize.Medium => 28, _ => 44 };
    public double StepRadius => Size switch { StrokeSize.Small => 12, StrokeSize.Medium => 16, _ => 22 };
    public double StrokeWidth => Kind == AnnotationTool.Highlighter ? LineWidth * 4 + 8 : LineWidth;

    public Rect Rect => new(Points[0], Points[^1]);

    /// <summary>What a click hits, and what the selection outline goes around.</summary>
    public Rect Bounds
    {
        get
        {
            switch (Kind)
            {
                case AnnotationTool.Text:
                    var text = Annotations.Format(this);
                    return new(Points[0], new Size(Math.Max(FontSize, text.WidthIncludingTrailingWhitespace), text.Height));
                case AnnotationTool.Step:
                    return new(Points[0].X - StepRadius, Points[0].Y - StepRadius, StepRadius * 2, StepRadius * 2);
                case AnnotationTool.Pen or AnnotationTool.Highlighter:
                    var around = Rect;
                    foreach (var point in Points) around.Union(point);
                    return Rect.Inflate(around, StrokeWidth / 2, StrokeWidth / 2);
                default:
                    return Rect.Inflate(Rect, StrokeWidth / 2, StrokeWidth / 2);
            }
        }
    }

    /// <summary>Big enough to keep, not a stray click.</summary>
    public bool IsMeaningful => Kind switch
    {
        AnnotationTool.Pen or AnnotationTool.Highlighter => Points.Count > 1,
        AnnotationTool.Text => !string.IsNullOrWhiteSpace(Text),
        AnnotationTool.Step => true,
        _ => Rect.Width >= 4 || Rect.Height >= 4,
    };

    public Annotation Moved(Vector by) => this with { Points = Points.Select(point => point + by).ToArray() };
}

/// <summary>A screenshot and the marks on it, with undo.</summary>
internal sealed class AnnotationModel
{
    public static readonly (string Name, Color Color)[] Palette =
    [
        ("Red", Theme.Red), ("Orange", Theme.Orange), ("Yellow", Color.FromRgb(0xFF, 0xCC, 0x00)), ("Green", Theme.Green),
        ("Blue", Theme.Blue), ("Purple", Color.FromRgb(0xAF, 0x52, 0xDE)), ("Black", Colors.Black), ("White", Colors.White),
    ];

    public event Action? Changed;

    public BitmapSource Image { get; }
    public double Scale { get; }
    /// <summary>The picture's size in DIPs.</summary>
    public Size Size { get; }

    public List<Annotation> Annotations { get; private set; } = [];
    /// <summary>The shape being drawn right now.</summary>
    public Annotation? Draft { get; private set; }
    /// <summary>A text box being typed into.</summary>
    public Annotation? TextDraft { get; private set; }
    public AnnotationTool Tool { get; private set; } = AnnotationTool.Arrow;
    public Color Color { get; private set; } = Palette[0].Color;
    public StrokeSize StrokeSize { get; private set; } = StrokeSize.Medium;
    public Annotation? Selected => Annotations.Find(mark => mark.Id == selectedId);
    /// <summary>Esc with marks on the screenshot asks first, right in the toolbar.</summary>
    public bool ConfirmingDiscard { get; set { field = value; Changed?.Invoke(); } }
    public bool CanUndo => undoStack.Count > 0;
    public bool CanRedo => redoStack.Count > 0;

    private readonly Stack<List<Annotation>> undoStack = new(), redoStack = new();
    private readonly Lazy<Drawing> pixelated;
    private int selectedId = -1, nextId;
    private Point dragStart;
    private Annotation? moving;
    private List<Annotation>? beforeMove;
    private bool committedTextOnPress;

    public AnnotationModel(BitmapSource image, double scale)
    {
        (Image, Scale) = (image, scale);
        Size = new(image.PixelWidth / scale, image.PixelHeight / scale);
        pixelated = new(() => UI.Annotations.Pixelate(image, (int)Math.Round(14 * scale), scale));
    }

    // MARK: Drawing with the mouse

    public void Press(Point point)
    {
        dragStart = point;
        ConfirmingDiscard = false;
        committedTextOnPress = TextDraft != null;
        CommitText();
        if (Tool == AnnotationTool.Select)
        {
            moving = Annotations.FindLast(mark => Rect.Inflate(mark.Bounds, 6, 6).Contains(point));
            selectedId = moving?.Id ?? -1;
            beforeMove = Annotations;
        }
        else if (Tool is not (AnnotationTool.Text or AnnotationTool.Step)) Draft = Make(point);
        Changed?.Invoke();
    }

    public void Drag(Point point)
    {
        if (moving != null)
        {
            var moved = moving.Moved(point - dragStart);
            Annotations = Annotations.Select(mark => mark.Id == moved.Id ? moved : mark).ToList();
        }
        else if (Draft is { Kind: AnnotationTool.Pen or AnnotationTool.Highlighter }) ((List<Point>)Draft.Points).Add(point);
        else if (Draft != null) Draft = Draft with { Points = [dragStart, point] };
        else return;
        Changed?.Invoke();
    }

    public void Release(Point point)
    {
        if (Draft is { IsMeaningful: true }) Add(Draft);
        else if (Tool == AnnotationTool.Select && beforeMove != null && beforeMove != Annotations) Push(beforeMove);
        // A click that only finished the last text box doesn't start a new one.
        else if (Tool == AnnotationTool.Text && !committedTextOnPress) TextDraft = Make(point);
        else if (Tool == AnnotationTool.Step)
            Add(Make(point) with { Number = Annotations.Where(mark => mark.Kind == AnnotationTool.Step).Select(mark => mark.Number).DefaultIfEmpty(0).Max() + 1 });
        (Draft, moving, beforeMove) = (null, null, null);
        Changed?.Invoke();
    }

    private Annotation Make(Point point) => new(nextId++, Tool, new List<Point> { point }, Color, StrokeSize);

    public void Type(string text)
    {
        if (TextDraft != null) TextDraft = TextDraft with { Text = text };
    }

    public void CommitText()
    {
        if (TextDraft is not { } text) return;
        TextDraft = null;
        if (text.IsMeaningful) Add(text);
        Changed?.Invoke();
    }

    // MARK: Editing

    private void Add(Annotation mark)
    {
        Push(Annotations);
        Annotations = [.. Annotations, mark];
    }

    private void Push(List<Annotation> snapshot)
    {
        undoStack.Push(snapshot);
        redoStack.Clear();
    }

    public void SetTool(AnnotationTool tool)
    {
        CommitText();
        Tool = tool;
        if (tool != AnnotationTool.Select) selectedId = -1;
        Changed?.Invoke();
    }

    public void SetColor(Color color)
    {
        Color = color;
        Update(mark => mark with { Color = color });
    }

    public void SetSize(StrokeSize size)
    {
        StrokeSize = size;
        Update(mark => mark with { Size = size });
    }

    /// <summary>Applies a change to the text being typed or the selected mark.</summary>
    private void Update(Func<Annotation, Annotation> change)
    {
        if (TextDraft != null) TextDraft = change(TextDraft);
        else if (Selected is { } selected && change(selected) is var updated && updated != selected)
        {
            Push(Annotations);
            Annotations = Annotations.Select(mark => mark == selected ? updated : mark).ToList();
        }
        Changed?.Invoke();
    }

    public void DeleteSelected()
    {
        if (Selected is not { } selected) return;
        Push(Annotations);
        Annotations = Annotations.Where(mark => mark != selected).ToList();
        Changed?.Invoke();
    }

    public void Undo()
    {
        CommitText();
        Swap(undoStack, redoStack);
    }

    public void Redo() => Swap(redoStack, undoStack);

    private void Swap(Stack<List<Annotation>> from, Stack<List<Annotation>> to)
    {
        if (!from.TryPop(out var snapshot)) return;
        to.Push(Annotations);
        Annotations = snapshot;
        selectedId = -1;
        Changed?.Invoke();
    }

    // MARK: Output

    public void Draw(DrawingContext context, Annotation mark) => UI.Annotations.Draw(context, mark, pixelated);

    /// <summary>The screenshot with every mark burned in, at full resolution. Without marks it's exactly as captured.</summary>
    public BitmapSource Render()
    {
        CommitText();
        if (Annotations.Count == 0) return Image;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(Image, new Rect(0, 0, Image.PixelWidth, Image.PixelHeight));
            context.PushTransform(new ScaleTransform(Scale, Scale));
            foreach (var mark in Annotations) Draw(context, mark);
        }
        var target = new RenderTargetBitmap(Image.PixelWidth, Image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        // Keep "no transparency" if that's how it was captured.
        BitmapSource result = Image.Format == PixelFormats.Bgr32 ? new FormatConvertedBitmap(target, PixelFormats.Bgr32, null, 0) : target;
        result.Freeze();
        return result;
    }
}

/// <summary>Draws the marks, the same way on screen and in the saved picture.</summary>
internal static class Annotations
{
    private static readonly Typeface Bold = new(Theme.Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public static FormattedText Format(Annotation mark) => new(mark.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Bold, mark.FontSize, Brushes.Black, 1);

    public static void Draw(DrawingContext context, Annotation mark, Lazy<Drawing> pixelated)
    {
        var brush = Theme.Solid(mark.Color);
        var round = new Pen(brush, mark.StrokeWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        switch (mark.Kind)
        {
            case AnnotationTool.Pen:
                DrawWithShadow(context, Smooth(mark.Points), null, round);
                break;
            case AnnotationTool.Highlighter:
                context.PushOpacity(0.4);
                context.DrawGeometry(null, new Pen(brush, mark.StrokeWidth) { LineJoin = PenLineJoin.Round }, Smooth(mark.Points));
                context.Pop();
                break;
            case AnnotationTool.Arrow:
                DrawArrow(context, mark, brush);
                break;
            case AnnotationTool.Rectangle:
                DrawWithShadow(context, new RectangleGeometry(mark.Rect, mark.StrokeWidth, mark.StrokeWidth), null, round);
                break;
            case AnnotationTool.Ellipse:
                DrawWithShadow(context, new EllipseGeometry(mark.Rect), null, round);
                break;
            case AnnotationTool.Pixelate:
                context.PushClip(new RectangleGeometry(mark.Rect));
                context.DrawDrawing(pixelated.Value);
                context.Pop();
                break;
            case AnnotationTool.Text:
                DrawWithShadow(context, Format(mark).BuildGeometry(mark.Points[0]), brush, null);
                break;
            case AnnotationTool.Step:
                var (center, radius) = (mark.Points[0], mark.StepRadius);
                DrawWithShadow(context, new EllipseGeometry(center, radius, radius), brush, new Pen(Brushes.White, Math.Max(2, radius / 8)));
                var light = mark.Color.R > 200 && mark.Color.G > 180; // white and yellow
                var number = new FormattedText(mark.Number.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, radius * 1.1, light ? Brushes.Black : Brushes.White, 1);
                context.DrawText(number, new(center.X - number.Width / 2, center.Y - number.Height / 2));
                break;
        }
    }

    /// <summary>A soft dark edge keeps marks readable on both light and dark backgrounds.</summary>
    private static void DrawWithShadow(DrawingContext context, Geometry shape, Brush? fill, Pen? pen)
    {
        context.PushTransform(new TranslateTransform(0, 1));
        foreach (var (extra, opacity) in new[] { (4.0, 0.08), (2.0, 0.14) })
        {
            var shadow = Theme.Black(opacity);
            context.DrawGeometry(fill == null ? null : shadow, new Pen(shadow, (pen?.Thickness ?? 0) + extra)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, shape);
        }
        context.Pop();
        context.DrawGeometry(fill, pen, shape);
    }

    private static void DrawArrow(DrawingContext context, Annotation mark, Brush brush)
    {
        var (start, end) = (mark.Points[0], mark.Points[^1]);
        var (width, head) = (mark.LineWidth, Math.Max(14, mark.LineWidth * 4.5));
        var angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        Point Back(double distance, double turn) => new(end.X - distance * Math.Cos(angle + turn), end.Y - distance * Math.Sin(angle + turn));
        // The shaft ends inside the head, so the tip stays sharp.
        var shaft = new LineGeometry(start, Back(head * 0.8, 0)).GetWidenedPathGeometry(new Pen(brush, width) { StartLineCap = PenLineCap.Round });
        var tip = new StreamGeometry();
        using (var path = tip.Open())
        {
            path.BeginFigure(end, isFilled: true, isClosed: true);
            path.LineTo(Back(head, -Math.PI / 7), true, false);
            path.LineTo(Back(head, Math.PI / 7), true, false);
        }
        DrawWithShadow(context, new CombinedGeometry(shaft, tip), brush, null);
    }

    /// <summary>Curves through the midpoints, so freehand strokes look smooth rather than jagged.</summary>
    private static StreamGeometry Smooth(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(points[0], isFilled: false, isClosed: false);
        for (var i = 1; i < points.Count - 1; i++)
            path.QuadraticBezierTo(points[i], new((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2), true, true);
        path.LineTo(points[^1], true, true);
        return geometry;
    }

    /// <summary>The whole screenshot as blocks of their average color. The Pixelate tool shows it through a rectangle.</summary>
    public static Drawing Pixelate(BitmapSource image, int block, double scale)
    {
        var source = image.Format == PixelFormats.Bgr32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
        var (width, height) = (source.PixelWidth, source.PixelHeight);
        var pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        var (columns, rows) = ((width + block - 1) / block, (height + block - 1) / block);
        var blocks = new byte[columns * rows * 4];
        Parallel.For(0, rows, row =>
        {
            for (var column = 0; column < columns; column++)
            {
                int blue = 0, green = 0, red = 0, count = 0;
                for (var y = row * block; y < Math.Min(height, (row + 1) * block); y++)
                    for (var x = column * block; x < Math.Min(width, (column + 1) * block); x++)
                    {
                        var at = (y * width + x) * 4;
                        blue += pixels[at]; green += pixels[at + 1]; red += pixels[at + 2]; count++;
                    }
                var to = (row * columns + column) * 4;
                (blocks[to], blocks[to + 1], blocks[to + 2]) = ((byte)(blue / count), (byte)(green / count), (byte)(red / count));
            }
        });
        var small = BitmapSource.Create(columns, rows, 96, 96, PixelFormats.Bgr32, null, blocks, columns * 4);
        small.Freeze();
        var drawing = new DrawingGroup { Children = { new ImageDrawing(small, new Rect(0, 0, columns * block / scale, rows * block / scale)) } };
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.NearestNeighbor); // crisp blocks, nothing blended back in
        drawing.Freeze();
        return drawing;
    }
}
