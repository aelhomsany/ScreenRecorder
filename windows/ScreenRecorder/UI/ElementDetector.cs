using System.Windows;
using System.Windows.Automation;

namespace ScreenRecorder.UI;

/// <summary>Part of a window under the pointer, in physical screen pixels.</summary>
internal sealed record DetectedElement(PixelRect Bounds, string Name);

/// <summary>
/// Finds sidebars, toolbars, panes, buttons… inside other apps' windows with UI Automation, so the area
/// picker can highlight parts of a window. Apps can be slow to answer, so it asks on its own thread and only
/// ever works on the newest question.
/// </summary>
internal sealed class ElementDetector : IDisposable
{
    private sealed class Node(AutomationElement element, PixelRect bounds)
    {
        public AutomationElement Element => element;
        public PixelRect Bounds => bounds;
        public List<Node>? Children;
        public long Fetched;
    }

    private readonly Dictionary<nint, Node?> windows = [];
    private readonly AutoResetEvent wake = new(false);
    private readonly CacheRequest request = new() { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
    private (int X, int Y, nint Window, Action<IReadOnlyList<DetectedElement>> Answer)? question;
    private volatile bool stopped;

    public ElementDetector()
    {
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.NameProperty);
        request.Add(AutomationElement.LocalizedControlTypeProperty);
        request.Add(AutomationElement.IsOffscreenProperty);
        var thread = new Thread(Run) { IsBackground = true, Name = "Element detector" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>Calls `answer` on the detector's thread with the elements at a point, smallest first. Replaces a question still waiting.</summary>
    public void Ask(int x, int y, nint window, Action<IReadOnlyList<DetectedElement>> answer)
    {
        lock (wake) question = (x, y, window, answer);
        wake.Set();
    }

    private void Run()
    {
        while (true)
        {
            wake.WaitOne();
            if (stopped) return;
            (int X, int Y, nint Window, Action<IReadOnlyList<DetectedElement>> Answer) next;
            lock (wake)
            {
                if (question is not { } asked) continue;
                next = asked;
                question = null;
            }
            try { next.Answer(Find(next.X, next.Y, next.Window)); }
            catch (Exception error) { Log.Info($"No window parts: {error.Message}"); } // the window closed, or its app doesn't answer
        }
    }

    private List<DetectedElement> Find(int x, int y, nint window)
    {
        if (!windows.TryGetValue(window, out var node))
        {
            using (request.Activate()) node = MakeNode(AutomationElement.FromHandle(window));
            windows[window] = node;
        }
        var found = new List<DetectedElement>();
        for (var depth = 0; depth < 40 && node != null && !stopped; depth++)
        {
            // Siblings can overlap; the smallest one is the most specific.
            node = Children(node).Where(child => child.Bounds.Contains(x, y)).MinBy(child => (long)child.Bounds.Width * child.Bounds.Height);
            if (node != null && found.LastOrDefault()?.Bounds != node.Bounds) found.Add(new(node.Bounds, Describe(node.Element)));
        }
        found.Reverse();
        return found;
    }

    private List<Node> Children(Node node)
    {
        // Browsers build their tree only once someone asks, so an empty answer isn't final.
        if (node.Children is { } known && (known.Count > 0 || Environment.TickCount64 - node.Fetched < 300)) return known;
        AutomationElementCollection children;
        using (request.Activate()) children = node.Element.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
        node.Fetched = Environment.TickCount64;
        return node.Children = children.Cast<AutomationElement>().Select(MakeNode).OfType<Node>().ToList();
    }

    private static Node? MakeNode(AutomationElement element)
    {
        var rect = element.Cached.BoundingRectangle;
        if (rect.IsEmpty || double.IsInfinity(rect.Width) || rect.Width < 1 || rect.Height < 1 || element.Cached.IsOffscreen) return null;
        return new(element, PixelRect.FromEdges((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom));
    }

    private static string Describe(AutomationElement element)
    {
        var (kind, name) = (element.Cached.LocalizedControlType, element.Cached.Name);
        if (string.IsNullOrEmpty(kind)) kind = "element";
        return string.IsNullOrWhiteSpace(name) ? kind : $"{kind} “{(name.Length > 30 ? name[..30] : name)}”";
    }

    public void Dispose()
    {
        stopped = true;
        wake.Set();
    }
}
