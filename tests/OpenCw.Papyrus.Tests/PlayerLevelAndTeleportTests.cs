using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PlayerLevelAndTeleportTests : HostFixture
{
    [Fact]
    public void ThePlayersLevelReadsBeforeAnyActorOrRecordAnswersForPlayerRef()
    {
        var level = 7;
        var actors = new LiveActorValueService(new ActorStateService(), new ActorValueOverlay(), new ActiveMagicEffects(),
            (string actor, string value, out string source) => { source = ""; return null; },
            new LiveActorHosts(Facts: new LiveActorFacts(null!, null!, null!, PlayerLevel: () => level)));

        Assert.True(actors.TryGetActorLevel("000014:Fallout4.esm", out var read));
        Assert.Equal(7, read);
        level = 8;
        Assert.True(actors.TryGetActorLevel("000014:fallout4.esm", out read));
        Assert.Equal(8, read);
    }

    [Fact]
    public void ATrackedStatRunsItsEventOnceWhenTheLatestThresholdIsReached()
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForTrackedStatsEvent(String asStat, Int aiThreshold) native",
                "Event OnTrackedStatsEvent(String asStat, Int aiValue)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(Int aiValue) global native"),
            new ScriptSpec("Counter",
                "Scriptname Counter extends ScriptObject\n" +
                "Event OnInit()\n  RegisterForTrackedStatsEvent(\"Days Passed\", 2)\n  RegisterForTrackedStatsEvent(\"Days Passed\", 3)\nEndEvent\n" +
                "Event OnTrackedStatsEvent(String asStat, Int aiValue)\n  Probe.Ping(aiValue)\nEndEvent\n")));
        var seen = new List<int>();
        host.RegisterNative(new NativeId("Probe", "Ping"), arguments => { seen.Add((int)arguments[0].Integer); return PapyrusValue.None; });
        var registrations = new EventRegistrations();
        new ScriptEventNativeAdapters(host, gate, registrations).Bind();
        var listener = host.Attach("Counter");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        long value = 2;
        var events = new PlayerSessionEvents(registrations) { StatSource = _ => value };

        Assert.Equal(0, events.Drain(host, 1));
        value = 4;
        Assert.Equal(1, events.Drain(host, 2));
        Assert.Equal(0, events.Drain(host, 3));
        Assert.Equal(new[] { 4 }, seen);
        Assert.Empty(registrations.Of(ScriptEventNativeAdapters.TrackedStatsKind));

        var kind = ScriptEventNativeAdapters.TrackedStatsKind;
        registrations.Add(listener, kind, "A|2");
        registrations.Add(listener, kind, "B|2");
        events.StatSource = _ => { registrations.Remove(listener, kind, "B|2"); return 2; };
        Assert.Equal(1, events.Drain(host, 4));
        registrations.Add(listener, kind, "A|B|2");
        registrations.Add(listener, kind, "A|3");
        Assert.Equal(2, registrations.Of(kind).Count);
        // A target reached and undone between two drains is still delivered.
        registrations.Add(listener, kind, "C|2");
        events.StatSource = _ => 2;
        events.StatChanged("c");
        events.StatSource = _ => 0;
        Assert.Equal(1, events.Drain(host, 5));
    }

    [Fact]
    public void AStartingScriptsLastQueueSlotGoesToTheTeleportAndTheStatIsSentLater()
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Event OnPlayerTeleport()\nEndEvent",
                "Event OnTrackedStatsEvent(String asStat, Int aiValue)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Hold() global native", "Function Ping(Int aiValue) global native"),
            new ScriptSpec("Busy",
                "Scriptname Busy extends ScriptObject\n" +
                "Event OnInit()\n  Probe.Hold()\nEndEvent\n" +
                "Function Poke()\nEndFunction\n" +
                "Event OnPlayerTeleport()\n  Probe.Ping(1)\nEndEvent\n" +
                "Event OnTrackedStatsEvent(String asStat, Int aiValue)\n  Probe.Ping(aiValue)\nEndEvent\n")));
        var seen = new List<int>();
        host.RegisterNative(new NativeId("Probe", "Hold"), _ => throw new NativeWait(5), NativeTargetKind.Static);
        host.RegisterNative(new NativeId("Probe", "Ping"), arguments => { seen.Add((int)arguments[0].Integer); return PapyrusValue.None; }, NativeTargetKind.Static);
        var instance = host.Attach("Busy");
        Assert.Equal(VmStopReason.Waiting, host.Initialize(instance).Reason);
        for (var i = 1; i < RadicleScriptHost.MaxHeldEvents; ++i) Assert.Equal(VmStopReason.Waiting, host.RunEvent(instance, "Poke").Reason);
        var registrations = new EventRegistrations();
        var kind = ScriptEventNativeAdapters.TrackedStatsKind;
        registrations.Add(instance, PlayerSessionEvents.TeleportRegistrationKind, string.Empty);
        registrations.Add(instance, kind, "A|2");
        var events = new PlayerSessionEvents(registrations) { StatSource = _ => 2 };
        events.StatChanged("A");
        events.StatSource = _ => 0;
        events.RaisePlayerTeleport(1);

        Assert.Equal(1, events.Drain(host, 1));
        Assert.Single(registrations.Of(kind));
        Assert.True(host.CompleteLatent(5, PapyrusValue.None));
        for (var i = 0; i < 4; ++i) host.RunStep(256);
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal(1, events.Drain(host, 2));

        Assert.Equal(new[] { 1, 2 }, seen);
        Assert.Empty(registrations.Of(kind));
    }

    [Fact]
    public void ATeleportRunsOnPlayerTeleportOncePerDrainUntilTheScriptUnregisters()
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForPlayerTeleport() native",
                "Function UnregisterForPlayerTeleport() native",
                "Event OnPlayerTeleport()\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping() global native"),
            new ScriptSpec("Traveller",
                "Scriptname Traveller extends ScriptObject\n" +
                "Event OnInit()\n  RegisterForPlayerTeleport()\nEndEvent\n" +
                "Function Quit()\n  UnregisterForPlayerTeleport()\nEndFunction\n" +
                "Event OnPlayerTeleport()\n  Probe.Ping()\nEndEvent\n")));
        var pings = 0;
        host.RegisterNative(new NativeId("Probe", "Ping"), _ => { pings++; return PapyrusValue.None; });
        var registrations = new EventRegistrations();
        new EventRegistrationNativeAdapters(host, gate, registrations).Bind();
        var listener = host.Attach("Traveller");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        var teleports = new PlayerSessionEvents(registrations);
        long frame = 10;

        Assert.Equal(0, teleports.Drain(host, frame));
        teleports.RaisePlayerTeleport(frame);
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(1, teleports.Drain(host, frame));
        Assert.Equal(0, teleports.Drain(host, frame));
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(1, teleports.Drain(host, frame));
        Assert.Equal(2, pings);

        teleports.SkipNextPlayerTeleport();
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(0, teleports.Drain(host, frame));
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(1, teleports.Drain(host, frame));
        Assert.Equal(3, pings);

        teleports.SkipNextPlayerTeleport();
        teleports.ConsumeSkipPlayerTeleport();
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(1, teleports.Drain(host, frame));
        Assert.Equal(4, pings);

        /* Constraint: a deferred save-restore arrival raises several frames after the skip is armed and must still be swallowed. */
        teleports.SkipNextPlayerTeleport();
        teleports.RaisePlayerTeleport(frame + 1200);
        Assert.Equal(0, teleports.Drain(host, frame + 1200));
        teleports.RaisePlayerTeleport(frame + 1200);
        Assert.Equal(1, teleports.Drain(host, frame + 1200));
        Assert.Equal(5, pings);

        Assert.True(host.RunEvent(listener, "Quit").Completed, listener.Failure);
        teleports.RaisePlayerTeleport(frame);
        Assert.Equal(0, teleports.Drain(host, frame));
        Assert.Equal(5, pings);
    }
}
