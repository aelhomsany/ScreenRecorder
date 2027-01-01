using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenRecorder.Recording;

namespace ScreenRecorder.UI;

public enum PickerPurpose { Record, Screenshot }

/// <summary>What was picked, and the picture of its display that the picker was showing.</summary>
public sealed record PickedArea(AreaSelection Area, BitmapSource Screen);

/// <summary>A window or part of one that a click selects. `Rect` is in DIPs from the display's top-left corner.</summary>
internal sealed record Region(Rect Rect, string Name, nint Window = 0, string App = "");

/// <summary>
/// Freezes every display and lets you click a window, popup or part of a window, or drag out any area.
/// It doesn't take the focus, so open menus stay open underneath.
/// </summary>
internal sealed class AreaPicker(HotKeys hotKeys)
{
    private readonly List<PickerWindow> windows = [];
    private readonly List<IDisposable> keys = [];
    private TaskCompletionSource<PickedArea?>? result;
    private ElementDetector? detector;

    /// <summary>Returns null if it was cancelled.</summary>
    public async Task<PickedArea?> Pick(AreaSelection? initial, bool detectElements, PickerPurpose purpose, bool showCursor)
    {
        // What's on screen, and a picture of it, before the picker covers it.
        var monitors = MonitorInfo.All();
        var onScreen = Task.Run(WindowInfo.OnScreen);
        var pictures = await Task.WhenAll(monitors.Select(monitor => ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor)));
        var regions = await onScreen;

        result = new TaskCompletionSource<PickedArea?>();
        if (detectElements) detector = new ElementDetector();
        try
        {
            foreach (var (monitor, picture) in monitors.Zip(pictures))
            {
                var view = new PickerView(this, monitor, picture, purpose, regions, detector);
                if (initial?.DeviceName == monitor.DeviceName) view.Select(initial.Rect);
                windows.Add(new PickerWindow(view));
            }
            RegisterKeys();
            foreach (var window in windows) window.ShowAt(window.View.Monitor.Bounds);
            ViewUnderCursor?.RefreshHover();
            return await result.Task;
        }
        finally
        {
            foreach (var key in keys) key.Dispose();
            foreach (var window in windows) window.Close();
            keys.Clear();
            windows.Clear();
            detector?.Dispose();
            detector = null;
        }
    }

    public void Finish(PickedArea? picked) => result?.TrySetResult(picked);

    /// <summary>Only one display can have a selection.</summary>
    public void SelectionBegan(PickerView view)
    {
        foreach (var window in windows.Where(window => window.View != view)) window.View.Select(null);
    }

    internal IEnumerable<PickerView> Views => windows.Select(window => window.View);

    private PickerView? ViewUnderCursor
    {
        get
        {
            Native.GetCursorPos(out var point);
            return Views.FirstOrDefault(view => view.Monitor.Bounds.Contains(point.X, point.Y));
        }
    }

    /// <summary>The picker never has the focus, so it takes the keys it needs system-wide while it's open.</summary>
    private void RegisterKeys()
    {
        void Add(HotKeyModifiers modifiers, Key key, Action action, bool repeats = false)
        {
            if (hotKeys.Register(modifiers, key, action, repeats) is { } registration) keys.Add(registration);
        }
        PickerView? Active() => Views.FirstOrDefault(view => view.HasSelection) ?? ViewUnderCursor;

        Add(HotKeyModifiers.None, Key.Escape, () => Finish(null));
        Add(HotKeyModifiers.None, Key.Return, () => Active()?.Confirm());
        foreach (var (key, x, y) in new[] { (Key.Left, -1, 0), (Key.Right, 1, 0), (Key.Up, 0, -1), (Key.Down, 0, 1) })
            foreach (var shift in new[] { HotKeyModifiers.None, HotKeyModifiers.Shift })
                foreach (var alt in new[] { HotKeyModifiers.None, HotKeyModifiers.Alt })
                {
                    var step = shift == HotKeyModifiers.None ? 1 : 10;
                    var resize = alt != HotKeyModifiers.None;
                    Add(shift | alt, key, () => Active()?.Nudge(x * step, y * step, resize), repeats: true);
                }
    }

    private sealed class PickerWindow : OverlayWindow
    {
        public PickerView View { get; }

        public PickerWindow(PickerView view) : base(transparent: false)
        {
            View = view;
            Content = view;
        }
    }
}

/// <summary>The picker on one display: its frozen picture, dimmed except for what's selected or under the pointer.</summary>
internal sealed class PickerView : Grid
{
    private enum Handle { TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left, Inside, Outside }
    private enum Drag { None, Creating, Moving, Resizing }

    private const double MinimumSize = 20, EdgeGrab = 8, CornerGrab = 16, GripThickness = 6;

    private readonly AreaPicker picker;
    private readonly BitmapSource picture;
    private readonly PickerPurpose purpose;
    private readonly ElementDetector? detector;
    private readonly List<Region> candidates; // front to back
    private readonly Size size;
    private readonly Surface surface;
    private readonly FrameworkElement toolbar;
    private readonly TextBlock sizeText = Bar.Text(12, Theme.BarSecondary, FontWeights.Medium);

    private Rect? selection;
    private Drag drag;
    private Handle handle = Handle.Outside; // under the pointer, or being dragged
    private Point dragStart;
    private Rect dragOriginal;
    private Region? clickCandidate; // what a plain click (rather than a drag) selects

    /// <summary>What's under the pointer, smallest first, ending with the window. The wheel changes `level`, the highlighted one.</summary>
    private List<Region> chain = [];
    private int level;

    public MonitorInfo Monitor { get; }

    public PickerView(AreaPicker picker, MonitorInfo monitor, BitmapSource picture, PickerPurpose purpose, List<WindowInfo> windows, ElementDetector? detector)
    {
        this.picker = picker;
        this.picture = picture;
        this.purpose = purpose;
        this.detector = detector;
        Monitor = monitor;
        size = new(monitor.Bounds.Width / monitor.Scale, monitor.Bounds.Height / monitor.Scale);
        candidates = windows.Select(window => new Region(Local(window.Bounds), window.Name, window.Handle, window.App))
            .Where(region => region.Rect is { IsEmpty: false, Width: >= 20, Height: >= 20 }).ToList();

        var screenshot = purpose == PickerPurpose.Screenshot;
        sizeText.Margin = new Thickness(6, 0, 10, 1);
        toolbar = Bar.Capsule(new Thickness(6, 5, 5, 5),
            Bar.IconButton(IconKind.Close, "Cancel (Esc)", () => picker.Finish(null), icon: 11),
            sizeText,
            Bar.PillButton(screenshot ? IconKind.Camera : IconKind.Record, screenshot ? "Capture" : "Record", screenshot ? Theme.BlueBrush : Theme.RedBrush,
                screenshot ? "Take the screenshot (Enter)" : "Start recording (Enter)", Confirm));
        toolbar.Visibility = Visibility.Hidden;
        toolbar.Cursor = Cursors.Arrow;

        surface = new Surface(Draw);
        var image = new Image { Source = picture, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor); // it's shown pixel for pixel
        Children.Add(image);
        Children.Add(surface);
        Children.Add(toolbar);
        Cursor = Cursors.Cross;

        surface.MouseLeftButtonDown += (_, e) => { Press(e.GetPosition(this), e.ClickCount); surface.CaptureMouse(); };
        surface.MouseMove += (_, e) => { if (drag == Drag.None) Hover(e.GetPosition(this)); else DragTo(e.GetPosition(this)); };
        surface.MouseLeftButtonUp += (_, e) => { surface.ReleaseMouseCapture(); Release(e.GetPosition(this)); };
        surface.MouseLeave += (_, _) => { if (drag == Drag.None) { handle = Handle.Outside; SetChain([]); } };
        surface.MouseWheel += (_, e) => Step(Math.Sign(e.Delta));
        surface.MouseRightButtonUp += (_, _) => picker.Finish(null);
    }

    /// <summary>Screen pixels to DIPs on this display, cut off at its edges.</summary>
    private Rect Local(PixelRect rect)
    {
        var inside = rect.Intersect(Monitor.Bounds);
        if (inside.IsEmpty) return Rect.Empty;
        var scale = Monitor.Scale;
        return new((inside.X - Monitor.Bounds.X) / scale, (inside.Y - Monitor.Bounds.Y) / scale, inside.Width / scale, inside.Height / scale);
    }

    /// <summary>DIPs to whole pixels from the display's corner.</summary>
    private PixelRect Pixels(Rect rect)
    {
        int Round(double value) => (int)Math.Round(value * Monitor.Scale);
        return PixelRect.FromEdges(Round(rect.Left), Round(rect.Top), Round(rect.Right), Round(rect.Bottom))
            .Intersect(new(0, 0, Monitor.Bounds.Width, Monitor.Bounds.Height));
    }

    private string SizeOf(Rect rect) => Pixels(rect) is var pixels ? $"{pixels.Width} × {pixels.Height}" : "";

    public bool HasSelection => selection != null;
    internal IReadOnlyList<Region> Chain => chain;

    /// <summary>In pixels from the display's corner.</summary>
    public void Select(PixelRect? pixels)
    {
        selection = pixels is { } rect ? Local(rect.Offset(Monitor.Bounds.X, Monitor.Bounds.Y)) : null;
        if (selection is { IsEmpty: true }) selection = null;
        SelectionChanged();
    }

    private Rect? ValidSelection => selection is { } rect && rect.Width >= MinimumSize && rect.Height >= MinimumSize ? rect : null;

    public void Confirm()
    {
        if (ValidSelection is { } rect) picker.Finish(new(new(Monitor.DeviceName, Pixels(rect)), picture));
    }

    private void SelectionChanged()
    {
        surface.InvalidateVisual();
        LayoutToolbar();
    }

    /// <summary>Arrow keys move the selection by a pixel (10 with Shift). With Alt they resize it instead.</summary>
    public void Nudge(int dx, int dy, bool resize)
    {
        if (selection is not { } rect || drag != Drag.None) return;
        var (x, y) = (dx / Monitor.Scale, dy / Monitor.Scale);
        selection = resize
            ? new(rect.X, rect.Y, Math.Clamp(rect.Width + x, MinimumSize, Math.Max(MinimumSize, size.Width - rect.X)), Math.Clamp(rect.Height + y, MinimumSize, Math.Max(MinimumSize, size.Height - rect.Y)))
            : KeptOnScreen(Rect.Offset(rect, x, y));
        SelectionChanged();
    }

    // MARK: What's under the pointer

    public void RefreshHover()
    {
        Native.GetCursorPos(out var point);
        Hover(new((point.X - Monitor.Bounds.X) / Monitor.Scale, (point.Y - Monitor.Bounds.Y) / Monitor.Scale));
    }

    internal void Hover(Point point)
    {
        var target = Target(point);
        if (target != handle) { handle = target; surface.InvalidateVisual(); }
        surface.Cursor = CursorFor(target);
        // Outside the selection, highlight the window or popup a click would pick.
        if (target == Handle.Outside) UpdateChain(point); else SetChain([]);
    }

    private static Cursor CursorFor(Handle handle) => handle switch
    {
        Handle.TopLeft or Handle.BottomRight => Cursors.SizeNWSE,
        Handle.TopRight or Handle.BottomLeft => Cursors.SizeNESW,
        Handle.Top or Handle.Bottom => Cursors.SizeNS,
        Handle.Left or Handle.Right => Cursors.SizeWE,
        Handle.Inside => Cursors.SizeAll,
        _ => Cursors.Cross,
    };

    private Region RegionAt(Point point) =>
        candidates.FirstOrDefault(region => region.Rect.Contains(point)) ?? new Region(new Rect(size), "Full screen");

    private void SetChain(List<Region> regions, int at = 0)
    {
        if (regions.SequenceEqual(chain)) return;
        (chain, level) = (regions, at);
        surface.InvalidateVisual();
    }

    private void UpdateChain(Point point)
    {
        var window = RegionAt(point);
        // Until the detector answers, go on with what's known about this window and still under the pointer.
        if (chain.Count > 0 && chain[^1] == window)
        {
            var still = chain.Where(region => region.Rect.Contains(point)).ToList();
            if (still.Count != chain.Count) SetChain(still, FirstWorthwhile(still));
        }
        else SetChain([window]);
        if (detector == null || window.Window == 0) return;

        var (x, y) = ((int)(point.X * Monitor.Scale) + Monitor.Bounds.X, (int)(point.Y * Monitor.Scale) + Monitor.Bounds.Y);
        detector.Ask(x, y, window.Window, elements => Dispatcher.BeginInvoke(() =>
        {
            // The pointer may have moved on to another window meanwhile.
            if (drag != Drag.None || chain.Count == 0 || chain[^1] != window) return;
            var regions = new List<Region>();
            foreach (var element in elements)
            {
                // Cut to the visible part of the window: scrolled content reports its full size.
                var rect = Rect.Intersect(Local(element.Bounds), window.Rect);
                if (rect.IsEmpty || rect.Width < 20 || rect.Height < 20 || rect == window.Rect || regions.LastOrDefault()?.Rect == rect) continue;
                regions.Add(new(rect, $"{window.App} — {element.Name}", window.Window, window.App));
            }
            regions.Add(window);
            SetChain(regions, FirstWorthwhile(regions));
        }));
    }

    /// <summary>The smallest part that's big enough to be worth capturing.</summary>
    private static int FirstWorthwhile(List<Region> regions)
    {
        var index = regions.FindIndex(region => region.Rect.Width >= 60 && region.Rect.Height >= 40);
        return index < 0 ? regions.Count - 1 : index;
    }

    /// <summary>The wheel steps between the part under the pointer and the bigger ones around it.</summary>
    private void Step(int by)
    {
        if (drag != Drag.None || chain.Count < 2) return;
        level = Math.Clamp(level + by, 0, chain.Count - 1);
        surface.InvalidateVisual();
    }

    private Region? Detected => level < chain.Count ? chain[level] : null;

    // MARK: Mouse

    internal void Press(Point point, int clicks = 1)
    {
        if (selection is { } rect && Target(point) is var target and not Handle.Outside)
        {
            if (target == Handle.Inside && clicks == 2) { Confirm(); return; }
            (drag, handle, dragStart, dragOriginal) = (target == Handle.Inside ? Drag.Moving : Drag.Resizing, target, point, rect);
            surface.InvalidateVisual();
            return;
        }
        // A new selection: a drag draws one, a plain click picks what's highlighted.
        picker.SelectionBegan(this);
        clickCandidate = Detected ?? RegionAt(point);
        (drag, handle, dragStart) = (Drag.Creating, Handle.Outside, point);
        SetChain([]);
        selection = null;
        SelectionChanged();
    }

    internal void DragTo(Point point)
    {
        point = new(Math.Clamp(point.X, 0, size.Width), Math.Clamp(point.Y, 0, size.Height));
        selection = drag switch
        {
            Drag.Creating => new Rect(dragStart, point),
            Drag.Moving => KeptOnScreen(Rect.Offset(dragOriginal, point - dragStart)),
            Drag.Resizing => Resized(dragOriginal, handle, point),
            _ => selection,
        };
        SelectionChanged();
    }

    internal void Release(Point point)
    {
        if (drag == Drag.None) return;
        var creating = drag == Drag.Creating;
        drag = Drag.None;
        // A click or a tiny drag selects what was highlighted instead of leaving a sliver.
        var clicked = creating && ValidSelection == null ? clickCandidate : null;
        selection = ValidSelection ?? clicked?.Rect;
        clickCandidate = null;
        SelectionChanged();
        // For a screenshot, clicking a window or part of one is the whole job.
        if (purpose == PickerPurpose.Screenshot && clicked != null) Confirm();
        else Hover(point);
    }

    private Rect KeptOnScreen(Rect rect) => new(
        Math.Clamp(rect.X, 0, Math.Max(0, size.Width - rect.Width)), Math.Clamp(rect.Y, 0, Math.Max(0, size.Height - rect.Height)), rect.Width, rect.Height);

    /// <summary>Corners win over edges, and an edge can be grabbed anywhere along it.</summary>
    private Handle Target(Point point)
    {
        if (selection is not { } rect || drag == Drag.Creating) return Handle.Outside;
        bool Near(double a, double b, double distance) => Math.Abs(a - b) <= distance;
        bool left = Near(point.X, rect.Left, CornerGrab), right = Near(point.X, rect.Right, CornerGrab),
            top = Near(point.Y, rect.Top, CornerGrab), bottom = Near(point.Y, rect.Bottom, CornerGrab);
        if (left && top) return Handle.TopLeft;
        if (right && top) return Handle.TopRight;
        if (left && bottom) return Handle.BottomLeft;
        if (right && bottom) return Handle.BottomRight;
        if (!Rect.Inflate(rect, EdgeGrab, EdgeGrab).Contains(point)) return Handle.Outside;
        if (Near(point.Y, rect.Top, EdgeGrab)) return Handle.Top;
        if (Near(point.Y, rect.Bottom, EdgeGrab)) return Handle.Bottom;
        if (Near(point.X, rect.Left, EdgeGrab)) return Handle.Left;
        if (Near(point.X, rect.Right, EdgeGrab)) return Handle.Right;
        return rect.Contains(point) ? Handle.Inside : Handle.Outside;
    }

    private static Rect Resized(Rect rect, Handle handle, Point to)
    {
        var (left, top, right, bottom) = (rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (handle is Handle.TopLeft or Handle.Left or Handle.BottomLeft) left = to.X;
        if (handle is Handle.TopRight or Handle.Right or Handle.BottomRight) right = to.X;
        if (handle is Handle.TopLeft or Handle.Top or Handle.TopRight) top = to.Y;
        if (handle is Handle.BottomLeft or Handle.Bottom or Handle.BottomRight) bottom = to.Y;
        return new(new Point(left, top), new Point(right, bottom));
    }

    /// <summary>Under the selection, or above it, or inside its bottom edge, whichever fits.</summary>
    private void LayoutToolbar()
    {
        if (drag == Drag.Creating || ValidSelection is not { } rect)
        {
            toolbar.Visibility = Visibility.Hidden;
            return;
        }
        sizeText.Text = SizeOf(rect);
        toolbar.Visibility = Visibility.Visible;
        toolbar.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        // The measured size includes the margin for the shadow.
        const double room = Bar.ShadowRoom, gap = 16;
        var (width, height) = (toolbar.DesiredSize.Width - MarginOf(toolbar).X, toolbar.DesiredSize.Height - MarginOf(toolbar).Y);
        var x = Math.Clamp(rect.X + rect.Width / 2 - width / 2, 8, Math.Max(8, size.Width - width - 8));
        var y = rect.Bottom + gap + height <= size.Height - 8 ? rect.Bottom + gap
            : rect.Top - gap - height >= 8 ? rect.Top - gap - height
            : rect.Bottom - gap - height;
        toolbar.Margin = new Thickness(x, y, -room, -room);
    }

    private static Point MarginOf(FrameworkElement element) =>
        new(element.Margin.Left + element.Margin.Right, element.Margin.Top + element.Margin.Bottom);

    // MARK: Drawing

    private sealed class Surface(Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context) => draw(context);
    }

    private static readonly Brush Dim = Theme.Black(0.45), LabelFill = Theme.Black(0.7), Tint = Theme.Solid(Color.FromArgb(31, Theme.Blue.R, Theme.Blue.G, Theme.Blue.B));

    private void Draw(DrawingContext context)
    {
        var detected = drag == Drag.None ? Detected : null;
        // Everything is dimmed except the selection and what's highlighted.
        Geometry dimmed = new RectangleGeometry(new Rect(size));
        foreach (var hole in new[] { selection, detected?.Rect })
            if (hole is { } rect) dimmed = new CombinedGeometry(GeometryCombineMode.Exclude, dimmed, new RectangleGeometry(rect));
        context.DrawGeometry(Dim, null, dimmed);
        // A nearly invisible fill, so the holes get mouse clicks too.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(size));

        if (detected != null) DrawDetected(context, detected);
        if (selection is { } selected)
        {
            DrawBorder(context, selected);
            if (drag == Drag.Creating)
            {
                // The live size; the toolbar shows it afterwards.
                var y = selected.Bottom + 22 < size.Height ? selected.Bottom + 16 : selected.Top - 16;
                DrawLabel(context, SizeOf(selected), new(selected.X + selected.Width / 2, y), 12);
                return;
            }
            DrawGrips(context, selected);
            if (drag == Drag.None && handle == Handle.Inside && selected.Width >= 90 && selected.Height >= 90)
            {
                var center = new Point(selected.X + selected.Width / 2, selected.Y + selected.Height / 2);
                context.DrawEllipse(Theme.Black(0.55), null, center, 22, 22);
                Icon.Draw(context, IconKind.Move, center, 20, Brushes.White);
            }
        }
        if (drag == Drag.None) DrawHint(context);
    }

    private void DrawDetected(DrawingContext context, Region region)
    {
        var rect = region.Rect;
        context.DrawRectangle(Tint, null, rect);
        if (rect.Width > 3 && rect.Height > 3) context.DrawRectangle(null, new Pen(Theme.BlueBrush, 3), Rect.Inflate(rect, -1.5, -1.5));
        var name = region.Name.Length > 60 ? region.Name[..57] + "…" : region.Name;
        var click = purpose == PickerPurpose.Screenshot ? "Click to capture" : "Click to select";
        var scroll = chain.Count > 1 ? "  ·  Scroll for bigger/smaller" : "";
        DrawLabel(context, $"{name}  ·  {SizeOf(rect)}  ·  {click}{scroll}",
            new(rect.X + rect.Width / 2, rect.Height > 120 ? rect.Top + 28 : rect.Top + rect.Height / 2), 12);
    }

    private Handle ActiveHandle => drag is Drag.Resizing or Drag.None ? handle : Handle.Outside;

    /// <summary>White with a dark outline, so it's visible on both light and dark content.</summary>
    private void DrawBorder(DrawingContext context, Rect rect)
    {
        var line = Rect.Inflate(rect, 1, 1);
        context.DrawRectangle(null, new Pen(Dim, 4), line);
        context.DrawRectangle(null, new Pen(Brushes.White, 2), line);
        // Light up the edges that the grabbed handle moves.
        var pen = new Pen(Theme.BlueBrush, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var active = ActiveHandle;
        if (active is Handle.Top or Handle.TopLeft or Handle.TopRight) context.DrawLine(pen, line.TopLeft, line.TopRight);
        if (active is Handle.Bottom or Handle.BottomLeft or Handle.BottomRight) context.DrawLine(pen, line.BottomLeft, line.BottomRight);
        if (active is Handle.Left or Handle.TopLeft or Handle.BottomLeft) context.DrawLine(pen, line.TopLeft, line.BottomLeft);
        if (active is Handle.Right or Handle.TopRight or Handle.BottomRight) context.DrawLine(pen, line.TopRight, line.BottomRight);
    }

    /// <summary>Brackets on the corners and short bars in the middle of the edges.</summary>
    private void DrawGrips(DrawingContext context, Rect rect)
    {
        const double thickness = GripThickness, half = thickness / 2, bar = 32;
        var corner = Math.Min(24, Math.Min(rect.Width, rect.Height) / 3);
        var (midX, midY) = (rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        void Draw(Handle which, params Rect[] pieces)
        {
            Geometry shape = new RectangleGeometry(pieces[0], half, half);
            foreach (var piece in pieces.Skip(1)) shape = new CombinedGeometry(shape, new RectangleGeometry(piece, half, half));
            context.DrawGeometry(null, new Pen(Dim, 2), shape);
            context.DrawGeometry(which == ActiveHandle ? Theme.BlueBrush : Brushes.White, null, shape);
        }
        double left = rect.Left - half, top = rect.Top - half, right = rect.Right + half, bottom = rect.Bottom + half;
        Draw(Handle.TopLeft, new(left, top, corner, thickness), new(left, top, thickness, corner));
        Draw(Handle.TopRight, new(right - corner, top, corner, thickness), new(right - thickness, top, thickness, corner));
        Draw(Handle.BottomLeft, new(left, bottom - thickness, corner, thickness), new(left, bottom - corner, thickness, corner));
        Draw(Handle.BottomRight, new(right - corner, bottom - thickness, corner, thickness), new(right - thickness, bottom - corner, thickness, corner));
        if (rect.Width > bar + corner * 2)
        {
            Draw(Handle.Top, new Rect(midX - bar / 2, top, bar, thickness));
            Draw(Handle.Bottom, new Rect(midX - bar / 2, bottom - thickness, bar, thickness));
        }
        if (rect.Height > bar + corner * 2)
        {
            Draw(Handle.Left, new Rect(left, midY - bar / 2, thickness, bar));
            Draw(Handle.Right, new Rect(right - thickness, midY - bar / 2, thickness, bar));
        }
    }

    /// <summary>How it works, near the top of the screen, or the bottom if the selection is up there.</summary>
    private void DrawHint(DrawingContext context)
    {
        var screenshot = purpose == PickerPurpose.Screenshot;
        if (selection is not { } rect)
        {
            DrawLabel(context, $"{(screenshot ? "Click a window or popup to capture it" : "Click a window or popup to select it")}  ·  Or drag to select any area  ·  Esc to cancel",
                new(size.Width / 2, 60), 13);
            return;
        }
        double top = 60, bottom = size.Height - 40;
        if (rect.Top <= top + 24 && rect.Bottom >= bottom - 24) return;
        DrawLabel(context, $"Drag inside to move  ·  Drag edges to resize  ·  Click a window or drag outside for a new area  ·  Enter to {(screenshot ? "capture" : "record")}",
            new(size.Width / 2, rect.Top > top + 24 ? top : bottom), 13);
    }

    private void DrawLabel(DrawingContext context, string label, Point center, double fontSize)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Font, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal), fontSize, Brushes.White, Monitor.Scale)
        { MaxTextWidth = Math.Max(60, size.Width - 40), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        // Kept on the screen when it's wider than the part it describes.
        var (width, height) = (text.Width + 20, text.Height + 8);
        var x = Math.Clamp(center.X - width / 2, 8, Math.Max(8, size.Width - width - 8));
        var y = Math.Clamp(center.Y - height / 2, 4, Math.Max(4, size.Height - height - 4));
        context.DrawRoundedRectangle(LabelFill, null, new Rect(x, y, width, height), height / 2, height / 2);
        context.DrawText(text, new(x + 10, y + 4));
    }
}
