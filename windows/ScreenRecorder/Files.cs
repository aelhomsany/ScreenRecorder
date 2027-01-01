using System.Diagnostics;

namespace ScreenRecorder;

/// <summary>Where recordings and screenshots go, and showing them in Explorer.</summary>
internal static class Files
{
    public static string RecordingsFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ScreenRecorder");

    public static string DefaultScreenshotFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ScreenRecorder");

    /// <summary>"Recording 2026-01-31 at 14.05.09.mp4". A second one in the same second gets " 2" instead of overwriting the first.</summary>
    public static string NewPath(string folder, string kind, string extension)
    {
        Directory.CreateDirectory(folder);
        var name = $"{kind} {DateTime.Now:yyyy-MM-dd 'at' HH.mm.ss}";
        var path = Path.Combine(folder, name + extension);
        for (var number = 2; File.Exists(path); number++) path = Path.Combine(folder, $"{name} {number}{extension}");
        return path;
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Error($"Couldn't delete {path}", error); }
    }

    public static void Reveal(string path) => Run("explorer.exe", $"/select,\"{path}\"");

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Open(folder);
    }

    /// <summary>Opens a file, folder or ms-settings: page with whatever handles it.</summary>
    public static void Open(string target) => Run(target, "");

    private static void Run(string file, string arguments)
    {
        try { Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) { Log.Error($"Couldn't open {file} {arguments}", error); }
    }
}
