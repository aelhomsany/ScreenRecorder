using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenRecorder.Recording;
using ScreenRecorder.UI;

namespace ScreenRecorder.SmokeTest;

/// <summary>The windows the app shows. Most checks also leave a picture to look at.</summary>
internal static class UiTests
{
    public static async Task Run(Report report)
    {
        var monitor = MonitorInfo.Primary();

        await report.Check("settings are kept", () =>
        {
            var path = System.IO.Path.Combine(report.Folder, "settings.json");
            File.Delete(path);
            var settings = Settings.Load(path);
            settings.Mode = CaptureMode.Screenshot;
            settings.Quality = VideoQuality.High;
            settings.Area = new(monitor.DeviceName, new(10, 20, 300, 200));
            settings.CopyScreenshot = false;
            settings.SaveScreenshot = false;
            settings.ScreenshotHotKey = new(HotKeyModifiers.None, Key.Snapshot);
            settings.AreaHotKey = new(HotKeyModifiers.Control | HotKeyModifiers.Shift, Key.D5);
            settings.PauseHotKey = null;
            var loaded = Settings.Load(path);
            Report.Require(loaded.Mode == CaptureMode.Screenshot && loaded.Quality == VideoQuality.High && loaded.Area == settings.Area, "something was lost");
            Report.Require(loaded.CopyScreenshot && !loaded.SaveScreenshot, "screenshots would go nowhere");
            Report.Require(loaded.ScreenshotHotKey == settings.ScreenshotHotKey && loaded.AreaHotKey == settings.AreaHotKey && loaded.PauseHotKey == null, "hotkeys were lost");
            Report.Require(loaded.RecordHotKey == Shortcut.Default(HotKeyAction.Record), "an untouched hotkey changed");
            var (text, damaged) = (File.ReadAllText(path), File.ReadAllText(path).Replace("D5\"", "What\"")); // "+" is escaped in the file
            Report.Require(damaged != text, "the hotkey isn't in the file");
            File.WriteAllText(path, damaged);
            loaded = Settings.Load(path);
            Report.Require(loaded.AreaHotKey == null && loaded.Mode == CaptureMode.Screenshot, "an unreadable hotkey lost the other settings");
            return Task.FromResult($"same after loading; {settings.ScreenshotHotKey.Label}, {settings.AreaHotKey.Label}");
        });

        await report.Check("notification area icons", () =>
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, 420, 130));
                var x = 10;
                foreach (var badge in Enum.GetValues<TrayIcon.Badge>())
                {
                    context.DrawImage(TrayIcon.Picture(badge, 3, CaptureMode.Video, 48), new Rect(x, 10, 48, 48));
                    context.DrawImage(TrayIcon.Picture(badge, 10, CaptureMode.Screenshot, 16), new Rect(x + 16, 80, 16, 16));
                    x += 58;
                }
            }
            Save(visual, 420, 130, 1, report, "ui-icons.png");
            return Task.FromResult("drawn");
        });

        await Panel(report);
        await Overlays(report, monitor);
        await Picker(report, monitor);
        await Annotator(report, monitor);
    }

    private static Recorder NewRecorder(Report report, string name)
    {
        var path = System.IO.Path.Combine(report.Folder, name);
        File.Delete(path);
        return new Recorder(Settings.Load(path));
    }

    private static async Task Panel(Report report)
    {
        var window = CaptureTests.TestWindow();
        window.Show();
        // Our own windows aren't in the list, so another program's is needed.
        using var other = System.Diagnostics.Process.Start("charmap.exe");
        using var recorder = NewRecorder(report, "panel-settings.json");
        var panel = new MenuPanel(recorder, new LoginItem(recorder.Settings), () => { });
        await report.Check("panel", async () =>
        {
            await Task.Delay(1500);
            panel.ShowPanel();
            await Report.Until(() => recorder.Windows.Count > 0, "no windows in the list");
            Report.Require(panel.IsVisible, "it isn't visible");
            // On the real screen, next to the real taskbar.
            Native.SetExcludedFromCapture(Native.Handle(panel), false);
            await Task.Delay(500);
            CaptureTests.Save(await ScreenCapture.GrabAsync(CaptureTarget.Display(MonitorInfo.Primary()), showCursor: false), report, "ui-panel-on-screen.png");
            Native.SetExcludedFromCapture(Native.Handle(panel), true);

            var sheet = (Grid)panel.Content;
            async Task Picture(string name, bool dark, Action<Settings> change)
            {
                Theme.Apply(panel.Resources, dark);
                change(recorder.Settings);
                await Task.Delay(250);
                Save(sheet, sheet.ActualWidth, sheet.ActualHeight, 2, report, $"ui-panel-{name}.png");
            }
            await Picture("video-area-light", false, s => { s.Source = CaptureSource.Area; s.Area = new(MonitorInfo.Primary().DeviceName, new(0, 0, 640, 480)); });
            await Picture("video-screen-dark", true, s => s.Source = CaptureSource.Display);
            await Picture("screenshot-window-light", false, s => { s.Mode = CaptureMode.Screenshot; s.Source = CaptureSource.Window; });
            Report.Require(!panel.Model.CanStart, "it could start without a window");

            var picker = (ComboBox)panel.FindName("WindowPicker");
            picker.SelectedIndex = 0;
            var chosen = recorder.SelectedWindow;
            Report.Require(chosen != 0, "choosing a window did nothing");
            await recorder.RefreshSources();
            await Task.Delay(100);
            Report.Require(recorder.SelectedWindow == chosen && picker.SelectedItem != null, "refreshing the list lost the chosen window");
            recorder.Report("Couldn’t start recording: this is what an error looks like, over more than one line.", "ms-settings:sound");
            await Picture("screenshot-window-dark", true, _ => { });
            recorder.Report(null);
            panel.Model.HotKeysCommand.Execute(null);
            await Picture("hotkeys-light", false, s => { s.Mode = CaptureMode.Screenshot; s.Source = CaptureSource.Display; });
            panel.Model.BeginCapture(HotKeyAction.Screenshot);
            await Picture("hotkeys-choosing-dark", true, _ => { });
            panel.Model.Capture(new(HotKeyModifiers.Control, Key.C));
            await Picture("hotkeys-refused-light", false, _ => { });
            panel.Model.EndCapture();
            await Picture("hotkeys-print-screen-light", false, s => s.ScreenshotHotKey = new(HotKeyModifiers.None, Key.Snapshot));
            recorder.Settings.ScreenshotHotKey = Shortcut.Default(HotKeyAction.Screenshot);
            panel.Model.EndCapture();
            panel.Model.HotKeysCommand.Execute(null);
            return $"{recorder.Windows.Count} windows: {string.Join("; ", recorder.Windows.Select(w => w.Name))}. Taken hotkeys: {string.Join(", ", recorder.MissingHotKeys)}";
        });
        panel.Close();
        window.Close();
        try { other.Kill(); } catch (InvalidOperationException) { }
    }

    private static async Task Overlays(Report report, MonitorInfo monitor)
    {
        var window = CaptureTests.TestWindow();
        window.Show();
        await Task.Delay(500);
        var frame = Native.VisibleFrame(Native.Handle(window));
        using var recorder = NewRecorder(report, "overlay-settings.json");
        var bubble = new CameraBubble.BubbleWindow(recorder.Settings);
        var (countdown, border, controls) = (new CountdownOverlay(), new AreaBorder(), new RecordingControls(recorder));
        await report.Check("floating controls aren't captured", async () =>
        {
            Task<BitmapSource> Grab() => ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false);
            void Expect(BitmapSource image, int x, int y, bool clear, string problem)
            {
                var color = CaptureTests.Pixel(image, x - monitor.Bounds.X, y - monitor.Bounds.Y);
                Report.Require(CaptureTests.Distance(color, CaptureTests.Background) <= 3 == clear, $"{problem} ({color})");
            }
            // Low in the window, where the block doesn't come by.
            var place = new PixelRect(frame.Right - 130, frame.Bottom - 130, 110, 110);
            bubble.ShowAt(place);
            controls.ShowAt(new(frame.X + 20, frame.Bottom - 80, controls.FittingSize(monitor).Width, controls.FittingSize(monitor).Height));
            await Task.Delay(500);
            var (stopX, stopY) = (controls.Frame.Right - (int)(28 * monitor.Scale), controls.Frame.MidY);
            var image = await Grab();
            Expect(image, place.MidX, place.MidY, false, "the camera bubble isn't in the recording");
            Expect(image, place.X + 3, place.Y + 3, true, "the camera bubble's corner isn't see-through");
            Expect(image, stopX, stopY, true, "the controls are in the picture");
            Native.SetExcludedFromCapture(Native.Handle(bubble), true); // as for a screenshot
            Native.SetExcludedFromCapture(Native.Handle(controls), false);
            await Task.Delay(500);
            image = await Grab();
            Expect(image, place.MidX, place.MidY, true, "the camera bubble is in a screenshot");
            Expect(image, stopX, stopY, false, "the controls aren't where they should be");
            Expect(image, controls.Frame.X + 2, controls.Frame.Y + 2, true, "the room around the controls isn't see-through");
            bubble.Close();

            countdown.Show(3, frame);
            await Task.Delay(300);
            countdown.Hide();
            await Task.Delay(100); // as before a recording
            Expect(await Grab(), frame.MidX, frame.MidY + 70, true, "the countdown is in the picture");

            countdown.Show(3, frame);
            border.Show(frame, monitor.Scale);
            controls.Show(frame, monitor);
            await Task.Delay(300);

            var overlays = Application.Current.Windows.OfType<OverlayWindow>().Where(overlay => overlay.IsVisible).ToList();
            Report.Require(overlays.Count >= 3, $"only {overlays.Count} overlays are visible");
            foreach (var overlay in overlays) Native.SetExcludedFromCapture(Native.Handle(overlay), false);
            await Task.Delay(500);
            CaptureTests.Save(await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false), report, "ui-overlays.png");
            return "not in the picture";
        });
        countdown.Hide();
        border.Hide();
        controls.Close();
        window.Close();
    }

    private static async Task Picker(Report report, MonitorInfo monitor)
    {
        // Character Map has buttons and a list inside, for finding parts of windows.
        using var other = System.Diagnostics.Process.Start("charmap.exe");
        await Report.Until(() => { other.Refresh(); return other.MainWindowHandle != 0; }, "Character Map didn't open");
        await Task.Delay(1000);
        var target = Native.VisibleFrame(other.MainWindowHandle);
        using var keys = new HotKeys();

        await report.Check("area picker", async () =>
        {
            var picker = new AreaPicker(keys);
            var picking = picker.Pick(null, detectElements: true, PickerPurpose.Record, showCursor: false);
            await Report.Until(() => picker.Views.Any(), "the picker didn't open");
            await Task.Delay(500);
            var view = picker.Views.First(v => v.Monitor.DeviceName == monitor.DeviceName);
            Point At(int x, int y) => new((x - monitor.Bounds.X) / monitor.Scale, (y - monitor.Bounds.Y) / monitor.Scale);

            // A part of the window.
            var point = At(target.MidX, target.MidY);
            view.Hover(point);
            await Report.Until(() => view.Chain.Count > 1, "no parts of the window were found");
            await Task.Delay(300);
            Picture(view, report, "ui-picker-part.png");
            var parts = string.Join(" < ", view.Chain.Select(part => $"{part.Name} {part.Rect.Width:0}×{part.Rect.Height:0}"));

            // A click selects it, and a drag from elsewhere replaces that.
            view.Press(point);
            view.Release(point);
            Report.Require(view.HasSelection, "a click selected nothing");
            view.Select(null);
            view.Press(new(50, 50));
            view.DragTo(new(450, 350));
            await Task.Delay(50);
            Picture(view, report, "ui-picker-drawing.png");
            view.Release(new(450, 350));
            await Task.Delay(50);
            Picture(view, report, "ui-picker-selected.png");
            view.Nudge(10, 0, resize: false);
            view.Nudge(0, -10, resize: true);
            view.Confirm();
            var picked = await picking ?? throw new InvalidOperationException("nothing was picked");
            int Pixels(double value) => (int)Math.Round(value * monitor.Scale);
            var rect = picked.Area.Rect;
            Report.Require(Math.Abs(rect.X - Pixels(50) - 10) <= 1 && Math.Abs(rect.Width - Pixels(400)) <= 1 && Math.Abs(rect.Height - Pixels(300) + 10) <= 1, $"picked {rect}");
            return $"{rect}; {parts}";
        });
        try { other.Kill(); } catch (InvalidOperationException) { }
    }

    private static async Task Annotator(Report report, MonitorInfo monitor)
    {
        await report.Check("annotations", async () =>
        {
            var screen = await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false);
            var bounds = new PixelRect(monitor.Bounds.X + 120, monitor.Bounds.Y + 80, 640, 400);
            var image = Screenshot.Crop(screen, bounds.Offset(-monitor.Bounds.X, -monitor.Bounds.Y));
            var model = new AnnotationModel(image, 1);
            Report.Require(ReferenceEquals(model.Render(), image), "an untouched screenshot was changed");

            void Draw(AnnotationTool tool, StrokeSize size, int color, params Point[] points)
            {
                model.SetTool(tool);
                model.SetSize(size);
                model.SetColor(AnnotationModel.Palette[color].Color);
                model.Press(points[0]);
                foreach (var point in points.Skip(1)) model.Drag(point);
                model.Release(points[^1]);
            }
            Draw(AnnotationTool.Pixelate, StrokeSize.Medium, 0, new(20, 20), new(200, 120));
            Draw(AnnotationTool.Arrow, StrokeSize.Medium, 0, new(240, 120), new(360, 40));
            Draw(AnnotationTool.Rectangle, StrokeSize.Small, 4, new(400, 30), new(600, 130));
            Draw(AnnotationTool.Ellipse, StrokeSize.Large, 3, new(30, 160), new(200, 260));
            Draw(AnnotationTool.Pen, StrokeSize.Medium, 5, Enumerable.Range(0, 40).Select(i => new Point(240 + i * 4, 200 + Math.Sin(i / 4.0) * 30)).ToArray());
            Draw(AnnotationTool.Highlighter, StrokeSize.Medium, 2, new(430, 200), new(520, 201), new(600, 200));
            Draw(AnnotationTool.Step, StrokeSize.Medium, 0, new Point(60, 320));
            Draw(AnnotationTool.Step, StrokeSize.Large, 2, new Point(120, 320));
            Draw(AnnotationTool.Text, StrokeSize.Medium, 1, new Point(200, 300));
            model.Type("Look at this");
            model.CommitText();
            Report.Require(model.Annotations.Count == 9, $"{model.Annotations.Count} marks instead of 9");
            Report.Require(model.Annotations[7].Number == 2, "the second step isn't number 2");
            model.Undo();
            Report.Require(model.Annotations.Count == 8, "undo did nothing");
            model.Redo();
            Report.Require(model.Annotations.Count == 9, "redo did nothing");

            var result = model.Render();
            CaptureTests.Save(result, report, "ui-annotated.png");
            Report.Require(result.PixelWidth == image.PixelWidth && result.PixelHeight == image.PixelHeight, "the size changed");
            Report.Require(CaptureTests.Distance(CaptureTests.Pixel(result, 400, 80), Theme.Blue) < 12, $"no blue edge: {CaptureTests.Pixel(result, 400, 80)}");
            Report.Require(CaptureTests.Distance(CaptureTests.Pixel(result, 620, 390), CaptureTests.Pixel(image, 620, 390)) == 0, "an untouched spot changed");
            return "9 marks, undo and redo";
        });
    }

    private static void Picture(PickerView view, Report report, string name) => Save(view, view.ActualWidth, view.ActualHeight, view.Monitor.Scale, report, name);

    /// <summary>What WPF draws, without going through the screen.</summary>
    public static void Save(Visual visual, double width, double height, double scale, Report report, string name)
    {
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        CaptureTests.Save(bitmap, report, name);
    }
}
