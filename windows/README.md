# Screen Recorder for Windows

The Windows version of the Mac app in this repository, with the same features. It lives in the
notification area (next to the clock) and needs Windows 10 version 2004 or later, or Windows 11.

- Record a whole display, one window (even when it's covered) or any area, at 30 or 60 fps
- System audio and microphone in one audio track; pause and resume; 3-second countdown
- Round camera bubble you can drag around, in Screen and Area recordings
- Area picker: click a window, popup or part of a window, or drag out any area; scroll for bigger
  and smaller parts; arrow keys move it by a pixel (Shift: 10, Alt: resize)
- Screenshots of a display, window or area, with a 3/5/10 s delay, saved as PNG and/or copied
- Annotate in place: arrow, rectangle, ellipse, pen, highlighter, text, numbered steps and pixelate
  (keys V A R O P H T N B), undo/redo, then Save (Enter), Copy (Ctrl+C) or Discard (Esc)
- A small bar that stays on top of other windows, with Record, Area and Screenshot, so you don't need the
  notification area. Drag it anywhere; its × or "Floating bar" in the panel turns it off
- While recording, a floating bar with the timer, Pause, Stop and Discard, never in the recording

| Hotkey (unless you choose others) | |
|--------|---|
| **Ctrl+Alt+Win+R** | start or stop recording |
| **Ctrl+Alt+Win+A** | select an area and record it |
| **Ctrl+Alt+Win+P** | pause or resume |
| **Ctrl+Alt+Win+S** | screenshot: click a window or drag an area |

To choose others, open **Hotkeys** in the panel, click one and press the new keys. Backspace turns it off.
Function keys and Print Screen work on their own; other keys need at least two of Ctrl, Alt, Shift and Win.
In Windows 11, Print Screen opens the Snipping Tool until you turn that off in Settings → Accessibility → Keyboard.

Recordings go to `Videos\ScreenRecorder`, screenshots to `Pictures\ScreenRecorder` or a folder you choose.

## Install

Download [`ScreenRecorder-Windows.zip`](https://github.com/aelhomsany/ScreenRecorder/releases/latest/download/ScreenRecorder-Windows.zip),
extract it and double-click `install.bat`. It needs nothing else, not even admin
rights. To update, choose Quit in the panel and do the same with the new zip.

## Build

On Windows, with the [.NET 10 SDK](https://dotnet.microsoft.com/download) (`winget install Microsoft.DotNet.SDK.10`):

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Install
```

Like `install.bat`, that puts it in `%LOCALAPPDATA%\Programs\ScreenRecorder` and the Start menu. It then opens when you
sign in; turn that off in its panel. `-Run` only builds and opens it.

`./build.sh` makes the same `dist/ScreenRecorder.exe`, and the zip, on a Mac or Linux PC. That exe is the whole
app. It isn't signed, so Windows may warn about it or `install.bat` when they were downloaded
(More info → Run anyway).

## Differences from the Mac app

- Videos are H.264 unless you turn off "Compatible format", because many Windows PCs can't play HEVC.
  A PC without a hardware HEVC encoder always makes H.264.
- The screen is frozen while you pick an area to record, not just for screenshots.
- A recording is one file from the start, so there's nothing to join after pausing.
- Windows 10 draws a yellow outline around what's being captured. Windows 11 doesn't.
- Detecting parts of windows needs no permission. Windows of apps that run as administrator can't be looked into.

## When something goes wrong

There's a log in `%LOCALAPPDATA%\ScreenRecorder\log.txt`. Settings are in `%APPDATA%\ScreenRecorder\settings.json`.
If there's no camera or microphone, check Settings → Privacy & security → Camera / Microphone,
"Let desktop apps access…".

## Tests

`dotnet run --project SmokeTest` uses the real app on your desktop: it takes screenshots, records, moves
the mouse and presses keys, so leave the PC alone for a minute. Add `smoke-test ui` to run one group
(`capture`, `audio`, `ui` or `app`). The report and the pictures end up in `smoke-test`.
GitHub Actions runs it on Windows Server 2022 and 2025 (`.github/workflows/windows.yml`).

## Layout

| | |
|---|---|
| `ScreenRecorder/App.cs` | Entry point, one running copy, quitting |
| `ScreenRecorder/Recorder.cs` | State, hotkeys, recording and screenshot steps |
| `ScreenRecorder/Shortcut.cs`, `HotKeys.cs` | Which keys a hotkey uses, and registering them |
| `ScreenRecorder/Recording/` | Windows.Graphics.Capture → GPU conversion → Media Foundation MP4, and audio mixing |
| `ScreenRecorder/UI/MenuPanel.xaml`, `PanelModel.cs` | The panel |
| `ScreenRecorder/UI/AreaPicker.cs`, `ElementDetector.cs` | The area picker and finding parts of windows |
| `ScreenRecorder/UI/Annotations.cs`, `AnnotationOverlay.cs` | The marks, and the window to draw them in |
| `ScreenRecorder/UI/` (the rest) | Camera bubble, floating bar, countdown, thumbnail, icons |
