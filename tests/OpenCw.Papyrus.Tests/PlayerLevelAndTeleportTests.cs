using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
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
            facts: new LiveActorFacts(null!, null!, null!, PlayerLevel: () => level));

        Assert.True(actors.TryGetActorLevel("000014:Fallout4.esm", out var read));
        Assert.Equal(7, read);
        level = 8;
        Assert.True(actors.TryGetActorLevel("000014:fallout4.esm", out read));
        Assert.Equal(8, read);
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
