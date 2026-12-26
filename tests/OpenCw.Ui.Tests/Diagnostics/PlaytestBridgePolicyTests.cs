using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests.Diagnostics;

public sealed class PlaytestBridgePolicyTests
{
    [Fact]
    public void IsClientDisconnect_ClassifiesSocketAndWrappedIoExceptions()
    {
        Assert.True(PlaytestBridgeHttp.IsClientDisconnect(new SocketException((int)SocketError.ConnectionAborted)));
        Assert.True(PlaytestBridgeHttp.IsClientDisconnect(new IOException("aborted", new SocketException((int)SocketError.ConnectionReset))));
        Assert.True(PlaytestBridgeHttp.IsClientDisconnect(new ObjectDisposedException("stream")));
        Assert.True(PlaytestBridgeHttp.IsClientDisconnect(new OperationCanceledException()));
        Assert.False(PlaytestBridgeHttp.IsClientDisconnect(new InvalidOperationException("bug")));
        Assert.False(PlaytestBridgeHttp.IsClientDisconnect(new IOException("disk full")));
    }

    [Fact]
    public void ReasonPhrase_IncludesForbiddenAndStandardCodes()
    {
        Assert.Equal("OK", PlaytestBridgeHttp.ReasonPhrase(200));
        Assert.Equal("Bad Request", PlaytestBridgeHttp.ReasonPhrase(400));
        Assert.Equal("Forbidden", PlaytestBridgeHttp.ReasonPhrase(403));
        Assert.Equal("Not Found", PlaytestBridgeHttp.ReasonPhrase(404));
        Assert.Equal("Method Not Allowed", PlaytestBridgeHttp.ReasonPhrase(405));
        Assert.Equal("Service Unavailable", PlaytestBridgeHttp.ReasonPhrase(503));
        Assert.Equal("Internal Server Error", PlaytestBridgeHttp.ReasonPhrase(500));
    }

    [Fact]
    public void IsTrustedRequest_AllowsLoopbackWithoutOriginOnly()
    {
        Assert.True(PlaytestBridgeHttp.IsTrustedRequest(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Host"] = "127.0.0.1:41234",
        }));
        Assert.True(PlaytestBridgeHttp.IsTrustedRequest(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Host"] = "localhost:41234",
        }));
        Assert.False(PlaytestBridgeHttp.IsTrustedRequest(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Host"] = "127.0.0.1:41234",
            ["Origin"] = "http://evil.example",
        }));
        Assert.False(PlaytestBridgeHttp.IsTrustedRequest(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Host"] = "192.168.1.5:41234",
        }));
    }

    [Fact]
    public void PumpCoordinator_RetriesInstallAfterFailureOrRemoval()
    {
        var coordinator = new PlaytestBridgePumpCoordinator();
        int scheduled = 0;

        Assert.Throws<InvalidOperationException>(() =>
            coordinator.EnsureInstallScheduled(isPumpAlive: false, () => throw new InvalidOperationException("tree not ready")));

        Assert.True(coordinator.EnsureInstallScheduled(isPumpAlive: false, () => scheduled++));
        Assert.False(coordinator.EnsureInstallScheduled(isPumpAlive: false, () => scheduled++));
        Assert.Equal(1, scheduled);

        coordinator.CompleteInstallAttempt();
        Assert.False(coordinator.EnsureInstallScheduled(isPumpAlive: true, () => scheduled++));
        Assert.Equal(1, scheduled);

        Assert.True(coordinator.EnsureInstallScheduled(isPumpAlive: false, () => scheduled++));
        Assert.Equal(2, scheduled);
    }

    [Fact]
    public void PumpCoordinator_CoalescesDeferredDrainsAndIsolatesWorkErrors()
    {
        var coordinator = new PlaytestBridgePumpCoordinator();
        int drainSchedules = 0;
        int ran = 0;
        int errors = 0;

        coordinator.Enqueue(() => throw new InvalidOperationException("boom"), () => drainSchedules++);
        coordinator.Enqueue(() => ran++, () => drainSchedules++);
        Assert.Equal(1, drainSchedules);
        Assert.Equal(2, coordinator.QueuedCount);

        int executed = coordinator.Drain(_ => errors++);
        Assert.Equal(2, executed);
        Assert.Equal(1, ran);
        Assert.Equal(1, errors);
        Assert.Equal(0, coordinator.QueuedCount);

        coordinator.Enqueue(() => ran++, () => drainSchedules++);
        Assert.Equal(2, drainSchedules);
        Assert.Equal(1, coordinator.Drain());
        Assert.Equal(2, ran);
    }

    [Fact]
    public void ScreenshotScheduler_CompletesOnPostDrawAndUnsubscribes()
    {
        var scheduler = new PlaytestScreenshotScheduler();
        int subscribes = 0;
        int unsubscribes = 0;
        var tcs = new TaskCompletionSource<(int, object)>();

        scheduler.Enqueue("shot.png", tcs, nowMs: 1000, fallbackDelayMs: 2500, () => subscribes++);
        Assert.Equal(1, subscribes);
        Assert.True(scheduler.IsSubscribed);
        Assert.Equal(1, scheduler.PendingCount);

        string? capturedMode = null;
        int captured = scheduler.CompleteOnPostDraw(
            (path, mode) =>
            {
                capturedMode = mode;
                return (200, new { ok = true, path, captureMode = mode });
            },
            () => unsubscribes++);

        Assert.Equal(1, captured);
        Assert.Equal("frame_post_draw", capturedMode);
        Assert.Equal(1, unsubscribes);
        Assert.False(scheduler.IsSubscribed);
        Assert.True(tcs.Task.IsCompleted);
        Assert.Equal(200, tcs.Task.Result.Item1);
    }

    [Fact]
    public void ScreenshotScheduler_FallsBackWhenPostDrawDoesNotFire()
    {
        var scheduler = new PlaytestScreenshotScheduler();
        int subscribes = 0;
        int unsubscribes = 0;
        var tcs = new TaskCompletionSource<(int, object)>();

        scheduler.Enqueue("shot.png", tcs, nowMs: 1000, fallbackDelayMs: 2500, () => subscribes++);

        int early = scheduler.FlushExpired(3499, (_, _) => (200, new { ok = true }), () => unsubscribes++);
        Assert.Equal(0, early);
        Assert.True(scheduler.IsSubscribed);
        Assert.False(tcs.Task.IsCompleted);

        string? capturedMode = null;
        int flushed = scheduler.FlushExpired(
            3500,
            (path, mode) =>
            {
                capturedMode = mode;
                return (200, new { ok = true, path, captureMode = mode });
            },
            () => unsubscribes++);

        Assert.Equal(1, flushed);
        Assert.Equal("viewport_fallback", capturedMode);
        Assert.Equal(1, unsubscribes);
        Assert.False(scheduler.IsSubscribed);
        Assert.True(tcs.Task.IsCompleted);
        Assert.Equal(200, tcs.Task.Result.Item1);
    }

    [Fact]
    public void ScreenshotScheduler_SkipsAlreadyTimedOutRequestsAndCancelsOnExit()
    {
        var scheduler = new PlaytestScreenshotScheduler();
        int subscribes = 0;
        int unsubscribes = 0;
        var timedOut = new TaskCompletionSource<(int, object)>();
        var active = new TaskCompletionSource<(int, object)>();

        scheduler.Enqueue("late.png", timedOut, nowMs: 1000, fallbackDelayMs: 2500, () => subscribes++);
        scheduler.Enqueue("live.png", active, nowMs: 1000, fallbackDelayMs: 2500, () => subscribes++);
        Assert.Equal(1, subscribes);

        timedOut.TrySetResult((503, new { ok = false, error = "timeout" }));
        scheduler.CancelAll("pump exited", () => unsubscribes++);

        Assert.Equal(1, unsubscribes);
        Assert.Equal(0, scheduler.PendingCount);
        Assert.Equal(503, active.Task.Result.Item1);
    }

    [Fact]
    public void HoldReleaseGate_WaitsForBothTimerAndMinPhysicsFrames()
    {
        var gate = new PlaytestHoldReleaseGate(minPhysicsFrames: 2);
        Assert.False(gate.OnTimerElapsed());
        Assert.False(gate.OnPhysicsFrame());
        Assert.True(gate.OnPhysicsFrame());
        Assert.False(gate.OnPhysicsFrame());

        var normalGate = new PlaytestHoldReleaseGate(minPhysicsFrames: 2);
        Assert.False(normalGate.OnPhysicsFrame());
        Assert.False(normalGate.OnPhysicsFrame());
        Assert.True(normalGate.OnTimerElapsed());
        Assert.False(normalGate.OnTimerElapsed());
    }

    [Fact]
    public void ActionHoldTracker_SupersedesOlderHolds()
    {
        var tracker = new PlaytestActionHoldTracker();
        var first = tracker.Claim("attack");
        Assert.True(first());

        var second = tracker.Claim("attack");
        Assert.False(first());
        Assert.True(second());
    }
}
