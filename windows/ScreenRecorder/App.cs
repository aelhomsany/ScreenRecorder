using System.Windows;
using System.Windows.Threading;
using ScreenRecorder.UI;

namespace ScreenRecorder;

/// <summary>Lives in the notification area: no taskbar button and no main window.</summary>
internal sealed class App : Application
{
    private const string ShowEvent = "ScreenRecorder.Show";

    private readonly Recorder recorder;
    private readonly MenuPanel panel;
    private readonly TrayIcon icon;
    private readonly FloatingBar bar;
    private bool quitting;

    [STAThread]
    private static void Main(string[] args)
    {
        var inBackground = args.Contains(LoginItem.BackgroundArgument);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
        using var only = new Mutex(true, "ScreenRecorder.Running", out var isFirst);
        if (!isFirst)
        {
            // Already running: open that one's panel instead.
            if (inBackground) return;
            Native.AllowSetForegroundWindow(-1);
            show.Set();
            return;
        }
        var app = new App();
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(app.panel.ShowPanel), null, -1, executeOnlyOnce: false);
        if (!inBackground) app.Dispatcher.BeginInvoke(app.panel.ShowPanel, DispatcherPriority.ApplicationIdle);
        app.Run();
        GC.KeepAlive(only);
    }

    private App()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LoadStyles(this);
        DispatcherUnhandledException += (_, e) =>
        {
            Log.Error("Unexpected error", e.Exception);
            recorder?.Report($"Something went wrong: {e.Exception.Message}");
            e.Handled = true; // a recording in progress is worth more than a clean crash
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Crashed", e.ExceptionObject as Exception);

        var settings = Settings.Load(Settings.DefaultPath);
        recorder = new Recorder(settings);
        panel = new MenuPanel(recorder, new LoginItem(settings), () => _ = Quit());
        icon = new TrayIcon(recorder, panel.Toggle);
        bar = new FloatingBar(recorder, panel.Toggle);
        recorder.PropertyChanged += (_, change) =>
        {
            // Something went wrong while the panel was closed, so say it.
            if (change.PropertyName == nameof(Recorder.State) && recorder is { State: RecorderState.Idle, ErrorMessage: not null } && !quitting) panel.ShowPanel();
        };
        SessionEnding += (_, _) => recorder.FinishNow();
        Exit += (_, _) => { bar.Close(); icon.Dispose(); recorder.Dispose(); };
        Log.Info($"Started {typeof(App).Assembly.GetName().Version} on Windows {Environment.OSVersion.Version}");
    }

    internal static void LoadStyles(Application app) =>
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("pack://application:,,,/ScreenRecorder;component/UI/Styles.xaml") });

    /// <summary>A recording in progress is saved first.</summary>
    private async Task Quit()
    {
        if (quitting) return;
        quitting = true;
        panel.HidePanel();
        await recorder.CancelCountdown();
        await recorder.Stop();
        while (recorder.State is RecorderState.Starting or RecorderState.Stopping)
        {
            await Task.Delay(50);
            await recorder.Stop();
        }
        Shutdown();
    }
}
