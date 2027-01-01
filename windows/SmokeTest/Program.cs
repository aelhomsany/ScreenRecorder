using System.Diagnostics;
using System.Windows.Threading;
using ScreenRecorder;
using ScreenRecorder.SmokeTest;

// Runs the real app code on a real Windows desktop and checks what comes out. Needs someone signed in
// (a visible desktop), so it's run by GitHub Actions or by hand:
//
//   dotnet run --project SmokeTest [output folder] [names of groups, e.g. ui,app]
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var output = Path.GetFullPath(args.Length > 0 ? args[0] : "smoke-test");
        Directory.CreateDirectory(output);
        var only = args.Length > 1 ? args[1].Split(',') : null;

        // Everything async continues on this thread, like in the app.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        App.LoadStyles(new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown });
        var frame = new DispatcherFrame();
        var report = new Report(output);
        _ = RunAll();
        Dispatcher.PushFrame(frame);
        return report.Finish();

        async Task RunAll()
        {
            (string Name, Func<Report, Task> Run)[] groups = [("capture", CaptureTests.Run), ("audio", AudioTests.Run), ("ui", UiTests.Run), ("app", AppTests.Run)];
            foreach (var (name, run) in groups)
            {
                if (only != null && !only.Contains(name)) continue;
                await report.Check($"{name} group", async () => { await run(report); return "done"; });
            }
            frame.Continue = false;
        }
    }
}

internal sealed class Report(string folder)
{
    private readonly List<string> lines = [];
    private int failures;

    public string Folder => folder;

    /// <summary>Runs one check. It passes unless it throws; what it returns is printed.</summary>
    public async Task Check(string name, Func<Task<string>> check)
    {
        var clock = Stopwatch.StartNew();
        string line;
        try { line = $"PASS  {name}: {await check()} ({clock.ElapsedMilliseconds} ms)"; }
        catch (Exception error)
        {
            failures++;
            line = $"FAIL  {name}: {error}";
        }
        Console.WriteLine(line);
        lines.Add(line);
    }

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task Until(Func<bool> condition, string what, int milliseconds = 8000)
    {
        for (var waited = 0; !condition(); waited += 50)
        {
            Require(waited < milliseconds, $"waited too long: {what}");
            await Task.Delay(50);
        }
    }

    public int Finish()
    {
        lines.Add(failures == 0 ? "All passed" : $"{failures} failed");
        Console.WriteLine(lines[^1]);
        File.WriteAllLines(Path.Combine(folder, "report.txt"), lines);
        if (File.Exists(Log.Path)) File.Copy(Log.Path, Path.Combine(folder, "log.txt"), overwrite: true);
        return failures == 0 ? 0 : 1;
    }
}
