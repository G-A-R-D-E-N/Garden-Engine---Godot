using System.Globalization;
using Xunit;

namespace OpenCw.Papyrus.Tests;

internal sealed record TimelineStep(string Quest, int Stage, string Setter, Func<string>? Inject = null, double InjectAfter = 5);

internal sealed class TimelineTracker(IReadOnlyList<TimelineStep> steps, Func<string, int, bool> stageDone, double stallSeconds, Action<string> log)
{
    private int _next;
    private double _since;
    private bool _injected;

    public TimelineStep? Stalled { get; private set; }

    public bool Finished => _next >= steps.Count;

    public IEnumerable<TimelineStep> Missed => steps.Skip(_next);

    public bool Advance(double now)
    {
        while (_next < steps.Count && stageDone(steps[_next].Quest, steps[_next].Stage))
        {
            log(At(now, $"reached stage {steps[_next].Stage}"));
            _next++;
            _since = now;
            _injected = false;
        }
        if (Finished) return false;
        var step = steps[_next];
        if (!_injected && step.Inject is { } inject && now - _since >= step.InjectAfter)
        {
            _injected = true;
            log(At(now, $"inject for stage {step.Stage} ({step.Setter}): {inject()}"));
        }
        if (now - _since < stallSeconds) return true;
        Stalled = step;
        log(At(now, $"STALL: stage {step.Stage} never came; its setter is {step.Setter}"));
        return false;
    }

    public static string At(double at, string text) => string.Create(CultureInfo.InvariantCulture, $"t={at:F2}s {text}");
}

public sealed class TimelineTrackerTests
{
    [Fact]
    public void AStageThatNeverComesStopsTheRunAndIsNamed()
    {
        var done = new HashSet<int> { 10 };
        var log = new List<string>();
        var tracker = new TimelineTracker(new[] { new TimelineStep("q", 10, "a"), new TimelineStep("q", 20, "trigger X"), new TimelineStep("q", 30, "c") },
            (_, stage) => done.Contains(stage), 300, log.Add);

        Assert.True(tracker.Advance(0));
        Assert.True(tracker.Advance(299));
        Assert.False(tracker.Advance(300));

        Assert.Equal(20, tracker.Stalled?.Stage);
        Assert.Equal(new[] { 20, 30 }, tracker.Missed.Select(step => step.Stage));
        Assert.Contains("t=300.00s STALL: stage 20 never came; its setter is trigger X", log);
    }

    [Fact]
    public void AnInjectionRunsOnceAndOnlyWhileItsStageIsMissing()
    {
        var done = new HashSet<int> { 10 };
        int early = 0, late = 0;
        var tracker = new TimelineTracker(new[]
        {
            new TimelineStep("q", 10, "a", () => { early++; return "early"; }),
            new TimelineStep("q", 20, "b", () => { late++; return "late"; }),
        }, (_, stage) => done.Contains(stage), 300, _ => { });

        Assert.True(tracker.Advance(0));
        Assert.True(tracker.Advance(4));
        Assert.Equal(0, late);
        Assert.True(tracker.Advance(5));
        Assert.True(tracker.Advance(10));
        done.Add(20);
        Assert.False(tracker.Advance(11));

        Assert.Equal(0, early);
        Assert.Equal(1, late);
        Assert.True(tracker.Finished);
        Assert.Null(tracker.Stalled);
    }
}
