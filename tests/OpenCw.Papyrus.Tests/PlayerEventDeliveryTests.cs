using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PlayerEventDeliveryTests : HostFixture
{
    private const string Player = "000014:Fallout4.esm";
    private const string Effect = "000100:a.esm";
    private const string Other = "000101:a.esm";
    private const string Keyword = "000200:a.esm";
    private const string Spell = "000300:a.esm";

    private (IScriptHost Host, ScriptInstance Listener, List<int> Seen) Listening(bool waitsInOnInit = false)
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Event OnPlayerWaitStart(Float afStart, Float afEnd)\nEndEvent",
                "Event OnPlayerWaitStop(Bool abInterrupted)\nEndEvent",
                "Event OnPlayerTeleport()\nEndEvent",
                "Event OnRadiationDamage(ScriptObject akTarget, Bool abIngested)\nEndEvent",
                "Event OnMagicEffectApply(ScriptObject akTarget, ScriptObject akCaster, ScriptObject akEffect)\nEndEvent"),
            TestHosts.Stub("Actor", "ScriptObject"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("MagicEffect", "Form"),
            TestHosts.Stub("Utility", null, "Function Wait(Float afSeconds) global native"),
            TestHosts.Stub("Probe", null, "Function Ping(Int aiValue) global native"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ScriptObject\n" +
                "Event OnPlayerWaitStart(Float afStart, Float afEnd)\n  Probe.Ping(4)\nEndEvent\n" +
                "Event OnPlayerWaitStop(Bool abInterrupted)\n  Probe.Ping(5)\nEndEvent\n" +
                "Event OnRadiationDamage(ScriptObject akTarget, Bool abIngested)\n  If abIngested\n    Probe.Ping(2)\n  Else\n    Probe.Ping(1)\n  EndIf\nEndEvent\n" +
                "Event OnMagicEffectApply(ScriptObject akTarget, ScriptObject akCaster, ScriptObject akEffect)\n  Probe.Ping(3)\nEndEvent\n" +
                "Event OnFiller()\nEndEvent\n" +
                "Event OnPlayerTeleport()\n  Probe.Ping(6)\nEndEvent\n" +
                (waitsInOnInit ? "Event OnInit()\n  Utility.Wait(1.0)\nEndEvent\n" : ""))));
        var seen = new List<int>();
        host.RegisterNative(new NativeId("Probe", "Ping"), arguments => { seen.Add((int)arguments[0].Integer); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Utility", "Wait"), _ => throw new NativeWait(7));
        var listener = host.Attach("Listener");
        var initialized = host.Initialize(listener);
        Assert.True(waitsInOnInit ? initialized.Reason == VmStopReason.Waiting : initialized.Completed, listener.Failure);
        return (host, listener, seen);
    }

    [Fact]
    public void AMenuWaitRaisesTheWaitEventsAroundTheSkippedHours()
    {
        var (host, listener, seen) = Listening();
        var registrations = new EventRegistrations();
        registrations.Add(listener, TimeSkip.WaitRegistration, string.Empty);

        Assert.Null(LiveTimeSkip.Pass(registrations, host, TimeSkipKind.Wait, 1, 8, PapyrusValue.None, () => seen.Add(0)));

        Assert.Equal(new[] { 4, 0, 5 }, seen);
    }

    [Fact]
    public void ATimeSkipRefusedAfterItsStartEventsDoesNotPassTime()
    {
        var (host, listener, seen) = Listening();
        var registrations = new EventRegistrations();
        registrations.Add(listener, TimeSkip.WaitRegistration, string.Empty);

        Assert.Equal("no", LiveTimeSkip.Pass(registrations, host, TimeSkipKind.Wait, 1, 8, PapyrusValue.None, new TimePassage(() => seen.Add(0), () => "no")));

        Assert.Equal(new[] { 4, 5 }, seen);
    }

    [Fact]
    public void ATeleportRefusedDuringOnInitIsDeliveredOnceTheScriptIsReady()
    {
        var (host, listener, seen) = Listening(waitsInOnInit: true);
        var registrations = new EventRegistrations();
        var events = new PlayerSessionEvents(registrations);
        registrations.Add(listener, PlayerSessionEvents.TeleportRegistrationKind, string.Empty);
        for (var i = 0; i < RadicleScriptHost.MaxHeldEvents; i++) Assert.Equal(VmStopReason.Waiting, host.RunEvent(listener, "OnFiller").Reason);
        events.RaisePlayerTeleport(1);

        Assert.Equal(0, events.Drain(host, 1));
        Assert.True(host.CompleteLatent(7, PapyrusValue.None));
        for (var step = 0; step < 10 && listener.Lifecycle != ScriptLifecycle.Ready; ++step) host.RunStep(512);
        Assert.Equal(1, events.Drain(host, 2));
        Assert.Equal(0, events.Drain(host, 3));

        Assert.Equal(new[] { 6 }, seen);
    }

    [Fact]
    public void ARefusedTeleportIsNotDeliveredToAReplacementRegistration()
    {
        var (host, listener, seen) = Listening(waitsInOnInit: true);
        var registrations = new EventRegistrations();
        var events = new PlayerSessionEvents(registrations);
        registrations.Add(listener, PlayerSessionEvents.TeleportRegistrationKind, string.Empty);
        for (var i = 0; i < RadicleScriptHost.MaxHeldEvents; i++) Assert.Equal(VmStopReason.Waiting, host.RunEvent(listener, "OnFiller").Reason);
        events.RaisePlayerTeleport(1);
        Assert.Equal(0, events.Drain(host, 1));

        registrations.Remove(listener, PlayerSessionEvents.TeleportRegistrationKind, string.Empty);
        registrations.Add(listener, PlayerSessionEvents.TeleportRegistrationKind, string.Empty);
        Assert.True(host.CompleteLatent(7, PapyrusValue.None));
        for (var step = 0; step < 10 && listener.Lifecycle != ScriptLifecycle.Ready; ++step) host.RunStep(512);

        Assert.Equal(0, events.Drain(host, 2));
        Assert.Empty(seen);
    }

    [Fact]
    public void RadiationRunsItsEventOncePerRegistration()
    {
        var (host, listener, seen) = Listening();
        var registrations = new EventRegistrations();
        var taken = (External: false, Ingested: true);
        var events = new PlayerSessionEvents(registrations) { RadiationSource = () => { var now = taken; taken = default; return now; } };
        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);

        Assert.Equal(1, events.Drain(host, 1));
        Assert.Equal(0, events.Drain(host, 2));
        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);
        taken = (false, true);
        events.Clear();
        Assert.Equal(0, events.Drain(host, 3));
        taken = (true, false);
        Assert.Equal(1, events.Drain(host, 4));

        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);
        events.Clear();
        taken = (false, true);
        Assert.Equal(1, events.Drain(host, 5));

        Assert.Equal(new[] { 2, 1, 2 }, seen);
    }

    [Fact]
    public void AnEventRefusedDuringOnInitIsDeliveredOnceTheScriptIsReady()
    {
        var (host, listener, seen) = Listening(waitsInOnInit: true);
        var registrations = new EventRegistrations();
        var taken = (External: false, Ingested: true);
        var events = new PlayerSessionEvents(registrations) { RadiationSource = () => { var now = taken; taken = default; return now; } };
        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);
        for (var i = 0; i < RadicleScriptHost.MaxHeldEvents; i++) Assert.Equal(VmStopReason.Waiting, host.RunEvent(listener, "OnFiller").Reason);

        Assert.Equal(0, events.Drain(host, 1));
        Assert.True(host.CompleteLatent(7, PapyrusValue.None));
        for (var step = 0; step < 10 && listener.Lifecycle != ScriptLifecycle.Ready; ++step) host.RunStep(512);
        Assert.Equal(ScriptLifecycle.Ready, listener.Lifecycle);
        Assert.Equal(1, events.Drain(host, 2));
        Assert.Equal(0, events.Drain(host, 3));

        Assert.Equal(new[] { 2 }, seen);
    }

    [Fact]
    public void AHeldEventIsDroppedWhenItsRegistrationWasCancelledAndMadeAgain()
    {
        var (host, listener, seen) = Listening(waitsInOnInit: true);
        var registrations = new EventRegistrations();
        var taken = (External: false, Ingested: true);
        var events = new PlayerSessionEvents(registrations) { RadiationSource = () => { var now = taken; taken = default; return now; } };
        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);
        for (var i = 0; i < RadicleScriptHost.MaxHeldEvents; i++) Assert.Equal(VmStopReason.Waiting, host.RunEvent(listener, "OnFiller").Reason);
        Assert.Equal(0, events.Drain(host, 1));

        Assert.True(registrations.Remove(listener, PlayerSessionEvents.RadiationDamageKind, Player));
        registrations.Add(listener, PlayerSessionEvents.RadiationDamageKind, Player);
        Assert.True(host.CompleteLatent(7, PapyrusValue.None));
        for (var step = 0; step < 10 && listener.Lifecycle != ScriptLifecycle.Ready; ++step) host.RunStep(512);

        Assert.Equal(0, events.Drain(host, 2));
        Assert.Empty(seen);
        taken = (true, false);
        Assert.Equal(1, events.Drain(host, 3));
        Assert.Equal(new[] { 1 }, seen);
    }

    [Fact]
    public void AnAppliedMagicEffectRunsTheRegistrationsWhoseFiltersMatch()
    {
        var (host, listener, seen) = Listening();
        var registrations = new EventRegistrations();
        var effects = new ActiveMagicEffects();
        var events = new PlayerSessionEvents(registrations)
        {
            MagicEffects = effects,
            FilterHolds = (filter, item) => filter == Keyword && item == Effect,
        };
        var kind = PlayerSessionEvents.MagicEffectApplyKind;

        registrations.Add(listener, kind, $"{Player}|none|{Keyword}|true");
        effects.Apply(Player, Spell, Other, "Health", 1, 10);
        Assert.Equal(0, events.Drain(host, 1));
        effects.Apply(Player, Spell, Effect, "Health", 1, 10);
        Assert.Equal(1, events.Drain(host, 2));

        registrations.Add(listener, kind, $"{Player}|none|{Keyword}|false");
        effects.Apply(Player, Spell, Effect, "Health", 1, 10);
        Assert.Equal(0, events.Drain(host, 3));
        effects.Apply(Player, Spell, Other, "Health", 1, 10);
        Assert.Equal(1, events.Drain(host, 4));

        registrations.Add(listener, kind, $"{Player}|true");
        effects.Apply(Player, Spell, Effect, "Health", 1, 10);
        events.Clear();
        effects.Restore(effects.Capture());
        Assert.Equal(0, events.Drain(host, 5));
        effects.Apply(Player, Spell, Effect, "Health", 1, 10);
        effects.Dispel(Player, Spell);
        Assert.Equal(1, events.Drain(host, 6));

        registrations.Add(listener, kind, $"{Player}|true");
        events.Clear();
        effects.Apply(Player, Spell, Effect, "Health", 1, 10);
        Assert.Equal(1, events.Drain(host, 7));

        Assert.Equal(new[] { 3, 3, 3, 3 }, seen);
    }

    [Fact]
    public void EveryApplicationRunsItsRegistrationOnceHoweverLateItActivatesOrSoonItEnds()
    {
        var (host, listener, seen) = Listening();
        var registrations = new EventRegistrations();
        var effects = new ActiveMagicEffects();
        var events = new PlayerSessionEvents(registrations) { MagicEffects = effects };
        void Register() => registrations.Add(listener, PlayerSessionEvents.MagicEffectApplyKind, $"{Player}|true");

        Register();
        effects.Apply(Player, Spell, Other, "Health", 1, 100, index: 0, inactive: true);
        effects.Apply(Player, "000301:a.esm", Effect, "Health", 1, 100);
        Assert.Equal(1, events.Drain(host, 1));
        Register();
        effects.Retest(_ => true);
        Assert.Equal(1, events.Drain(host, 2));

        Register();
        effects.Retest(_ => false);
        effects.Retest(_ => true);
        Assert.Equal(0, events.Drain(host, 3));
        effects.Delivered(Player, Spell, Effect);
        Assert.Equal(1, events.Drain(host, 4));

        Register();
        effects.Apply(Player, Spell, Effect, "Health", 1, 100);
        effects.Dispel(Player, Spell);
        Assert.Equal(1, events.Drain(host, 5));

        Register();
        effects.Restore(effects.CaptureAll());
        Assert.Equal(0, events.Drain(host, 6));

        Assert.Equal(new[] { 3, 3, 3, 3 }, seen);
    }
}
