using NAudio.CoreAudioApi;
using ScreenRecorder.Recording;

namespace ScreenRecorder.SmokeTest;

internal static class AudioTests
{
    public static async Task Run(Report report)
    {
        await report.Check("audio devices", () =>
        {
            using var enumerator = new MMDeviceEnumerator();
            var names = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active).Select(device => $"{device.DataFlow} {device.FriendlyName}").ToList();
            return Task.FromResult(names.Count == 0 ? "none on this PC" : string.Join("; ", names));
        });

        // Packets with jittery timestamps must come out as one continuous sound in the right place.
        await report.Check("packets are placed on the timeline", () =>
        {
            var timeline = new Timeline();
            var start = Timeline.Now;
            timeline.Start(start);
            var input = new AudioInput(DataFlow.Render, timeline);
            var samples = new float[480 * 2];
            Array.Fill(samples, 0.5f);
            unsafe
            {
                fixed (float* data = samples)
                {
                    // 10 packets of 10 ms from 100 ms on, each up to 3 ms off.
                    for (var i = 0; i < 10; i++) input.Store((nint)data, 480, false, start + 1_000_000 + i * 100_000 + (i % 3) * 15_000);
                }
            }
            var mix = new float[14_400 * 2];
            input.AddTo(mix, 0);
            var first = Array.FindIndex(mix, value => value != 0) / 2;
            var last = Array.FindLastIndex(mix, value => value != 0) / 2;
            var gaps = mix.Skip(first * 2).Take((last - first) * 2).Count(value => value == 0);
            Report.Require(first == 4800 && last == 9599 && gaps == 0, $"heard from {first} to {last} with {gaps} gaps");
            return Task.FromResult("continuous from 100 ms to 200 ms");
        });
    }
}
