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

        await report.Check("screenshot with hotkey, click, annotation and Enter", async () =>
        {
            settings.DetectElements = false;
            await HotKey(Key.S);
            await Report.Until(() => recorder.Picker.Views.Any(), "the hotkey didn't open the picker");
            await Task.Delay(500);
            await Click(target.MidX, target.MidY, target.MidX, target.MidY);
            await Report.Until(() => recorder.Annotation.IsOpen, $"the annotation tools didn't open ({recorder.ErrorMessage})");
            await Task.Delay(500);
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
        try { other.Kill(); } catch (InvalidOperationException) { }
    }
}
