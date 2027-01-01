namespace ScreenRecorder;

/// <summary>A small text log at %LOCALAPPDATA%\ScreenRecorder\log.txt, for when something goes wrong.</summary>
internal static class Log
{
    private static readonly Lock Gate = new();

    public static string Path { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenRecorder", "log.txt");

    public static void Info(string message) => Write("info ", message);
    public static void Error(string message, Exception? error = null) => Write("error", error == null ? message : $"{message}: {error}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000) File.Move(Path, Path + ".old", overwrite: true);
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
