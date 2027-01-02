using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScreenRecorder.Recording;
using ScreenRecorder.UI;

namespace ScreenRecorder.SmokeTest;

/// <summary>The app used the way a person would, with real mouse and key presses.</summary>
internal static class AppTests
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nint extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    private static async Task Click(FrameworkElement element)
    {
        var (x, y) = Middle(element);
        await Click(x, y, x, y);
    }

    private static (int X, int Y) Middle(FrameworkElement element)
    {
        var point = element.PointToScreen(new(element.ActualWidth / 2, element.ActualHeight / 2));
        return ((int)point.X, (int)point.Y);
    }

    private static async Task Click(int x, int y, int toX, int toY)
    {
        SetCursorPos(x, y);
        await Task.Delay(300);
        mouse_event(2, 0, 0, 0, 0);
        await Task.Delay(100);
        for (var i = 1; i <= 5; i++)
        {
            SetCursorPos(x + (toX - x) * i / 5, y + (toY - y) * i / 5);
            await Task.Delay(40);
        }
        mouse_event(4, 0, 0, 0, 0);
        await Task.Delay(200);
    }

    private static async Task Press(params Key[] keys)
    {
        foreach (var key in keys) { keybd_event((byte)KeyInterop.VirtualKeyFromKey(key), 0, 0, 0); await Task.Delay(30); }
        foreach (var key in keys.Reverse()) { keybd_event((byte)KeyInterop.VirtualKeyFromKey(key), 0, 2, 0); await Task.Delay(30); }
        await Task.Delay(200);
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? Find<T>(child)) is { } found) return found;
        }
        return null;
    }

    private static Task HotKey(Key key) => Press(Key.LeftCtrl, Key.LeftAlt, Key.LWin, key);

    public static async Task Run(Report report)
    {
        var path = System.IO.Path.Combine(report.Folder, "app-settings.json");
        File.Delete(path);
        var settings = Settings.Load(path);
        settings.RevealWhenDone = false;
        settings.Countdown = false;
        settings.ScreenshotFolder = report.Folder;
        using var recorder = new Recorder(settings);
        var monitor = MonitorInfo.Primary();
        using var other = System.Diagnostics.Process.Start("charmap.exe");
        await Report.Until(() => { other.Refresh(); return other.MainWindowHandle != 0; }, "Character Map didn't open");
        await Task.Delay(1000);
        var target = Native.VisibleFrame(other.MainWindowHandle);

        var toggled = 0;
        var bar = new FloatingBar(recorder, () => toggled++);
        await report.Check("floating bar", async () =>
        {
            Task Shown(string after) => Report.Until(() => bar.IsVisible, $"the bar isn't there {after}");
            async Task PickerOpens(FrameworkElement button, string name)
            {
                await Click(button);
                await Report.Until(() => recorder.Picker.Views.Any(), $"{name} didn't open the picker");
                Report.Require(!bar.IsVisible, $"the bar is in the way of {name}");
                await Task.Delay(300);
                await Press(Key.Escape);
                await Shown($"after {name}");
                await Task.Delay(200);
            }
            bool Inside() => monitor.WorkArea.Inflate(13).Contains(bar.Frame);

            await Shown("at first");
            await Task.Delay(300);
            Report.Require(Inside(), $"it's at {bar.Frame}");
            var (redX, redY) = Middle(bar.Record);
            async Task<bool> Visible(string? name)
            {
                await Task.Delay(400);
                var image = await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: false);
                if (name != null) CaptureTests.Save(image, report, name);
                // Near the pill's left end, beside its icon.
                return CaptureTests.Distance(CaptureTests.Pixel(image, redX - (int)(bar.Record.ActualWidth / 2 - 7) - monitor.Bounds.X, redY - monitor.Bounds.Y), Theme.Red) < 12;
            }
            Report.Require(!await Visible(null), "it's in a capture");
            Native.SetExcludedFromCapture(Native.Handle(bar), false);
            Report.Require(await Visible("app-floating-bar.png"), "it isn't on the screen");
            Native.SetExcludedFromCapture(Native.Handle(bar), true);

            var focused = GetForegroundWindow();
            await Click(bar.More);
            Report.Require(toggled == 1, "the options button did nothing");
            Report.Require(GetForegroundWindow() == focused, "it took the focus");
            await PickerOpens(bar.Screenshot, "Screenshot");
            await PickerOpens(bar.Area, "Area");

            var before = bar.Frame;
            var (gripX, gripY) = Middle(bar.Grip);
            await Click(gripX, gripY, gripX + 100, gripY - 200);
            Report.Require(Math.Abs(bar.Frame.X - before.X - 100) <= 1 && Math.Abs(bar.Frame.Y - before.Y + 200) <= 1, $"dragged from {before} to {bar.Frame}");
            Report.Require(settings.BarX == bar.Frame.MidX, "its place isn't remembered");
            (gripX, gripY) = Middle(bar.Grip);
            await Click(gripX, gripY, monitor.Bounds.X + 1, monitor.Bounds.Y + 1);
            Report.Require(Inside(), $"it can be dragged off the screen, to {bar.Frame}");

            await Click(bar.Record);
            await Report.Until(() => recorder.State == RecorderState.Recording, $"Record didn't start ({recorder.ErrorMessage})");
            Report.Require(!bar.IsVisible && settings.Source == CaptureSource.Display, "the bar is still there, or it records something else");
            await Task.Delay(1000);
            await recorder.Discard();
            await Shown("after recording");

            await Click(bar.Dismiss);
            await Task.Delay(500);
            Report.Require(!bar.IsVisible && !settings.FloatingBar, "× didn't hide it");
            settings.FloatingBar = true;
            await Shown("after turning it on again");
            return $"{before.Width}×{before.Height}";
        });

        await report.Check("screenshot with hotkey, click, annotation and Enter", async () =>
        {
            settings.DetectElements = false;
            await HotKey(Key.S);
            await Report.Until(() => recorder.Picker.Views.Any(), "the hotkey didn't open the picker");
            await Task.Delay(500);
            await Click(target.MidX, target.MidY, target.MidX, target.MidY);
            await Report.Until(() => recorder.Annotation.IsOpen, $"the annotation tools didn't open ({recorder.ErrorMessage})");
            await Task.Delay(500);
            Report.Require(!bar.IsVisible, "the floating bar is over the annotation tools");
            var window = recorder.Annotation.Window!;
            await Click(target.X + 40, target.Y + 60, target.X + 200, target.Y + 160); // an arrow
            await Press(Key.T);
            await Click(target.X + 60, target.Y + 200, target.X + 60, target.Y + 200);
            await Press(Key.H);
            await Press(Key.I);
            var content = (FrameworkElement)window.Content;
            UiTests.Save(content, content.ActualWidth, content.ActualHeight, monitor.Scale, report, "app-annotating.png");
            await Press(Key.Enter); // finishes the text
            Report.Require(recorder.Annotation.IsOpen, "Enter in the text box closed the tools");
            await Press(Key.Enter); // saves
            await Report.Until(() => recorder.LastScreenshot != null, $"nothing was saved ({recorder.ErrorMessage})");
            var saved = BitmapFrame.Create(new Uri(recorder.LastScreenshot!), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Report.Require(saved.PixelWidth == target.Width && saved.PixelHeight == target.Height, $"{saved.PixelWidth}×{saved.PixelHeight} instead of {target.Width}×{target.Height}");
            await Report.Until(() => Clipboard.ContainsImage(), "it isn't on the clipboard");
            File.Move(recorder.LastScreenshot!, System.IO.Path.Combine(report.Folder, "app-screenshot.png"), overwrite: true);
            return $"{saved.PixelWidth}×{saved.PixelHeight}";
        });

        await report.Check("Esc closes the picker", async () =>
        {
            await HotKey(Key.S);
            await Report.Until(() => recorder.Picker.Views.Any(), "the hotkey didn't open the picker");
            await Task.Delay(300);
            await Press(Key.Escape);
            await Report.Until(() => !recorder.Picker.Views.Any() && recorder.State == RecorderState.Idle, "it's still open");
            return "closed";
        });

        await report.Check("choosing hotkeys", async () =>
        {
            var panel = new MenuPanel(recorder, new LoginItem(settings), () => { });
            const string SnippingSetting = "PrintScreenKeyForSnippingEnabled";
            using var keyboard = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard");
            var snippingSetting = keyboard.GetValue(SnippingSetting);
            try
            {
                async Task Choose(HotKeyAction action)
                {
                    if (!panel.IsVisible) panel.ShowPanel();
                    await Report.Until(() => GetForegroundWindow() == Native.Handle(panel), "the panel isn't in front");
                    await Task.Delay(300);
                    if (!panel.Model.ShowsHotKeys)
                    {
                        panel.HotKeysButton.BringIntoView();
                        await Task.Delay(200);
                        await Click(panel.HotKeysButton);
                        Report.Require(panel.Model.ShowsHotKeys, "the list didn't open");
                    }
                    var row = (FrameworkElement)panel.HotKeyList.ItemContainerGenerator.ContainerFromIndex((int)action);
                    row.BringIntoView();
                    await Task.Delay(200);
                    await Click(Find<System.Windows.Controls.Button>(row)!);
                    Report.Require(panel.Model.Capturing == action, $"a click doesn't wait for {action}'s keys");
                }
                async Task Opens(string what, params Key[] keys)
                {
                    panel.HidePanel();
                    await Press(keys);
                    await Report.Until(() => recorder.Picker.Views.Any(), $"{what} didn't open the picker");
                    await Task.Delay(300);
                    await Press(Key.Escape);
                    await Report.Until(() => !recorder.Picker.Views.Any() && recorder.State == RecorderState.Idle, "the picker is still open");
                }

                await Choose(HotKeyAction.Screenshot);
                await Press(Key.LeftCtrl, Key.C);
                Report.Require(panel.Model is { Capturing: not null, HasHotKeyProblem: true }, "Ctrl+C was accepted");
                await HotKey(Key.R);
                Report.Require(panel.Model is { Capturing: not null, HasHotKeyProblem: true } && recorder.State == RecorderState.Idle, $"a hotkey that's in use was accepted, or started recording ({recorder.State})");
                await Press(Key.LeftCtrl, Key.LeftShift, Key.D9);
                Report.Require(panel.Model.Capturing == null && settings.ScreenshotHotKey?.Label == "Ctrl+Shift+9", $"it's {settings.ScreenshotHotKey?.Label}");
                await Opens("the new hotkey", Key.LeftCtrl, Key.LeftShift, Key.D9);
                await HotKey(Key.S);
                await Task.Delay(500);
                Report.Require(!recorder.Picker.Views.Any(), "the old hotkey still works");

                await Choose(HotKeyAction.Screenshot);
                await Press(Key.LeftCtrl, Key.LeftAlt, Key.LWin, Key.D);
                Report.Require(settings.ScreenshotHotKey?.Label == "Ctrl+Alt+Win+D", $"with Win it's {settings.ScreenshotHotKey?.Label}");
                // In Windows 11, Print Screen opens the Snipping Tool too. The panel says so, until that's turned off.
                settings.ScreenshotHotKey = new(HotKeyModifiers.None, Key.Snapshot);
                var snipping = panel.Model.SnippingToolHasKey;
                Report.Require(snippingSetting != null || snipping == Environment.OSVersion.Version.Build >= 22621, $"the Snipping Tool has the key: {snipping}");
                keyboard.SetValue(SnippingSetting, 0, Microsoft.Win32.RegistryValueKind.DWord);
                Report.Require(!panel.Model.SnippingToolHasKey, "turning the Snipping Tool's key off makes no difference");
                settings.ScreenshotHotKey = Shortcut.Default(HotKeyAction.Screenshot);
                await Choose(HotKeyAction.Screenshot);
                var printScreen = (byte)KeyInterop.VirtualKeyFromKey(Key.Snapshot);
                keybd_event(printScreen, 0, 0, 0);
                await Task.Delay(150); // as long as a person takes
                keybd_event(printScreen, 0, 2, 0);
                await Task.Delay(300);
                Report.Require(panel.Model.Capturing == null && settings.ScreenshotHotKey?.Label == "Print Screen", $"Print Screen gave {settings.ScreenshotHotKey?.Label}");
                Report.Require(recorder.MissingHotKeys.Count == 0, $"taken: {string.Join(", ", recorder.MissingHotKeys)}");
                await Opens("Print Screen", Key.Snapshot);

                await Choose(HotKeyAction.Pause);
                await Press(Key.Escape);
                Report.Require(panel.IsVisible && panel.Model.Capturing == null && settings.PauseHotKey == Shortcut.Default(HotKeyAction.Pause), "Esc changed it, or closed the panel");
                await Choose(HotKeyAction.Pause);
                await Press(Key.Back);
                Report.Require(panel.Model.Capturing == null && settings.PauseHotKey == null, "Backspace didn't turn it off");

                // Holding the new keys down repeats them, which mustn't set off the hotkey they've just become.
                await Choose(HotKeyAction.Record);
                for (var i = 0; i < 10; i++) { keybd_event((byte)KeyInterop.VirtualKeyFromKey(Key.F9), 0, 0, 0); await Task.Delay(40); }
                keybd_event((byte)KeyInterop.VirtualKeyFromKey(Key.F9), 0, 2, 0);
                await Task.Delay(300);
                Report.Require(settings.RecordHotKey?.Label == "F9" && recorder.State == RecorderState.Idle, $"holding {settings.RecordHotKey?.Label} down: {recorder.State}");

                // Another app takes a hotkey while it's free. Its keys never get to the panel.
                await Choose(HotKeyAction.Area);
                await Press(Key.LeftCtrl, Key.LeftShift, Key.F8);
                Report.Require(settings.AreaHotKey?.Label == "Ctrl+Shift+F8" && recorder.MissingHotKeys.Count == 0, $"it's {settings.AreaHotKey?.Label}");
                using (var otherApp = new HotKeys())
                {
                    await Choose(HotKeyAction.Area);
                    var pressed = 0;
                    Report.Require(otherApp.Register(HotKeyModifiers.Control | HotKeyModifiers.Shift, Key.F8, () => pressed++) != null, "Ctrl+Shift+F8 is taken here");
                    await Press(Key.LeftCtrl, Key.LeftShift, Key.F8);
                    Report.Require(pressed == 1 && panel.Model.Capturing == HotKeyAction.Area && panel.Model.HotKeyNote!.Contains("another app"), "no hint that another app gets the keys");
                    await Press(Key.Escape);
                    Report.Require(recorder.MissingHotKeys.SequenceEqual(["Ctrl+Shift+F8"]) && panel.Model.HotKeyNote!.Contains("already used by another app"), $"no word about a hotkey that's taken: {panel.Model.HotKeyNote}");
                }
                await Choose(HotKeyAction.Area);
                panel.HidePanel();
                Report.Require(panel.Model.Capturing == null && !recorder.ChoosingHotKey, "closing the panel doesn't stop waiting for keys");

                panel.Model.ResetHotKeysCommand.Execute(null);
                Report.Require(Enum.GetValues<HotKeyAction>().All(action => settings.HotKey(action) == Shortcut.Default(action)) && recorder.MissingHotKeys.Count == 0, "Reset didn't bring them all back");
                await Opens("the original hotkey", Key.LeftCtrl, Key.LeftAlt, Key.LWin, Key.S);
                return $"chosen, refused, turned off and reset; the Snipping Tool has Print Screen: {snipping}";
            }
            catch
            {
                CaptureTests.Save(await ScreenCapture.GrabAsync(CaptureTarget.Display(monitor), showCursor: true), report, "app-hotkeys-failed.png");
                throw;
            }
            finally
            {
                panel.Close();
                if (snippingSetting != null) keyboard.SetValue(SnippingSetting, snippingSetting);
                else keyboard.DeleteValue(SnippingSetting, throwOnMissingValue: false);
                foreach (var action in Enum.GetValues<HotKeyAction>()) settings.SetHotKey(action, Shortcut.Default(action));
            }
        });

        await report.Check("area recording with hotkeys", async () =>
        {
            settings.Countdown = true;
            await HotKey(Key.A);
            await Report.Until(() => recorder.Picker.Views.Any(), "the hotkey didn't open the picker");
            await Task.Delay(500);
            await Click(monitor.Bounds.X + 200, monitor.Bounds.Y + 150, monitor.Bounds.X + 700, monitor.Bounds.Y + 450);
            await Press(Key.Right);
            await Press(Key.Enter);
            await Report.Until(() => recorder.State == RecorderState.CountingDown, "no countdown");
            await Report.Until(() => recorder.State == RecorderState.Recording, $"it isn't recording ({recorder.ErrorMessage})");
            await Task.Delay(2000);
            await HotKey(Key.P);
            Report.Require(recorder.State == RecorderState.Paused, "it isn't paused");
            await Task.Delay(1000);
            await HotKey(Key.P);
            await Report.Until(() => recorder.State == RecorderState.Recording, "it didn't resume");
            await Task.Delay(1000);
            await HotKey(Key.R);
            await Report.Until(() => recorder.State == RecorderState.Idle, "it didn't stop");
            Report.Require(recorder.LastRecording != null, $"nothing was saved ({recorder.ErrorMessage})");
            var duration = await CaptureTests.Duration(recorder.LastRecording!);
            Report.Require(duration is > 2.5 and < 5, $"it lasts {duration:0.00} s");
            File.Copy(recorder.LastRecording!, System.IO.Path.Combine(report.Folder, "app-recording.mp4"), overwrite: true);
            return $"{System.IO.Path.GetFileName(recorder.LastRecording)}, {duration:0.00} s, area {settings.Area!.Rect}";
        });

        await report.Check("discarding a recording", async () =>
        {
            (settings.Countdown, settings.Source) = (false, CaptureSource.Display);
            var before = Directory.GetFiles(Files.RecordingsFolder).Length;
            await recorder.Start();
            await Task.Delay(1000);
            await recorder.Discard();
            Report.Require(Directory.GetFiles(Files.RecordingsFolder).Length == before, "it left a file behind");
            return "nothing left";
        });

        await report.Check("Windows shuts down while recording", async () =>
        {
            var before = Directory.GetFiles(Files.RecordingsFolder);
            await recorder.Start();
            Report.Require(recorder.State == RecorderState.Recording, $"it isn't recording ({recorder.ErrorMessage})");
            await Task.Delay(1500);
            recorder.FinishNow();
            var added = Directory.GetFiles(Files.RecordingsFolder).Except(before).Single();
            return $"{System.IO.Path.GetFileName(added)}, {await CaptureTests.Duration(added):0.00} s";
        });
        bar.Close();
        try { other.Kill(); } catch (InvalidOperationException) { }
    }
}
