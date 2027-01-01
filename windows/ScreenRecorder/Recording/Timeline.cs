using System.Diagnostics;

namespace ScreenRecorder.Recording;

/// <summary>
/// Turns system time into recording time, leaving out the pauses. Everything is in 100 ns units of the
/// performance counter, the clock that both screen frames and audio packets are stamped with.
/// </summary>
internal sealed class Timeline
{
    private readonly Lock gate = new();
    private long segmentStart = -1, recorded;

    public static long Now => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    public bool IsRunning { get { lock (gate) return segmentStart >= 0; } }

    /// <summary>How much has been recorded so far.</summary>
    public long Position { get { lock (gate) return segmentStart < 0 ? recorded : recorded + Math.Max(0, Now - segmentStart); } }

    public void Start(long at)
    {
        lock (gate) if (segmentStart < 0) segmentStart = at;
    }

    public void Pause(long at)
    {
        lock (gate)
        {
            if (segmentStart < 0) return;
            recorded += Math.Max(0, at - segmentStart);
            segmentStart = -1;
        }
    }

    /// <summary>The recording time of a moment in the running segment; negative if it's from before the segment. Null while paused.</summary>
    public long? Map(long systemTime)
    {
        lock (gate)
        {
            if (segmentStart < 0) return null;
            return systemTime < segmentStart ? -1 : recorded + systemTime - segmentStart;
        }
    }
}
