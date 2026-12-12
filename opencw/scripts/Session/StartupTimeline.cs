using System.Diagnostics;
using Godot;

namespace OpenCommonwealth;

internal static class StartupTimeline
{
    private static readonly Stopwatch Clock = new();
    private static ulong _startFrame;

    internal static bool Running => Clock.IsRunning;

    internal static void Begin(string what)
    {
        Clock.Restart();
        _startFrame = Engine.GetProcessFrames();
        GD.Print($"[Startup] +0.0s {what}");
    }

    internal static void Mark(string what)
    {
        if (!Clock.IsRunning) return;
        GD.Print(Line(what, Clock.Elapsed.TotalSeconds, Engine.GetProcessFrames() - _startFrame));
    }

    internal static T Time<T>(string what, Func<T> step)
    {
        if (!Clock.IsRunning) return step();
        long start = Stopwatch.GetTimestamp();
        try { return step(); }
        finally { Mark($"{what} (main thread {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms)"); }
    }

    internal static void Time(string what, Action step) => Time(what, () => { step(); return 0; });

    internal static void End(string what)
    {
        Mark(what);
        Clock.Reset();
    }

    internal static string Line(string what, double seconds, ulong frames) =>
        System.FormattableString.Invariant($"[Startup] +{seconds:0.0}s {what} [{frames} frames{(frames > 0 ? $", avg {seconds * 1000.0 / frames:0} ms/frame" : "")}]");
}
