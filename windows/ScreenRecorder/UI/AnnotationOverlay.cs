using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace ScreenRecorder.UI;

public enum AnnotationOutcome { Save, Copy, Discard }

/// <summary>
/// Shows a screenshot right where it was taken, with the rest of that display dimmed and a toolbar below it,
/// so it can be marked up on the spot.
/// </summary>
internal sealed class AnnotationOverlay
{
    private AnnotationWindow? window;

    public bool IsOpen => window != null;
    public event Action? IsOpenChanged;
    internal AnnotationWindow? Window => window;

    /// <summary>
    /// `backdrop` is a picture of the whole display. `saveTitle` names the main button; `showsCopy` adds a
    /// separate Copy button (pointless when saving only copies).
    /// </summary>
    public void Open(CapturedShot shot, BitmapSource? backdrop, string saveTitle, bool showsCopy, Action<AnnotationOutcome, BitmapSource> done)
    {
        window?.Close();
        var model = new AnnotationModel(shot.Image, shot.Scale);
        var opened = new AnnotationWindow(model, shot, backdrop, saveTitle, showsCopy);
        window = opened;
        AnnotationOutcome? outcome = null;
        opened.Finished += chosen =>
        {
            if (outcome != null) return;
            outcome = chosen;
            var result = chosen == AnnotationOutcome.Discard ? model.Image : model.Render();
            opened.Close();
            done(chosen, result);
        };
        opened.Closed += (_, _) =>
        {
            if (window != opened) return;
            window = null;
            IsOpenChanged?.Invoke();
        };
        IsOpenChanged?.Invoke();
        opened.ShowAt(shot.Monitor.Bounds);
        opened.Activate(); // typing and the keyboard shortcuts need the focus
        Native.SetForegroundWindow(Native.Handle(opened));
    }
}

internal sealed class AnnotationWindow : Window
{
    private static readonly (AnnotationTool Tool, IconKind Icon, Key Key, string Title)[] Tools =
    [
        (AnnotationTool.Select, IconKind.Select, Key.V, "Select and move (Delete removes)"),
        (AnnotationTool.Arrow, IconKind.Arrow, Key.A, "Arrow"),
        (AnnotationTool.Rectangle, IconKind.Rectangle, Key.R, "Rectangle"),
        (AnnotationTool.Ellipse, IconKind.Ellipse, Key.O, "Ellipse"),
        (AnnotationTool.Pen, IconKind.Pen, Key.P, "Pen"),
        (AnnotationTool.Highlighter, IconKind.Highlighter, Key.H, "Highlighter"),
        (AnnotationTool.Text, IconKind.Text, Key.T, "Text"),
        (AnnotationTool.Step, IconKind.Step, Key.N, "Numbered step"),
        (AnnotationTool.Pixelate, IconKind.Pixelate, Key.B, "Pixelate (hide sensitive info)"),
    ];

    public event Action<AnnotationOutcome>? Finished;

    private readonly AnnotationModel model;
    private readonly bool showsCopy;
    private readonly Size screen;
    private readonly Rect picture;  // where the screenshot is, in DIPs from the display's corner
    private readonly double factor; // it's smaller than life if it didn't fit
    private readonly Marks marks;
    private readonly Canvas canvas;
    private readonly Border toolbar;
    private readonly List<Action> updates = []; // bring the toolbar in line with the model

    private TextBox? editor;
    private Canvas? editorGroup;
    private Vector toolbarOffset;

    public AnnotationWindow(AnnotationModel model, CapturedShot shot, BitmapSource? backdrop, string saveTitle, bool showsCopy)
    {
        (this.model, this.showsCopy) = (model, showsCopy);
        var (bounds, scale) = (shot.Monitor.Bounds, shot.Scale);
        screen = new(bounds.Width / scale, bounds.Height / scale);
        picture = Fitted(new((shot.Bounds.X - bounds.X) / scale, (shot.Bounds.Y - bounds.Y) / scale, shot.Bounds.Width / scale, shot.Bounds.Height / scale));
        factor = picture.Width / model.Size.Width;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Black;
        FontFamily = Theme.Font;
        UseLayoutRounding = true;
        Title = "Annotate Screenshot";

        canvas = new Canvas();
        if (backdrop != null) Add(new Image { Source = backdrop, Stretch = Stretch.Fill, Width = screen.Width, Height = screen.Height }, new(0, 0), exact: true);
        Add(new Rectangle { Fill = Theme.Black(0.4), Width = screen.Width, Height = screen.Height }, new(0, 0));
        Add(new Rectangle { Fill = Brushes.Black, Width = picture.Width, Height = picture.Height, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 270, Opacity = 0.5 } }, picture.TopLeft);
        // The checks behind a window's see-through corners would be distracting; the backdrop shows instead.
        Add(new Image { Source = model.Image, Stretch = Stretch.Fill, Width = picture.Width, Height = picture.Height }, picture.TopLeft, exact: factor == 1);
        marks = new Marks(this) { Width = picture.Width, Height = picture.Height, ClipToBounds = true };
        Add(marks, picture.TopLeft);
        Add(new Rectangle { Stroke = Theme.Solid(Color.FromArgb(0xCC, 255, 255, 255)), StrokeThickness = 1, Width = picture.Width + 2, Height = picture.Height + 2, IsHitTestVisible = false }, picture.TopLeft - new Vector(1, 1));

        toolbar = MakeToolbar(saveTitle);
        Add(toolbar, new(0, 0));
        Content = canvas;

        marks.MouseLeftButtonDown += (_, e) => { Focus(); marks.CaptureMouse(); model.Press(ImagePoint(e)); };
        marks.MouseMove += (_, e) => { if (marks.IsMouseCaptured) model.Drag(ImagePoint(e)); };
        marks.MouseLeftButtonUp += (_, e) => { if (marks.IsMouseCaptured) { marks.ReleaseMouseCapture(); model.Release(ImagePoint(e)); } };
        PreviewKeyDown += (_, e) => e.Handled = Handle(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        Focusable = true;
        model.Changed += Update;
        Update();
        SourceInitialized += (_, _) =>
        {
            Native.AddExStyle(Native.Handle(this), Native.WS_EX_TOOLWINDOW);
            Native.SetExcludedFromCapture(Native.Handle(this), true);
        };
        Opacity = 1;
    }

    public void ShowAt(PixelRect rect)
    {
        Native.Place(this, rect);
        Show();
        Native.Place(this, rect);
        Focus();
    }

    private void Add(FrameworkElement element, Point at, bool exact = false)
    {
        Canvas.SetLeft(element, at.X);
        Canvas.SetTop(element, at.Y);
        RenderOptions.SetBitmapScalingMode(element, exact ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        canvas.Children.Add(element);
    }

    /// <summary>Where it was captured if that's fully on this display (the usual case), otherwise scaled down to fit.</summary>
    private Rect Fitted(Rect rect)
    {
        if (Rect.Inflate(new Rect(screen), 1, 1).Contains(rect)) return rect;
        var fit = Math.Min(1, Math.Min(screen.Width * 0.9 / rect.Width, screen.Height * 0.8 / rect.Height));
        var (width, height) = (rect.Width * fit, rect.Height * fit);
        return new((screen.Width - width) / 2, (screen.Height - height) / 2, width, height);
    }

    private Point ImagePoint(MouseEventArgs e)
    {
        var point = e.GetPosition(marks);
        return new(Math.Clamp(point.X / factor, 0, model.Size.Width), Math.Clamp(point.Y / factor, 0, model.Size.Height));
    }

    private void Update()
    {
        foreach (var update in updates) update();
        marks.Cursor = model.Tool switch { AnnotationTool.Select => Cursors.Arrow, AnnotationTool.Text => Cursors.IBeam, _ => Cursors.Cross };
        marks.InvalidateVisual();
        UpdateEditor();
        PlaceToolbar();
    }

    private sealed class Marks(AnnotationWindow owner) : FrameworkElement
    {
        protected override void OnRender(DrawingContext context)
        {
            var (model, factor) = (owner.model, owner.factor);
            context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // takes the clicks
            context.PushTransform(new ScaleTransform(factor, factor));
            foreach (var mark in model.Annotations) model.Draw(context, mark);
            if (model.Draft is { Points.Count: > 1 } draft) model.Draw(context, draft);
            if (model.Selected is { } selected)
                context.DrawRoundedRectangle(null, new Pen(Theme.BlueBrush, 1.5 / factor) { DashStyle = new DashStyle([3, 2], 0) }, Rect.Inflate(selected.Bounds, 4, 4), 4, 4);
            context.Pop();
        }
    }

    // MARK: Typing text

    private void UpdateEditor()
    {
        if (model.TextDraft is not { } draft)
        {
            if (editorGroup == null) return;
            canvas.Children.Remove(editorGroup);
            (editor, editorGroup) = (null, null);
            Focus();
            return;
        }
        if (editor == null)
        {
            var placeholder = new TextBlock { Text = "Type here", Opacity = 0.5, FontWeight = FontWeights.Bold, IsHitTestVisible = false };
            var box = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), FontWeight = FontWeights.Bold,
                MinWidth = 60, AcceptsReturn = false, FocusVisualStyle = null,
            };
            var outline = new Rectangle { Stroke = Theme.BlueBrush, StrokeThickness = 1, StrokeDashArray = [4, 2], RadiusX = 3, RadiusY = 3, Margin = new Thickness(-3) };
            box.TextChanged += (_, _) =>
            {
                placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                model.Type(box.Text);
            };
            // WPF puts 2 DIPs in front of the text of a text box.
            placeholder.Margin = new Thickness(2, 0, 0, 0);
            editor = box;
            editorGroup = new Canvas { Children = { new Grid { Children = { outline, placeholder, box } } } };
            Canvas.SetLeft(editorGroup, picture.X + draft.Points[0].X * factor - 2);
            Canvas.SetTop(editorGroup, picture.Y + draft.Points[0].Y * factor);
            canvas.Children.Insert(canvas.Children.IndexOf(toolbar), editorGroup);
            System.Windows.Documents.TextElement.SetForeground(placeholder, Theme.Solid(draft.Color));
            box.Loaded += (_, _) => Keyboard.Focus(box);
        }
        var brush = Theme.Solid(draft.Color);
        editor.FontSize = draft.FontSize * factor;
        (editor.Foreground, editor.CaretBrush) = (brush, brush);
        foreach (var text in ((Grid)editorGroup!.Children[0]).Children.OfType<TextBlock>()) (text.FontSize, text.Foreground) = (editor.FontSize, brush);
    }

    // MARK: Keyboard

    /// <summary>Returns whether the key did something. While typing, only Enter and Esc do; the rest goes to the text box.</summary>
    internal bool Handle(Key key, ModifierKeys modifiers)
    {
        if (model.TextDraft != null)
        {
            if (key is not (Key.Return or Key.Escape)) return false;
            model.CommitText();
            return true;
        }
        switch (key, modifiers)
        {
            case (Key.Escape, _): RequestDiscard(); return true;
            case (Key.Return, _): Finished?.Invoke(AnnotationOutcome.Save); return true;
            case (Key.Delete or Key.Back, _): model.DeleteSelected(); return true;
            case (Key.C, ModifierKeys.Control): Finished?.Invoke(showsCopy ? AnnotationOutcome.Copy : AnnotationOutcome.Save); return true;
            case (Key.S, ModifierKeys.Control): Finished?.Invoke(AnnotationOutcome.Save); return true;
            case (Key.Z, ModifierKeys.Control): model.Undo(); return true;
            case (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) or (Key.Y, ModifierKeys.Control): model.Redo(); return true;
        }
        if (modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        foreach (var tool in Tools)
        {
            if (tool.Key != key) continue;
            model.SetTool(tool.Tool);
            return true;
        }
        return false;
    }

    private void RequestDiscard()
    {
        if (model.Annotations.Count == 0 || model.ConfirmingDiscard) Finished?.Invoke(AnnotationOutcome.Discard);
        else model.ConfirmingDiscard = true;
    }

    // MARK: Toolbar

    private Border MakeToolbar(string saveTitle)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        void Separator() => row.Children.Add(new Rectangle { Width = 1, Height = 24, Fill = Theme.BarEdge, Margin = new Thickness(9, 0, 9, 0) });
        HudButton Hud(Panel panel, object content, string help, Action action)
        {
            var button = new HudButton { Content = content, ToolTip = help, Command = new ActionCommand(action) };
            System.Windows.Automation.AutomationProperties.SetName(button, help);
            panel.Children.Add(button);
            return button;
        }

        var grip = new Border
        {
            Width = 20, Height = 34, Background = Brushes.Transparent, Cursor = Cursors.SizeAll, ToolTip = "Drag to move the toolbar", Margin = new Thickness(0, 0, 4, 0),
            Child = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 H10 M0,4 H10 M0,8 H10"), Stroke = Theme.Solid(Color.FromArgb(0x60, 255, 255, 255)), StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Point? grabbed = null;
        grip.MouseLeftButtonDown += (_, e) => { grabbed = e.GetPosition(canvas) - toolbarOffset; grip.CaptureMouse(); };
        grip.MouseMove += (_, e) => { if (grabbed is { } from) { toolbarOffset = e.GetPosition(canvas) - from; PlaceToolbar(); } };
        grip.MouseLeftButtonUp += (_, _) => { grabbed = null; grip.ReleaseMouseCapture(); };
        row.Children.Add(grip);

        foreach (var (tool, icon, key, title) in Tools)
        {
            var button = Hud(row, new Icon { Kind = icon, Size = 16 }, $"{title}  ·  {key}", () => model.SetTool(tool));
            updates.Add(() => button.IsSelected = model.Tool == tool);
        }
        Separator();

        foreach (var (name, color) in AnnotationModel.Palette)
        {
            var ring = new Ellipse { Width = 26, Height = 26, StrokeThickness = 2 };
            var swatch = new Grid { Children = { ring, new Ellipse { Width = 20, Height = 20, Fill = Theme.Solid(color), Stroke = Theme.Solid(Color.FromArgb(0x59, 255, 255, 255)), StrokeThickness = 1 } } };
            Hud(row, swatch, name, () => model.SetColor(color)).Width = 28;
            updates.Add(() => ring.Stroke = model.Color == color ? Brushes.White : Brushes.Transparent);
        }
        Separator();

        foreach (var (size, dot, title) in new[] { (StrokeSize.Small, 5, "Thin"), (StrokeSize.Medium, 9, "Medium"), (StrokeSize.Large, 14, "Thick") })
        {
            var circle = new Ellipse { Width = dot, Height = dot };
            var button = Hud(row, circle, title, () => model.SetSize(size));
            button.Tint = Theme.Solid(Color.FromArgb(0x38, 255, 255, 255));
            updates.Add(() =>
            {
                button.IsSelected = model.StrokeSize == size;
                circle.Fill = model.Color == Colors.Black ? Brushes.White : Theme.Solid(model.Color);
            });
        }
        Separator();

        var undo = Hud(row, new Icon { Kind = IconKind.Undo, Size = 15 }, "Undo  ·  Ctrl+Z", model.Undo);
        var redo = Hud(row, new Icon { Kind = IconKind.Redo, Size = 15 }, "Redo  ·  Ctrl+Shift+Z", model.Redo);
        updates.Add(() => (undo.IsEnabled, redo.IsEnabled) = (model.CanUndo && model.TextDraft == null, model.CanRedo && model.TextDraft == null));
        Separator();

        var plain = Theme.Solid(Color.FromArgb(0x26, 255, 255, 255));
        var finish = new StackPanel { Orientation = Orientation.Horizontal };
        Hud(finish, new Icon { Kind = IconKind.Close, Size = 13 }, "Discard  ·  Esc", RequestDiscard);
        void Pill(Panel panel, IconKind icon, string title, Brush fill, string help, Action action)
        {
            var button = Bar.PillButton(icon, title, fill, help, action);
            button.Height = 34;
            button.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(button);
        }
        if (showsCopy) Pill(finish, IconKind.Copy, "Copy", plain, "Copy to the clipboard and close  ·  Ctrl+C", () => Finished?.Invoke(AnnotationOutcome.Copy));
        Pill(finish, IconKind.Check, saveTitle, Theme.BlueBrush, $"{saveTitle}  ·  Enter", () => Finished?.Invoke(AnnotationOutcome.Save));

        var confirm = new StackPanel { Orientation = Orientation.Horizontal };
        confirm.Children.Add(Bar.Text(13, Brushes.White, FontWeights.Medium));
        ((TextBlock)confirm.Children[0]).Text = "Discard your annotations?";
        Pill(confirm, IconKind.Undo, "Keep Editing", plain, "Go back to the screenshot", () => model.ConfirmingDiscard = false);
        Pill(confirm, IconKind.Trash, "Discard", Theme.RedBrush, "Throw the screenshot away  ·  Esc", () => Finished?.Invoke(AnnotationOutcome.Discard));
        updates.Add(() =>
        {
            finish.Visibility = model.ConfirmingDiscard ? Visibility.Collapsed : Visibility.Visible;
            confirm.Visibility = model.ConfirmingDiscard ? Visibility.Visible : Visibility.Collapsed;
        });
        row.Children.Add(finish);
        row.Children.Add(confirm);

        return new Border
        {
            Background = Theme.Bar, BorderBrush = Theme.BarEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(6, 8, 10, 8),
            Child = row, Cursor = Cursors.Arrow,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.45 },
        };
    }

    /// <summary>Under the screenshot if there's room, else above it, else inside its bottom edge. Shrinks on small displays.</summary>
    private void PlaceToolbar()
    {
        toolbar.LayoutTransform = Transform.Identity;
        toolbar.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        var fit = Math.Min(1, (screen.Width - 16) / toolbar.DesiredSize.Width);
        if (fit < 1) toolbar.LayoutTransform = new ScaleTransform(fit, fit);
        const double gap = 14;
        var (width, height) = (toolbar.DesiredSize.Width * fit, toolbar.DesiredSize.Height * fit);
        var x = Math.Clamp(picture.X + picture.Width / 2 - width / 2, 8, Math.Max(8, screen.Width - width - 8));
        var y = picture.Bottom + gap + height <= screen.Height - 8 ? picture.Bottom + gap
            : picture.Top - gap - height >= 8 ? picture.Top - gap - height
            : Math.Min(picture.Bottom, screen.Height) - 40 - height;
        Canvas.SetLeft(toolbar, Math.Clamp(x + toolbarOffset.X, 40 - width, screen.Width - 40));
        Canvas.SetTop(toolbar, Math.Clamp(y + toolbarOffset.Y, 0, screen.Height - 30));
    }
}

/// <summary>A square toolbar button, filled with `Tint` while selected.</summary>
internal sealed class HudButton : Button
{
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(HudButton));
    public static readonly DependencyProperty TintProperty = DependencyProperty.Register(nameof(Tint), typeof(Brush), typeof(HudButton), new(Theme.BlueBrush));
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public Brush Tint { get => (Brush)GetValue(TintProperty); set => SetValue(TintProperty, value); }

    public HudButton() => Style = (Style)Application.Current.FindResource("HudButton");
}
