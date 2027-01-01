using Microsoft.Win32;

namespace ScreenRecorder;

/// <summary>"Open at sign-in", through the per-user Run key that Settings → Apps → Startup shows.</summary>
public sealed class LoginItem
{
    private const string Name = "ScreenRecorder";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>Started this way, the app only shows its icon.</summary>
    public const string BackgroundArgument = "--background";

    public bool IsEnabled { get; private set; }
    /// <summary>It was switched off in Settings or Task Manager, which only the user can undo there.</summary>
    public bool NeedsApproval { get; private set; }
    public string? ErrorMessage { get; private set; }

    public static string InstallFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ScreenRecorder");

    /// <summary>A copy in Downloads or a build folder can be deleted, and then nothing opens at sign-in.</summary>
    public static bool IsInstalled { get; } =
        string.Equals(Path.GetDirectoryName(Environment.ProcessPath), InstallFolder, StringComparison.OrdinalIgnoreCase);

    public LoginItem(Settings settings)
    {
        // On by default, once: the first time the installed app runs. After that it's the user's choice.
        if (IsInstalled && !settings.LoginItemDefaultApplied)
        {
            settings.LoginItemDefaultApplied = true;
            SetEnabled(true);
        }
        Refresh();
    }

    public void Refresh()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            var registered = run?.GetValue(Name) is string;
            // The first byte is even when it's allowed (or there's no entry), odd when it was switched off.
            var switchedOff = approved?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) != 0;
            IsEnabled = registered && !switchedOff;
            NeedsApproval = registered && switchedOff;
        }
        catch (Exception error) { Failed(error); }
    }

    public void SetEnabled(bool enabled)
    {
        ErrorMessage = null;
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) run.SetValue(Name, $"\"{Environment.ProcessPath}\" {BackgroundArgument}");
            else run.DeleteValue(Name, throwOnMissingValue: false);
        }
        catch (Exception error) { Failed(error); }
        Refresh();
    }

    public static void OpenSettings() => Files.Open("ms-settings:startupapps");

    private void Failed(Exception error)
    {
        Log.Error("Open at sign-in", error);
        ErrorMessage = error.Message;
    }
}
