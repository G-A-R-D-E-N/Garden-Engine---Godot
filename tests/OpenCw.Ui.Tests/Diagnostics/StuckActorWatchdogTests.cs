using OpenCommonwealth.Core.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

public sealed class StuckActorWatchdogTests
{
    [Fact]
    public void TriggersWhenActorMovesLessThan5CmOver2SecondsWithTargetFartherThanHalfMeter()
    {
        var watchdog = new StuckActorWatchdog();
        var origin = new DiagVector3(1.0, 0.0, 1.0);
        var target = new DiagVector3(4.0, 0.0, 1.0);

        Assert.Null(watchdog.UpdateActor("Nora", origin, target, 0.0, "Travel"));
        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(1.02, 0.0, 1.0), target, 1.0, "Travel"));
        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(1.04, 0.0, 1.0), target, 1.99, "Travel"));

        var report = watchdog.UpdateActor("Nora", new DiagVector3(1.04, 0.0, 1.0), target, 2.0, "Travel", blockedByDoor: true);

        Assert.NotNull(report);
        Assert.Equal("Nora", report.ActorId);
        Assert.True(report.DistanceToTargetMeters > 0.5);
        Assert.True(report.DisplacementMeters < 0.05);
        Assert.Equal(2.0, report.StuckSeconds, precision: 3);
        Assert.Equal("Travel", report.State);
        Assert.True(report.BlockedByDoor);
    }

    [Fact]
    public void ResetsWindowWhenActorMakesProgress()
    {
        var watchdog = new StuckActorWatchdog();
        var target = new DiagVector3(10.0, 0.0, 0.0);

        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(0.0, 0.0, 0.0), target, 0.0));
        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(0.02, 0.0, 0.0), target, 1.5));
        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(0.10, 0.0, 0.0), target, 2.0));
        Assert.Null(watchdog.UpdateActor("Nora", new DiagVector3(0.11, 0.0, 0.0), target, 3.5));

        var report = watchdog.UpdateActor("Nora", new DiagVector3(0.12, 0.0, 0.0), target, 4.1);
        Assert.NotNull(report);
        Assert.Equal(2.1, report.StuckSeconds, precision: 3);
    }

    [Fact]
    public void DoesNotTriggerWhenNearTargetOrTargetCleared()
    {
        var watchdog = new StuckActorWatchdog();
        var pos = new DiagVector3(0.0, 0.0, 0.0);
        var closeTarget = new DiagVector3(0.4, 0.0, 0.0);

        Assert.Null(watchdog.UpdateActor("Nora", pos, closeTarget, 0.0));
        Assert.Null(watchdog.UpdateActor("Nora", pos, closeTarget, 3.0));
        Assert.Equal(0, watchdog.TrackedActorCount);

        var farTarget = new DiagVector3(5.0, 0.0, 0.0);
        Assert.Null(watchdog.UpdateActor("Nora", pos, farTarget, 4.0));
        Assert.Equal(1, watchdog.TrackedActorCount);

        Assert.Null(watchdog.UpdateActor("Nora", pos, null, 5.0));
        Assert.Equal(0, watchdog.TrackedActorCount);
    }

    [Fact]
    public void RespectsCooldownBetweenRepeatedStuckReports()
    {
        var watchdog = new StuckActorWatchdog(reportCooldownSeconds: 5.0);
        var pos = new DiagVector3(0.0, 0.0, 0.0);
        var target = new DiagVector3(3.0, 0.0, 0.0);

        Assert.Null(watchdog.UpdateActor("Nora", pos, target, 0.0));
        Assert.NotNull(watchdog.UpdateActor("Nora", pos, target, 2.0));
        Assert.Null(watchdog.UpdateActor("Nora", pos, target, 4.0));
        Assert.Null(watchdog.UpdateActor("Nora", pos, target, 6.9));
        Assert.NotNull(watchdog.UpdateActor("Nora", pos, target, 7.0));
    }

    [Fact]
    public void RemoveActorAndClearDropTrackingState()
    {
        var watchdog = new StuckActorWatchdog();
        var pos = new DiagVector3(0.0, 0.0, 0.0);
        var target = new DiagVector3(3.0, 0.0, 0.0);

        watchdog.UpdateActor("Nora", pos, target, 0.0);
        watchdog.UpdateActor("Codsworth", pos, target, 0.0);
        Assert.Equal(2, watchdog.TrackedActorCount);

        Assert.True(watchdog.RemoveActor("Nora"));
        Assert.False(watchdog.RemoveActor("Nora"));
        Assert.Equal(1, watchdog.TrackedActorCount);

        watchdog.Clear();
        Assert.Equal(0, watchdog.TrackedActorCount);
    }
}
