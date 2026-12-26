namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using System.Text;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.World;
using System.Text.Json.Nodes;

public sealed class PapyrusEventBridgeTests : HostFixture
{
    private const string Base = "000800:Quests.esp";

    private static readonly (string Key, string Status)[] Rows =
    {
        (PapyrusEventBridge.KeyPrefix + "OnActivate", "PROVEN"),
        (PapyrusEventBridge.KeyPrefix + "OnUnproven", "UNPROVEN"),
    };

    private static PapyrusOwnerId Owner(string reference) => PapyrusOwnerId.ForPlacedReference(Base, reference);

    private (PapyrusEventBridge Bridge, IScriptHost Host, List<string> Seen) Setup(HostKind kind, params string[] references)
    {
        var gate = TestHosts.Gate(Rows);
        var host = Track(TestHosts.Create(kind, gate, TestHosts.Events("RefScript", "OnInit", "OnActivate(Int p)")));
        var seen = new List<string>();
        var overrides = new ScriptOverrideRegistry(gate);
        host.Overrides = overrides;
        overrides.Register("RefScript", "OnActivate", ScriptOverrideRegistry.AnyParameterCount, context =>
        {
            seen.Add(context.Arguments.Count > 0 ? context.Arguments[0].ToString() : "");
            return OverrideResult.Handled(PapyrusValue.None);
        });

        var bridge = new PapyrusEventBridge(host, gate);
        foreach (var reference in references)
        {
            var instance = host.Attach("RefScript");
            host.Initialize(instance);
            bridge.Register(Owner(reference), instance);
        }
        return (bridge, host, seen);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AProvenEventReachesItsOwnerWithItsArguments(HostKind kind)
    {
        var (bridge, _, seen) = Setup(kind, "000A00");

        var batch = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.FromInt(42) }, Owner("000A00")));

        Assert.Equal(1, batch.Delivered);
        Assert.Equal(new[] { "42" }, seen);
        Assert.Equal(1, bridge.Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ABroadcastReachesEveryNonParkedOwner(HostKind kind)
    {
        var (bridge, _, seen) = Setup(kind, "000A00", "000A01", "000A02");

        var batch = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.FromInt(1) }));

        Assert.Equal(3, batch.Delivered);
        Assert.Equal(3, seen.Count);
        Assert.Equal(3, bridge.RegisteredOwners);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AParkedOwnerIsSkippedAndCounted(HostKind kind)
    {
        var (bridge, _, seen) = Setup(kind, "000A00", "000A01");
        bridge.Park(Owner("000A01"));

        var batch = bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.FromInt(7) }));

        Assert.Equal(1, batch.Delivered);
        Assert.Equal(1, batch.SkippedParked);
        Assert.Equal(1, seen.Count);
        Assert.Equal(1, bridge.SkippedParked);

        bridge.Unpark(Owner("000A01"));
        Assert.Equal(2, bridge.Send(new EngineEvent("OnActivate", new[] { PapyrusValue.FromInt(8) })).Delivered);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnOwnerWithoutTheHandlerIsSkipped(HostKind kind)
    {
        var gate = TestHosts.Gate(Rows);
        var host = Track(TestHosts.Create(kind, gate, TestHosts.Events("NoHandlerScript", "OnInit")));
        var bridge = new PapyrusEventBridge(host, gate);
        var instance = host.Attach("NoHandlerScript");
        host.Initialize(instance);
        bridge.Register(Owner("000A00"), instance);

        var batch = bridge.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>()));

        Assert.Equal(1, batch.NoHandler);
        Assert.Equal(0, batch.Delivered);
        Assert.Equal(1, bridge.NoHandler);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnUnknownTargetIsReported(HostKind kind)
    {
        var (bridge, _, seen) = Setup(kind, "000A00");

        var batch = bridge.Send(new EngineEvent("OnActivate", Array.Empty<PapyrusValue>(), Owner("000A09")));

        Assert.Equal(1, batch.UnknownOwner);
        Assert.Empty(seen);
        Assert.Equal(1, bridge.UnknownOwner);
    }

}

public sealed class PapyrusEventContractEmitterTests
{
    private static EvidenceRegistry Registry(params (string Key, string Status)[] rows) =>
        EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{string.Join(",", rows.Select(row => $"{{\"key\":\"{row.Key}\",\"status\":\"{row.Status}\"}}"))}]}}");

    [Fact]
    public void EachEmitterNamesItsFamilyAndTheKeyItsRouteNeeds()
    {
        var table = PapyrusEventContract.Emitters.Select(emitter => (emitter.Name, emitter.Family, emitter.FamilyKey)).ToArray();

        Assert.Equal(new[]
        {
            ("OnActivate", "reference activation", "vm.session.activation_routing"),
            ("OnInit", "script lifecycle", "vm.lifecycle.oninit_barrier"),
            ("OnTriggerEnter", "reference trigger", "event.engine_bridge"),
            ("OnTriggerLeave", "reference trigger", "event.engine_bridge"),
            ("OnLoad", "reference lifecycle", "event.reference.lifecycle"),
            ("OnCellLoad", "reference lifecycle", "event.reference.lifecycle"),
            ("OnCellAttach", "reference lifecycle", "event.reference.lifecycle"),
            ("OnCellDetach", "reference lifecycle", "event.reference.lifecycle"),
            ("OnUnload", "reference unload", "event.reference.unloaded"),
            ("OnDying", "actor death", "event.actor.direct_owner"),
            ("OnDeath", "actor death", "event.actor.direct_owner"),
            ("OnHit", "reference hit", "event.reference.hit"),
            ("Quest.OnStageSet", "quest alias stage event", "quest.alias.runtime"),
        }, table);
    }

    [Fact]
    public void ARegistryThatIsNullIsRejectedByBothClassifiers()
    {
        Assert.Throws<ArgumentNullException>(() => PapyrusEventContract.Classify(null!));
        Assert.Throws<ArgumentNullException>(() => PapyrusEventContract.Classify("OnLoad", null!));
    }

    [Fact]
    public void TheReasonNamesBothKeysAndTheirStatuses()
    {
        var registry = Registry(("event.reference.lifecycle", "ENGINE_POLICY"), ("event.OnLoad", "PROVEN"));

        var support = PapyrusEventContract.Classify("OnLoad", registry);

        Assert.Equal("OnLoad needs event.reference.lifecycle and event.OnLoad; the family key is EnginePolicy and the event key is Proven", support.Reason);
    }

    [Fact]
    public void AnAbsentKeyIsDescribedAsFailingClosed()
    {
        var support = PapyrusEventContract.Classify("OnUnload", Registry(("event.reference.unloaded", "PROVEN")));

        Assert.Equal(EventSupportState.Blocked, support.State);
        Assert.Equal("OnUnload needs event.reference.unloaded and event.OnUnload; the family key is Proven and the event key is absent, which fails closed", support.Reason);
    }

    [Fact]
    public void ABlockedKeyOutranksAnApproximatedOne()
    {
        var registry = Registry(
            ("event.reference.lifecycle", "APPROXIMATED"),
            ("event.OnLoad", "CONTRADICTED"));

        Assert.Equal(EventSupportState.Blocked, PapyrusEventContract.Classify("OnLoad", registry).State);
    }

    [Fact]
    public void AnApproximatedFamilyKeyMakesTheNameApproximatedEvenWithAProvenOwnKey()
    {
        var registry = Registry(
            ("event.reference.lifecycle", "APPROXIMATED"),
            ("event.OnLoad", "PROVEN"));

        var support = PapyrusEventContract.Classify("OnLoad", registry);

        Assert.Equal(EventSupportState.Approximated, support.State);
        Assert.True(support.Deliverable);
    }

    [Fact]
    public void BlockedAndNotEmittedStatesAreNeverDeliverable()
    {
        Assert.True(new EventSupport("n", "k", EventSupportState.Supported, "").Deliverable);
        Assert.True(new EventSupport("n", "k", EventSupportState.Approximated, "").Deliverable);
        Assert.False(new EventSupport("n", "k", EventSupportState.Blocked, "").Deliverable);
        Assert.False(new EventSupport("n", null, EventSupportState.NotEmitted, "").Deliverable);
    }

    [Fact]
    public void ANameGardenDoesNotConstructCarriesItsOwnReason()
    {
        var support = PapyrusEventContract.Classify("OnUnknown", Registry(("event.OnUnknown", "PROVEN")));

        Assert.Equal(new EventSupport("OnUnknown", null, EventSupportState.NotEmitted,
            "Garden constructs no fixed emitter for this name, so no Garden system can emit it"), support);
    }

    [Fact]
    public void TheDeliverableSetHoldsSupportedAndApproximatedNamesOnly()
    {
        var registry = Registry(
            ("event.reference.lifecycle", "ENGINE_POLICY"),
            ("event.OnLoad", "PROVEN"),
            ("event.OnCellAttach", "APPROXIMATED"),
            ("event.OnCellDetach", "UNPROVEN"));

        var names = PapyrusEventContract.Deliverable(registry);

        Assert.Equal(new[] { "OnCellAttach", "OnLoad" }, names.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("onload", names);
    }

    [Theory]
    [InlineData("OnLoad", "OnLoad")]
    [InlineData("Quest.OnStageSet", "::remote_Quest_OnStageSet")]
    [InlineData("A.B.C", "::remote_A_B.C")]
    [InlineData("", "")]
    public void HandlerNameSplitsOnlyAtTheFirstDot(string eventName, string handler)
    {
        Assert.Equal(handler, PapyrusEventContract.HandlerName(eventName));
    }

    [Theory]
    [InlineData("Quest.OnStageSet", "::REMOTE_quest_onstageset", true)]
    [InlineData("OnLoad", "ONLOAD", true)]
    [InlineData("OnLoad", "OnLoad ", false)]
    [InlineData("Quest.OnStageSet", "Quest.OnStageSet", false)]
    public void AHandlerMatchesTheCompiledNameIgnoringCase(string eventName, string handler, bool expected)
    {
        Assert.Equal(expected, PapyrusEventContract.Handles(eventName, handler));
    }

    [Fact]
    public void EveryEmitterIsClassifiedInOrdinalNameOrder()
    {
        var names = PapyrusEventContract.Classify(Registry(("k", "PROVEN"))).Select(support => support.Name).ToList();

        Assert.Equal(names.Order(StringComparer.Ordinal), names);
        Assert.Equal(PapyrusEventContract.Emitters.Count, names.Count);
        Assert.All(PapyrusEventContract.Classify(Registry(("k", "PROVEN"))),
            support => Assert.Equal(EventSupportState.Blocked, support.State));
    }
}

public class PapyrusEventContractTests
{
    private static string Registry(params string[] rows) =>
        $"{{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{string.Join(",", rows)}]}}";

    private static string Row(string key, string status) =>
        $"{{\"key\":\"{key}\",\"status\":\"{status}\"}}";

    [Fact]
    public void TheConstructedSetIsExactlyWhatTheRuntimesBuild()
    {
        var registry = EvidenceRegistry.Load(Registry(Row("event.reference.lifecycle", "ENGINE_POLICY")));

        var names = PapyrusEventContract.Classify(registry).Select(support => support.Name).ToArray();

        Assert.Equal(new[] { "OnActivate", "OnCellAttach", "OnCellDetach", "OnCellLoad", "OnDeath", "OnDying", "OnHit", "OnInit", "OnLoad", "OnTriggerEnter", "OnTriggerLeave", "OnUnload", "Quest.OnStageSet" }, names);
    }

    [Fact]
    public void ARemoteEventIsReceivedByTheCompiledRemoteHandler()
    {
        Assert.Equal("::remote_Quest_OnStageSet", PapyrusEventContract.HandlerName("Quest.OnStageSet"));
        Assert.Equal("OnLoad", PapyrusEventContract.HandlerName("OnLoad"));
        Assert.False(PapyrusEventContract.Handles("Quest.OnStageSet", "OnStageSet"));
    }

    [Fact]
    public void AHandlerMatchesItsEventCaseInsensitivelyAndByItsCompiledName()
    {
        var registry = EvidenceRegistry.Load(Registry(Row("event.reference.lifecycle", "ENGINE_POLICY")));

        Assert.Equal("OnLoad", PapyrusEventContract.Classify("onLoad", registry).Name);
        Assert.Equal("OnUnload", PapyrusEventContract.Classify("OnUnLoad", registry).Name);
        Assert.Equal("quest.alias.runtime", PapyrusEventContract.Classify("::remote_Quest_OnStageSet", registry).FamilyKey);
        Assert.Equal(EventSupportState.NotEmitted, PapyrusEventContract.Classify("::remote_Actor_OnDeath", registry).State);
    }

    [Fact]
    public void OnInitIsConstructedButNotDeliverableWithoutItsOwnRow()
    {
        var registry = EvidenceRegistry.Load(Registry(Row("vm.lifecycle.oninit_barrier", "ENGINE_POLICY")));

        var support = PapyrusEventContract.Classify("OnInit", registry);

        Assert.Equal(EventSupportState.Blocked, support.State);
        Assert.Equal("vm.lifecycle.oninit_barrier", support.FamilyKey);
    }

    [Fact]
    public void ADeliverableEventNeedsItsFamilyKeyAndItsOwnKey()
    {
        var registry = EvidenceRegistry.Load(Registry(
            Row("event.reference.lifecycle", "ENGINE_POLICY"),
            Row("event.OnLoad", "PROVEN")));

        var support = PapyrusEventContract.Classify("OnLoad", registry);

        Assert.Equal(EventSupportState.Supported, support.State);
        Assert.True(support.Deliverable);
        Assert.Equal("event.reference.lifecycle", support.FamilyKey);
    }

    [Fact]
    public void AnAllowedFamilyWithoutItsOwnKeyDeliversNothing()
    {
        var registry = EvidenceRegistry.Load(Registry(Row("event.reference.lifecycle", "ENGINE_POLICY")));

        var support = PapyrusEventContract.Classify("OnLoad", registry);

        Assert.Equal(EventSupportState.Blocked, support.State);
        Assert.False(support.Deliverable);
        Assert.Contains("absent", support.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnprovenFamilyKeyBlocksEveryNameOfThatFamily()
    {
        var registry = EvidenceRegistry.Load(Registry(
            Row("event.reference.unloaded", "UNPROVEN"),
            Row("event.OnUnload", "PROVEN")));

        var support = PapyrusEventContract.Classify("OnUnload", registry);

        Assert.Equal(EventSupportState.Blocked, support.State);
    }

    [Fact]
    public void AnApproximatedKeyIsDeliverableAndCounted()
    {
        var registry = EvidenceRegistry.Load(Registry(
            Row("event.reference.lifecycle", "ENGINE_POLICY"),
            Row("event.OnLoad", "APPROXIMATED")));

        var support = PapyrusEventContract.Classify("OnLoad", registry);

        Assert.Equal(EventSupportState.Approximated, support.State);
        Assert.True(support.Deliverable);
    }

    [Fact]
    public void ANameGardenDoesNotConstructIsNeverDeliverable()
    {
        var registry = EvidenceRegistry.Load(Registry(Row("event.OnUnknown", "PROVEN")));

        var support = PapyrusEventContract.Classify("OnUnknown", registry);

        Assert.Equal(EventSupportState.NotEmitted, support.State);
        Assert.False(support.Deliverable);
        Assert.Null(support.FamilyKey);
    }

    [Fact]
    public void TheRecordedRegistryDeliversOnlyTheActorDeathEventsToday()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var registry = EvidenceRegistry.Load(
            Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json"))));

        Assert.Equal(new[] { "OnDeath", "OnDying" }, PapyrusEventContract.Deliverable(registry).Order(StringComparer.Ordinal));
        Assert.All(PapyrusEventContract.Classify(registry).Where(support => support.Name is not ("OnDeath" or "OnDying")),
            support => Assert.Equal(EventSupportState.Blocked, support.State));
        Assert.All(new[] { "OnDeath", "OnDying" },
            name => Assert.Equal(EventSupportState.Approximated, PapyrusEventContract.Classify(name, registry).State));
    }

    [Fact]
    public void TheRecordedRegistryBindsTheCombatSystem()
    {
        var root = TestRepository.FindRoot();
        Assert.NotNull(root);
        var gate = new EvidenceGate(EvidenceRegistry.Load(
            Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root!, "docs", "proof", "papyrus-evidence-registry.json")))));

        Assert.True(gate.Gate("system.combat").Allowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActivationIsConstructedButStillNeedsItsOwnEvidence(bool ownAllowed)
    {
        var registry = EvidenceRegistry.Load(Registry(
            Row("vm.session.activation_routing", "ENGINE_POLICY"),
            Row("event.OnActivate", ownAllowed ? "ENGINE_POLICY" : "UNPROVEN")));
        var support = PapyrusEventContract.Classify("OnActivate", registry);
        Assert.Equal("vm.session.activation_routing", support.FamilyKey);
        Assert.Equal(ownAllowed, support.Deliverable);
    }
}

public sealed class ScriptEventsSaveTests : HostFixture
{
    private static readonly PapyrusOwnerId OwnerA = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000A1:Test.esm");
    private static readonly PapyrusOwnerId OwnerB = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000B2:Test.esm");

    private sealed record Tables(ScriptTimers Timers, EventRegistrations Registrations, CustomEventRegistry Custom)
    {
        public Tables() : this(new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry()) { }

        public IReadOnlyDictionary<string, byte[]> Save() => ScriptEventsSave.Sections(Timers, Registrations, Custom);

        public int Load(IReadOnlyDictionary<string, byte[]> sections, IScriptHost host) =>
            ScriptEventsSave.Restore(ScriptEventsSave.Read(sections)!, host.Instances, Timers, Registrations, Custom);
    }

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
        TestHosts.Stub("ScriptObject", null),
        new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));

    private static ScriptInstance Attach(IScriptHost host, PapyrusOwnerId? owner) => host.Attach("Plain", null, owner);

    [Fact]
    public void ATimerRegistrationAndReceiverSavedBeforeAreRestoredOntoTheLiveInstanceAndTheTimerFiresOnce()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var before = new Tables();
        Assert.True(before.Timers.Start(instance, 5, 7));
        before.Timers.Advance(2);
        before.Registrations.Add(instance, "HitEvent", "none");
        before.Custom.Register(instance, "SenderKey", "Boom");
        var save = before.Save();
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(save));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);

        var after = new Tables();
        var dropped = after.Load(read.Sections, host);
        Assert.Equal(save[ScriptEventsSave.SectionName], after.Save()[ScriptEventsSave.SectionName]);

        Assert.Equal(0, dropped);
        Assert.Equal(new[] { (instance, 7, 3.0) }, after.Timers.Scheduled);
        Assert.Equal(new[] { (instance, "HitEvent", "none") }, after.Registrations.All);
        Assert.Equal(new[] { (instance, "senderkey", "boom") }, after.Custom.Receivers);
        Assert.Empty(after.Timers.Advance(2.9));
        Assert.Equal(new[] { (instance, 7) }, after.Timers.Advance(0.2));
        Assert.Empty(after.Timers.Advance(10));
    }

    [Fact]
    public void BothClockDomainsRoundTripRemainingTimeAndDeliverTheirCallbacks()
    {
        var gate = TestHosts.Gate((ReferenceTimerNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function StartTimer(float afInterval, int aiTimerID = 0) native",
                "Function StartTimerGameTime(float afInterval, int aiTimerID = 0) native"),
            TestHosts.Stub("Probe", null, "Function Fired(int value) global native"),
            new ScriptSpec("SavedTimers", "Scriptname SavedTimers extends ScriptObject\n" +
                "Function Run()\n StartTimer(5.0, 7)\n StartTimerGameTime(8.0, 7)\nEndFunction\n" +
                "Event OnTimer(int id)\n Probe.Fired(id)\nEndEvent\n" +
                "Event OnTimerGameTime(int id)\n Probe.Fired(id + 100)\nEndEvent\n")));
        var fired = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Fired"), args => { fired.Add(args[0].Integer); return PapyrusValue.None; });
        var before = new Tables();
        var beforeGame = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        new ReferenceTimerNativeAdapters(host, gate, before.Timers, beforeGame).Bind();
        var instance = host.Attach("SavedTimers", null, OwnerA);
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(0, before.Timers.Deliver(host, 2));
        Assert.Equal(0, beforeGame.Deliver(host, 3));
        var after = new Tables();
        var afterGame = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        Assert.Equal(0, after.Load(before.Save(), host));
        Assert.Equal(0, GameTimersSave.Restore(GameTimersSave.Read(GameTimersSave.Sections(beforeGame))!, host.Instances, afterGame));
        Assert.Equal(0, after.Timers.Deliver(host, 2));
        Assert.Equal(1, after.Timers.Deliver(host, 1));
        Assert.Equal(1, afterGame.Deliver(host, 5));
        Assert.Equal(0, after.Timers.Deliver(host, 100));
        Assert.Equal(0, afterGame.Deliver(host, 100));
        Assert.Equal(new long[] { 7, 107 }, fired);
    }

    [Fact]
    public void DuplicateAndOverCapacityTimerSectionsAreRejected()
    {
        const string entry = "{\"owner\":\"o\",\"script\":\"s\",\"id\":1,\"remaining\":1}";
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize($"{{\"version\":1,\"timers\":[{entry},{entry}],\"registrations\":[],\"receivers\":[]}}"));
        var entries = string.Join(",", Enumerable.Range(0, ScriptTimers.Capacity + 1).Select(i => $"{{\"owner\":\"o\",\"script\":\"s\",\"id\":{i},\"remaining\":1}}"));
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize($"{{\"version\":1,\"timers\":[{entries}],\"registrations\":[],\"receivers\":[]}}"));
    }

    [Fact]
    public void ALoadReplacesTheTimersAndRegistrationsOfTheWorldItReplaces()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var saved = new Tables().Save();
        var live = new Tables();
        live.Timers.Start(instance, 1, 3);
        live.Registrations.Add(instance, "PlayerSleep", "none");
        live.Custom.Register(instance, "s", "e");

        live.Load(saved, host);

        Assert.Equal(0, live.Timers.Count);
        Assert.Equal(0, live.Registrations.Count);
        Assert.Empty(live.Custom.Receivers);
    }

    [Fact]
    public void AnEntryWhoseScriptIsNotLiveIsDroppedAndCounted()
    {
        var host = NewHost();
        var instance = Attach(host, OwnerA);
        var before = new Tables();
        before.Timers.Start(instance, 4, 1);
        before.Registrations.Add(instance, "HitEvent", "none");
        before.Custom.Register(instance, "s", "e");
        var save = before.Save();

        var otherHost = NewHost();
        Attach(otherHost, OwnerB);
        var after = new Tables();

        Assert.Equal(3, after.Load(save, otherHost));
        Assert.Equal(0, after.Timers.Count);
    }

    [Fact]
    public void AScriptWithNoOwnerCannotBeNamedSoItIsNotSaved()
    {
        var host = NewHost();
        var tables = new Tables();
        tables.Timers.Start(Attach(host, null), 4, 1);

        Assert.Empty(ScriptEventsSave.Read(tables.Save())!.Timers);
    }

    [Fact]
    public void AnEmptySaveStillWritesTheSectionSoALoadCanTellItFromAnOlderSave()
    {
        var tables = new Tables();

        Assert.Contains(ScriptEventsSave.SectionName, tables.Save().Keys);
        Assert.Null(ScriptEventsSave.Read(new Dictionary<string, byte[]>()));
    }

    [Fact]
    public void TheSectionRoundTripsAndRefusesMalformedInput()
    {
        var snapshot = new ScriptEventsSnapshot(new[] { new SavedTimer("placed:A#B", "Plain", 2, 1.5) }, new[] { new SavedRegistration("placed:A#B", "Plain", "HitEvent", "") }, new[] { new SavedReceiver("placed:A#B", "Plain", "s", "e") });

        var read = ScriptEventsSave.Deserialize(ScriptEventsSave.Serialize(snapshot));

        Assert.Equal(snapshot.Timers, read.Timers);
        Assert.Equal(snapshot.Registrations, read.Registrations);
        Assert.Equal(snapshot.Receivers, read.Receivers);
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize("{\"version\":2,\"timers\":[],\"registrations\":[],\"receivers\":[]}"));
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize("{\"version\":1,\"timers\":[{\"owner\":\"o\",\"script\":\"s\",\"id\":1,\"remaining\":-1}],\"registrations\":[],\"receivers\":[]}"));
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize("{\"version\":1,\"timers\":[],\"registrations\":[]}"));
        Assert.Throws<FormatException>(() => ScriptEventsSave.Deserialize("not json"));
    }
}

public sealed class ScriptEventTablesTests : HostFixture
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000A1:Test.esm");

    private sealed class Clips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new("Idle", 2f, Array.Empty<AnimationKey>());
    }

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
        TestHosts.Stub("ScriptObject", null),
        new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));

    [Fact]
    public void ClearingTheScriptEventTablesDropsStaleTimersRegistrationsAndAnimationPlayback()
    {
        var instance = NewHost().Attach("Plain", null, Owner);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        var animations = new ReferenceAnimations(new Clips());
        var attackTiming = new AttackTiming();
        Assert.True(timers.Start(instance, 5, 1));
        Assert.True(gameTimers.Start(instance, 3, 2));
        registrations.Add(instance, "HitEvent", "none");
        custom.Register(instance, "sender", "Boom");
        Assert.True(animations.Play("0000A1:Test.esm", "Idle"));
        Assert.True(animations.Register(instance, PapyrusValue.None, "sender", "Boom"));

        ScriptEventTables.Clear(timers, gameTimers, animations, attackTiming, registrations, custom);

        Assert.Equal(0, timers.Count);
        Assert.Equal(0, gameTimers.Count);
        Assert.Equal(0, registrations.Count);
        Assert.Single(custom.Receivers);
        Assert.Equal(0, animations.Playing);
        Assert.Equal(0, animations.Registered);
    }

    [Fact]
    public void ReplacingSavedCustomEventReceiversStillAllowsAFreshRegistrationAfterLoad()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, Owner);
        var custom = new CustomEventRegistry();
        custom.Register(instance, "sender", "Boom");
        ScriptEventsSave.Restore(ScriptEventsSnapshot.Empty, host.Instances, new ScriptTimers(), new EventRegistrations(), custom);
        Assert.Empty(custom.Receivers);
        custom.Register(instance, "sender", "AfterLoad");
        Assert.Single(custom.Receivers);
        Assert.Equal("afterload", custom.Receivers[0].Event);
    }

    [Fact]
    public void LoadingAnEmptyScriptEventsSectionLeavesTimersRegistrationsAndCustomEventsEmpty()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, Owner);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        Assert.True(timers.Start(instance, 5, 1));
        registrations.Add(instance, "HitEvent", "none");
        custom.Register(instance, "sender", "Boom");

        ScriptEventTables.Clear(timers, gameTimers, new ReferenceAnimations(new Clips()), new AttackTiming(), registrations, custom);
        Assert.Equal(0, timers.Count);
        Assert.Equal(0, registrations.Count);
        Assert.Single(custom.Receivers);
        ScriptEventsSave.Restore(ScriptEventsSnapshot.Empty, host.Instances, timers, registrations, custom);

        Assert.Equal(0, timers.Count);
        Assert.Equal(0, registrations.Count);
        Assert.Empty(custom.Receivers);
    }

    [Fact]
    public void ALoadWithoutScriptEventSectionsKeepsDeclaredCustomEventReceivers()
    {
        var host = NewHost();
        var sender = host.Attach("Plain", null, Owner);
        var receiver = host.Attach("Plain", null);
        var key = CustomEventNativeAdapters.SenderKey(PapyrusValue.FromObject(sender));
        var custom = new CustomEventRegistry();
        custom.Register(receiver, key, "Boom");

        ScriptEventTables.Clear(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new ReferenceAnimations(new Clips()), new AttackTiming(), new EventRegistrations(), custom);

        Assert.True(custom.SendCustom(PapyrusValue.FromObject(sender), "Boom", PapyrusValue.None));
        Assert.Equal(1, custom.Drain(host));
        Assert.Equal(0, custom.NoReceivers);
    }

    [Fact]
    public void ACustomEventSentAfterALoadWithoutEventSectionsReachesAFreshReceiver()
    {
        var host = NewHost();
        var sender = host.Attach("Plain", null, Owner);
        var receiver = host.Attach("Plain", null);
        var key = CustomEventNativeAdapters.SenderKey(PapyrusValue.FromObject(sender));
        var custom = new CustomEventRegistry();
        custom.Register(receiver, key, "Boom");

        ScriptEventTables.Clear(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new ReferenceAnimations(new Clips()), new AttackTiming(), new EventRegistrations(), custom);
        ScriptEventsSave.Restore(ScriptEventsSnapshot.Empty, host.Instances, new ScriptTimers(), new EventRegistrations(), custom);
        Assert.Empty(custom.Receivers);
        custom.Register(receiver, key, "Boom");

        Assert.True(custom.SendCustom(PapyrusValue.FromObject(sender), "Boom", PapyrusValue.None));
        Assert.Equal(1, custom.Drain(host));
        Assert.Equal(0, custom.NoReceivers);
    }
}

public sealed class ScriptSoundHandlesTests
{
    [Fact]
    public void StopTargetsOnlyTheRequestedVoiceAndClearStopsTheRest()
    {
        var handles = new ScriptSoundHandles();
        var firstStopped = 0;
        var secondStopped = 0;
        var first = handles.Add(() => firstStopped++);
        var second = handles.Add(() => secondStopped++);

        Assert.False(handles.Stop(-1));
        Assert.Equal(0, firstStopped);
        Assert.Equal(0, secondStopped);
        Assert.True(handles.Stop(first));
        Assert.Equal(1, firstStopped);
        Assert.Equal(0, secondStopped);
        Assert.False(handles.Stop(first));
        handles.Clear();
        Assert.Equal(1, secondStopped);
        Assert.False(handles.Stop(second));
    }

    [Fact]
    public void FinishedVoiceIsForgotten()
    {
        var handles = new ScriptSoundHandles();
        var stopped = false;
        var id = handles.Add(() => stopped = true);
        handles.Forget(id);
        Assert.False(handles.Stop(id));
        handles.Clear();
        Assert.False(stopped);
    }
}

public sealed class SessionMissingParentTests : HostFixture
{
    private static readonly string[] GateKeys =
    {
        QuestRuntime.StartupOrderingKey,
        "vm.session.cell_lifecycle",
        "vmad.reference_compiled_attachments",
        "vmad.reference_source",
        "owner.engine_identity",
    };

    private static readonly string[] ChainNames = { "Healthy", "QuestScript", "First", "Second", "Third" };

    private static readonly ScriptSpec[] Chain =
    {
        TestHosts.Stub("Healthy"),
        TestHosts.Stub("QuestScript", "First"),
        TestHosts.Stub("First", "Second"),
        TestHosts.Stub("Second", "Third"),
        TestHosts.Stub("Third"),
    };

    public static IEnumerable<object[]> HostDepths()
    {
        foreach (var host in TestHosts.HostKinds)
        {
            for (var depth = 0; depth < 3; depth++)
            {
                yield return new object[] { host[0], depth };
            }
        }
    }

    [Theory]
    [MemberData(nameof(HostDepths))]
    public void MissingQuestParentsBlockOnlyThatQuestBeforeAttachment(HostKind kind, int depth)
    {
        var session = Session(kind, depth);
        var result = session.StartNewGame();
        Assert.True(result.Applied);
        Assert.Contains("parent", string.Join("; ", result.Reasons), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("000800:QuestProbe.esp", Assert.Single(result.Blocked).Quest);
        Assert.Equal("Healthy", Assert.Single(session.Host.Instances).ScriptName);
        Assert.Equal(new[] { "000700:QuestProbe.esp" }, session.Quests.Started);
        Assert.Equal(1, session.Quests.AttachedScripts);
        Assert.Equal(1, session.Quests.BlockedQuests);
        Assert.Equal(1, session.Events.RegisteredOwners);
        Assert.Same(result, session.StartupResult);
    }

    [Theory]
    [MemberData(nameof(HostDepths))]
    public void MissingReferenceParentsRefuseOnlyThatScriptAndAttachItsSiblings(HostKind kind, int depth)
    {
        var session = Session(kind, depth);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        var result = session.AttachReference("Played", owner,
            "[{\"name\":\"Healthy\",\"properties\":[]},{\"name\":\"QuestScript\",\"properties\":[]}]");
        Assert.Null(result.Refusal);
        Assert.True(result.Partial);
        Assert.Equal("Healthy", Assert.Single(result.Instances).ScriptName);
        var issue = Assert.Single(result.Issues);
        Assert.Equal(("QuestScript", (string?)null), (issue.Script, issue.Property));
        Assert.Contains("parent", issue.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, session.Cells.BoundInstances);
        Assert.Equal(1, session.Events.RegisteredOwners);
        Assert.Equal((0, 1, 1), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts));
        Assert.Single(session.AttachIssues);
        Assert.Equal(0, session.FailedInitializations);
    }

    [Theory]
    [MemberData(nameof(HostDepths))]
    public void ASingleScriptWithMissingParentsRefusesTheOwnerAndAttachesNothing(HostKind kind, int depth)
    {
        var session = Session(kind, depth);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        var result = session.AttachReference("Played", owner, "[{\"name\":\"QuestScript\",\"properties\":[]}]");
        Assert.Contains("parent", result.Refusal!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.Instances);
        Assert.Empty(session.Host.Instances);
        Assert.Equal(0, session.Cells.BoundInstances);
        Assert.Equal(0, session.Events.RegisteredOwners);
        Assert.Equal(1, session.RefusedReferences);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void FullyLoadedParentsAndParentlessScriptsRemainAdmissible(HostKind kind)
    {
        var session = Session(kind, 3);
        Assert.True(session.StartNewGame().Applied);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        Assert.Null(session.AttachReference("Played", owner,
            "[{\"name\":\"Healthy\",\"properties\":[]},{\"name\":\"QuestScript\",\"properties\":[]}]").Refusal);
        Assert.Equal(4, session.Host.Instances.Count);
        Assert.Equal(0, session.RefusedReferences);
        Assert.Equal(0, session.Quests.BlockedQuests);
    }

    private GameSession Session(HostKind kind, int depth)
    {
        var gate = Gate();
        var hosted = ChainNames.Take(depth + 2).ToArray();
        var host = Hosted(kind, gate, hosted);
        var input = QuestStartupBindingTests.Input();
        input = input with { Metadata = input.Metadata! with { ScriptProperties = Array.Empty<QuestStartupProperty>() } };
        var healthy = input with { Quest = "000700:QuestProbe.esp", Scripts = new[] { "Healthy" } };
        return new GameSession(host, gate, new[] { healthy, input });
    }

    private static EvidenceGate Gate() =>
        TestHosts.Gate(GateKeys.Select(key => (key, "ENGINE_POLICY")).ToArray());

    private IScriptHost Hosted(HostKind kind, EvidenceGate gate, string[] hosted)
    {
        var pex = ConformanceScripts.Compile(Chain.Select(spec => (spec.Name, spec.Source)));
        var bytes = hosted.Select(name => pex[name]).ToArray();
        return Track(kind switch
        {
            HostKind.Radicle => new RadicleScriptHost(gate, bytes),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        });
    }
}

public sealed class SessionNativeSinksTests
{
    private static readonly ScriptSpec DebugStub = TestHosts.Stub("Debug", null,
        "Function Notification(String text) global native",
        "Function MessageBox(String text) global native");

    private static readonly ScriptSpec GameStub = TestHosts.Stub("Game", null, "Function GetPlayer() global native");

    private static GameSession Load(TempCache cache, bool notifyOnInit = false)
    {
        CacheFixture.Build(cache.Store, DebugStub, GameStub, TestHosts.Stub("Probe", null,
            notifyOnInit ? "Function OnInit()\n  Debug.Notification(\"initialized\")\nEndFunction" : "",
            "Function RunNotification()\n  Debug.Notification(\"probe\")\nEndFunction",
            "Function RunMessageBox()\n  Debug.MessageBox(\"probe\")\nEndFunction",
            "Function RunGetPlayer()\n  Game.GetPlayer()\nEndFunction"));
        return GameSessionLoader.Load(cache.Store);
    }

    private static ScriptInstance Ready(GameSession session)
    {
        var instance = session.Host.Attach("Probe");
        Assert.True(session.Host.Initialize(instance).Completed);
        return instance;
    }

    [Fact]
    public void CacheLoadedOnInitReachesTheNotificationSinkBecauseRadicleDoesNotGateParameters()
    {
        using var cache = new TempCache();
        using var session = Load(cache, notifyOnInit: true);
        var instance = session.Host.Attach("Probe");
        var result = session.Host.Initialize(instance);

        Assert.True(result.Completed, TestHosts.Describe(session.Host, result));
        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.Equal("notification: initialized", Assert.Single(session.NativeSinks.Traces));
        Assert.True(session.Host.Initialize(instance).Completed);
        Assert.Single(session.NativeSinks.Traces);
        Assert.Equal(0, TestHosts.NativeTargetRefusals(session.Host));
    }

    [Fact]
    public void LoadingBaseSinksDoesNotFabricateOtherNativeBindings()
    {
        using var cache = new TempCache();
        using var session = Load(cache);
        var result = session.Host.RunEvent(Ready(session), "RunGetPlayer");

        Assert.False(result.Completed, TestHosts.Describe(session.Host, result));
        Assert.Empty(session.NativeSinks.Traces);
        Assert.Equal(2, session.NativeSinks.Count);
    }

    [Theory]
    [InlineData("Notification", "notification: probe")]
    [InlineData("MessageBox", "messagebox: probe")]
    public void CacheLoadedSessionReportsItsAllowedDebugCalls(string function, string expected)
    {
        using var cache = new TempCache();
        using var session = Load(cache);
        var result = session.Host.RunEvent(Ready(session), "Run" + function);

        Assert.True(result.Completed, TestHosts.Describe(session.Host, result));
        var sinks = session.NativeSinks;
        Assert.Equal(expected, Assert.Single(sinks.Traces), ignoreCase: true);
        Assert.Equal(2, sinks.Count);
        Assert.Equal(0, TestHosts.NativeTargetRefusals(session.Host));
        Assert.Single(session.Host.Instances);
    }
}

public sealed class SessionParentCycleTests : HostFixture
{
    private static readonly string[] GateKeys =
    {
        QuestRuntime.StartupOrderingKey,
        "vm.session.cell_lifecycle",
        "vmad.reference_compiled_attachments",
        "vmad.reference_source",
        "owner.engine_identity",
    };

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void LoadedAcyclicParentsStillAllowStartupAndReferenceAttachment(HostKind kind)
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Healthy"),
            TestHosts.Stub("QuestScript", "Middle"),
            TestHosts.Stub("Middle", "Healthy")));
        var session = new GameSession(host, gate, Startup());
        Assert.True(session.StartNewGame().Applied);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        Assert.Null(session.AttachReference("Played", owner,
            "[{\"name\":\"QuestScript\",\"properties\":[]}]").Refusal);
        Assert.Equal(3, session.Host.Instances.Count);
        Assert.Equal(0, session.RefusedReferences);
        Assert.Equal(0, session.Quests.BlockedQuests);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void QuestCyclesBlockOnlyThatQuestBeforeAttachment(int cycle)
    {
        var session = CyclicSession(cycle);
        var result = session.StartNewGame();
        Assert.True(result.Applied);
        Assert.Contains("cyclic parent", string.Join("; ", result.Reasons), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("000800:QuestProbe.esp", Assert.Single(result.Blocked).Quest);
        Assert.Equal("Healthy", Assert.Single(session.Host.Instances).ScriptName);
        Assert.Equal(new[] { "000700:QuestProbe.esp" }, session.Quests.Started);
        Assert.Empty(session.Quests.InstancesFor("000800:QuestProbe.esp"));
        Assert.Equal(1, session.Quests.AttachedScripts);
        Assert.Equal(1, session.Quests.BlockedQuests);
        Assert.Equal(1, session.Events.RegisteredOwners);
        Assert.Same(result, session.StartupResult);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ReferenceCyclesRefuseOnlyThatScriptAndAttachItsSiblings(int cycle)
    {
        var session = CyclicSession(cycle);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        var result = session.AttachReference("Played", owner,
            "[{\"name\":\"Healthy\",\"properties\":[]},{\"name\":\"QuestScript\",\"properties\":[]}]");
        Assert.Null(result.Refusal);
        Assert.Equal("Healthy", Assert.Single(result.Instances).ScriptName);
        var issue = Assert.Single(result.Issues);
        Assert.Equal("QuestScript", issue.Script);
        Assert.Contains("cyclic parent", issue.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, session.Cells.BoundInstances);
        Assert.Equal((0, 1, 1), (session.RefusedReferences, session.PartialReferences, session.RefusedScripts));
        Assert.Equal(0, session.FailedInitializations);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ASingleCyclicScriptRefusesTheOwnerAndAttachesNothing(int cycle)
    {
        var session = CyclicSession(cycle);
        var owner = PapyrusOwnerId.ForPlacedReference("Base:Probe.esp", "Ref:Probe.esp");
        var result = session.AttachReference("Played", owner, "[{\"name\":\"QuestScript\",\"properties\":[]}]");
        Assert.Contains("cyclic parent", result.Refusal!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.Instances);
        Assert.Empty(session.Host.Instances);
        Assert.Equal(0, session.Cells.BoundInstances);
        Assert.Equal(1, session.RefusedReferences);
    }

    private GameSession CyclicSession(int cycle)
    {
        var scripts = new List<byte[]>
        {
            Compiled(TestHosts.Stub("Healthy")),
            Compiled(TestHosts.Stub("QuestScript", "Middle"), TestHosts.Stub("Middle")),
            Compiled(TestHosts.Stub("Middle", cycle == 1 ? "QUESTSCRIPT" : "Root"), TestHosts.Stub("QuestScript"), TestHosts.Stub("Root")),
        };
        if (cycle == 2) scripts.Add(Compiled(TestHosts.Stub("Root", "middle"), TestHosts.Stub("Middle")));
        var gate = Gate();
        var host = Track(new RadicleScriptHost(gate, scripts));
        return new GameSession(host, gate, Startup());
    }

    private static byte[] Compiled(ScriptSpec script, params ScriptSpec[] imports) =>
        ConformanceScripts.Compile(imports.Prepend(script).Select(spec => (spec.Name, spec.Source)))[script.Name];

    private static IReadOnlyList<QuestStartupInput> Startup()
    {
        var input = QuestStartupBindingTests.Input();
        input = input with { Metadata = input.Metadata! with { ScriptProperties = Array.Empty<QuestStartupProperty>() } };
        var healthy = input with { Quest = "000700:QuestProbe.esp", Scripts = new[] { "Healthy" } };
        return new[] { healthy, input };
    }

    private static EvidenceGate Gate() =>
        TestHosts.Gate(GateKeys.Select(key => (key, "ENGINE_POLICY")).ToArray());
}

public sealed class SessionSaveCarriedTests
{
    private static readonly string[] SessionNames =
    {
        QuestStateSave.SectionName, QuestScriptSave.SectionName, PapyrusStateSave.SectionName,
        GameTimersSave.SectionName, SceneStateSave.SectionName, ScriptEventsSave.SectionName,
    };

    [Fact]
    public void ASlotTheSessionDoesNotRewriteCarriesItsSixSectionsThroughARealContainer()
    {
        var sections = EverySection();
        var directory = Directory.CreateTempSubdirectory("ge-save-carry-");
        try
        {
            var path = Path.Combine(directory.FullName, "quicksave" + GeSaveContainer.Extension);
            Assert.Null(GeSaveContainer.WriteFile(path, GeSaveContainer.Write(sections)));
            var read = GeSaveContainer.ReadFile(path);
            Assert.Equal(GeSaveStatus.Ok, read.Status);

            var carried = SaveCarry.QuestSections(read.Sections);

            Assert.Equal(SessionNames.Order(StringComparer.Ordinal), carried.Keys.Order(StringComparer.Ordinal));
            foreach (var name in SessionNames) Assert.Equal(sections[name], carried[name]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ACarriedSectionThatNoLongerParsesRefusesTheSaveInsteadOfDroppingIt()
    {
        var slot = new Dictionary<string, byte[]>
        {
            [QuestStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"quests\":[{\"quest\":\"MQ01\",\"stage\":20,\"done\":[10]}]}"),
        };

        Assert.Throws<FormatException>(() => SaveCarry.QuestSections(slot));
    }

    [Fact]
    public void AnEmptySlotCarriesNothing() => Assert.Empty(SaveCarry.QuestSections(new Dictionary<string, byte[]>()));

    [Fact]
    public void FastTravelRoundTripsAndRollsBackWhenLaterLoadFails()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate), gate)
        {
            FastTravel = new FastTravelState(_ => new MapMarkerState(false, false)),
        };
        session.FastTravel.Enabled = false;
        session.FastTravel.AddToMap("123:Test.esm", true);
        var saved = SessionSave.Sections(session);
        Assert.True(SaveCarry.QuestSections(saved).ContainsKey(FastTravelState.SectionName));
        session.FastTravel.Clear();
        var transaction = new LoadTransaction();
        SessionSave.RegisterFastTravel(transaction, session, saved);
        transaction.Add(LoadStage.Actors, "failure", () => throw new InvalidOperationException("test"));
        Assert.False(transaction.Run().Succeeded);
        Assert.True(session.FastTravel.Enabled);
        Assert.False(session.FastTravel.Marker("123:Test.esm")!.Value.Visible);
        var successful = new LoadTransaction();
        SessionSave.RegisterFastTravel(successful, session, saved);
        Assert.True(successful.Run().Succeeded);
        Assert.False(session.FastTravel.Enabled);
        Assert.True(session.FastTravel.Marker("123:Test.esm")!.Value.CanTravel);
        Assert.NotNull(SessionSave.LoadRefusal(saved, false));
    }

    [Fact]
    public void ObjectModsRoundTripRollbackAndClearForOldSaves()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate), gate)
        { ObjectMods = new OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack(_ => Array.Empty<Radicle.Interop.OmodPropertyEntry>(), _ => false, (_, _) => false) };
        var stack = session.ObjectMods;
        Assert.True(stack.Attach("holder", "", "mod"));
        var saved = SessionSave.Sections(session);
        Assert.True(SaveCarry.QuestSections(saved).ContainsKey(OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.SectionName));
        stack.Clear();
        var failed = new LoadTransaction();
        SessionSave.RegisterObjectMods(failed, session, saved);
        failed.Add(LoadStage.Actors, "failure", () => throw new InvalidOperationException("test"));
        Assert.False(failed.Run().Succeeded);
        Assert.False(stack.HasMods);
        var success = new LoadTransaction();
        SessionSave.RegisterObjectMods(success, session, saved);
        Assert.True(success.Run().Succeeded);
        Assert.Equal(new[] { "mod" }, stack.ModsOf("holder", ""));
        var oldSave = new LoadTransaction();
        SessionSave.RegisterObjectMods(oldSave, session, new Dictionary<string, byte[]>());
        Assert.True(oldSave.Run().Succeeded);
        Assert.False(stack.HasMods);
        Assert.NotNull(SessionSave.LoadRefusal(saved, false));
    }

    [Fact]
    public void RadioStateRoundTripsThroughSectionsAndRollsBack()
    {
        var gate = TestHosts.Gate();
        var radio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        using var session = new GameSession(new RadioSaveStubHost(gate), gate) { Radio = radio };
        using (session)
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("0A0001:Test.esm", "QuestA", 91.0,
            MinWeakDistance: 100, MaxWeakDistance: 300, Tracks:
            [
                new OpenCommonwealth.Services.Audio.RadioBroadcastTrack("0A0010:Test.esm", "0A0011:Test.esm", "0A0012:Test.esm", "A song", true, false),
            ]));
        radio.Tune("0A0001:Test.esm");
        radio.SetMuted(true);
        var saved = SessionSave.Sections(session);

        Assert.True(SaveCarry.QuestSections(saved).ContainsKey(RadioStateSave.SectionName));
        Assert.NotNull(SessionSave.LoadRefusal(saved, false));

        radio.Clear();
        var failed = new LoadTransaction();
        SessionSave.RegisterRadio(failed, session, saved);
        failed.Add(LoadStage.Actors, "failure", () => throw new InvalidOperationException("test"));
        Assert.False(failed.Run().Succeeded);
        Assert.Null(radio.Tuned);

        var successful = new LoadTransaction();
        SessionSave.RegisterRadio(successful, session, saved);
        Assert.True(successful.Run().Succeeded);
        Assert.Equal("0A0001:Test.esm", radio.Tuned);
        Assert.True(radio.Muted);
        var facts = radio.StationOf("0A0001:Test.esm")!;
        Assert.Equal(100, facts.MinWeakDistance);
        Assert.Equal(300, facts.MaxWeakDistance);
        var track = Assert.Single(facts.Tracks!);
        Assert.Equal("0A0010:Test.esm", track.TopicId);
        Assert.Equal("0A0012:Test.esm", track.SoundId);
        Assert.True(track.IsMusicTrack);
    }

    [Fact]
    public void PushedSoundSnapshotsKeepOrderAndRepeatsThroughASave()
    {
        var stack = new OpenCommonwealth.Services.Audio.SoundSnapshotStack();
        stack.SetActive("A", true);
        stack.SetActive("B", true);
        stack.SetActive("A", true);
        var sections = SoundSnapshotSave.Sections(stack);

        Assert.Equal(new[] { "A", "B", "A" }, SoundSnapshotSave.Read(sections));
        Assert.True(SaveCarry.QuestSections(sections).ContainsKey(SoundSnapshotSave.SectionName));
        Assert.Empty(SoundSnapshotSave.Read(new Dictionary<string, byte[]>()));
        Assert.Throws<FormatException>(() => SoundSnapshotSave.Read(new Dictionary<string, byte[]>
        {
            [SoundSnapshotSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"pushed\":[1]}"),
        }));
    }

    [Fact]
    public void ASaveKeepsTheRememberedStationWhileAnotherPlays()
    {
        var radio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("A", "QuestA", 95.0, null, null, true));
        radio.Tune("A");
        radio.Remember("B");

        Assert.Equal("B", RadioStateSave.Capture(radio).LastTuned);
    }

    [Fact]
    public void TheStationToResumeComesFromTheLoadedSave()
    {
        var radio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("A", "QuestA", 95.0, null, null, true));
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("B", "QuestB", 88.0, null, null, true));
        radio.Tune("A");
        radio.Off();
        var sections = RadioStateSave.Sections(radio);
        radio.Tune("B");

        RadioStateSave.Restore(RadioStateSave.Read(sections), radio);

        Assert.Null(radio.Tuned);
        Assert.True(radio.Resume());
        Assert.Equal("A", radio.Tuned);
    }

    [Fact]
    public void MalformedRadioStateIsRejectedBeforeChangingState()
    {
        var gate = TestHosts.Gate();
        var radio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        using var session = new GameSession(new RadioSaveStubHost(gate), gate) { Radio = radio };
        using (session)
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("0A0001:Test.esm", "QuestA", 91.0));
        radio.Tune("0A0001:Test.esm");
        var bad = new Dictionary<string, byte[]>
        {
            [RadioStateSave.SectionName] = Encoding.UTF8.GetBytes("{\"version\":2,\"muted\":false,\"stations\":[]}"),
        };

        Assert.Throws<FormatException>(() => SessionSave.RegisterRadio(new LoadTransaction(), session, bad));
        Assert.Equal("0A0001:Test.esm", radio.Tuned);
        Assert.Throws<FormatException>(() => SaveCarry.QuestSections(bad));
        Assert.Throws<FormatException>(() => RadioStateSave.Deserialize("{\"version\":1,\"stations\":[]}"));
        Assert.Throws<FormatException>(() => RadioStateSave.Deserialize(
            "{\"version\":1,\"muted\":false,\"stations\":[{\"transmitter\":\"T\",\"quest\":\"Q\",\"frequency\":91,\"minWeak\":300,\"maxWeak\":100}]}"));
        Assert.Throws<FormatException>(() => RadioStateSave.Deserialize(
            "{\"version\":1,\"muted\":false,\"stations\":[{\"transmitter\":\"T\",\"quest\":\"Q\",\"frequency\":91,\"tracks\":[{\"topic\":\"A\"},{\"topic\":\"a\"}]}]}"));
    }

    [Fact]
    public void RadioStateSanitizesNegativeAndNonFiniteWeakDistancesAcrossSaveAndLoad()
    {
        var radio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("176516:Fallout4.esm", "QuestRadio", 91.5,
            MinWeakDistance: -1, MaxWeakDistance: double.NaN));
        radio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("176517:Fallout4.esm", "QuestInverted", 92.5,
            MinWeakDistance: 300, MaxWeakDistance: 100));

        var sections = RadioStateSave.Sections(radio);
        var loaded = RadioStateSave.Read(sections);
        Assert.Equal(2, loaded.Stations.Count);
        Assert.All(loaded.Stations, station =>
        {
            Assert.Null(station.MinWeakDistance);
            Assert.Null(station.MaxWeakDistance);
        });

        var legacyJson = "{\"version\":1,\"muted\":false,\"stations\":[{\"transmitter\":\"176516:Fallout4.esm\",\"quest\":\"QuestRadio\",\"frequency\":91.5,\"minWeak\":-1,\"maxWeak\":-5}]}";
        var fromLegacy = RadioStateSave.Deserialize(legacyJson);
        var restored = Assert.Single(fromLegacy.Stations);
        Assert.Null(restored.MinWeakDistance);
        Assert.Null(restored.MaxWeakDistance);

        var mixedNegativeMin = RadioStateSave.Deserialize(
            "{\"version\":1,\"muted\":false,\"stations\":[{\"transmitter\":\"176518:Fallout4.esm\",\"quest\":\"Q1\",\"frequency\":93.5,\"minWeak\":-1,\"maxWeak\":250}]}");
        var stationNegMin = Assert.Single(mixedNegativeMin.Stations);
        Assert.Null(stationNegMin.MinWeakDistance);
        Assert.Equal(250, stationNegMin.MaxWeakDistance);

        var mixedNegativeMax = RadioStateSave.Deserialize(
            "{\"version\":1,\"muted\":false,\"stations\":[{\"transmitter\":\"176519:Fallout4.esm\",\"quest\":\"Q2\",\"frequency\":94.5,\"minWeak\":120,\"maxWeak\":-5}]}");
        var stationNegMax = Assert.Single(mixedNegativeMax.Stations);
        Assert.Equal(120, stationNegMax.MinWeakDistance);
        Assert.Null(stationNegMax.MaxWeakDistance);

        var infRadio = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        infRadio.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("176520:Fallout4.esm", "QuestInf", 95.5,
            MinWeakDistance: double.PositiveInfinity, MaxWeakDistance: double.NegativeInfinity));
        var infLoaded = RadioStateSave.Read(RadioStateSave.Sections(infRadio));
        var infStation = Assert.Single(infLoaded.Stations);
        Assert.Null(infStation.MinWeakDistance);
        Assert.Null(infStation.MaxWeakDistance);
    }

    [Fact]
    public void MalformedFastTravelIsRejectedBeforeChangingState()
    {
        var gate = TestHosts.Gate();
        using var session = new GameSession(TestHosts.Create(HostKind.Radicle, gate), gate)
        { FastTravel = new FastTravelState(_ => null) };
        session.FastTravel.Enabled = false;
        var bad = new Dictionary<string, byte[]> { [FastTravelState.SectionName] = Encoding.UTF8.GetBytes("{}") };
        Assert.Throws<FormatException>(() => SessionSave.RegisterFastTravel(new LoadTransaction(), session, bad));
        Assert.False(session.FastTravel.Enabled);
        Assert.Throws<FormatException>(() => SaveCarry.QuestSections(bad));
    }

    private sealed class RadioSaveStubHost(EvidenceGate gate) : IScriptHost
    {
        public EvidenceGate Gate => gate;
        public ScriptOverrideRegistry? Overrides { get; set; }
        public IReadOnlyList<ScriptInstance> Instances { get; } = [];
        public int WaitingCount => 0;
        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) => throw new NotSupportedException();
        public void Discard(ScriptInstance instance) { }
        public VmResult Initialize(ScriptInstance instance) => throw new NotSupportedException();
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) => throw new NotSupportedException();
        public bool HasScript(string name) => false;
        public bool HasInvalidParentChain(string name) => false;
        public int RunStep(int budget) => 0;
        public bool CompleteLatent(long token, PapyrusValue value) => false;
    }
    private static Dictionary<string, byte[]> EverySection()
    {
        const string blob = "{\"instances\":[{\"id\":1}]}";
        return new Dictionary<string, byte[]>
        {
            [QuestStateSave.SectionName] = Encoding.UTF8.GetBytes(QuestStateSave.Serialize(new QuestStateSnapshot([new QuestStateEntry("MQ01", QuestState.Running, 20, [10, 20], true)]))),
            [QuestScriptSave.SectionName] = Encoding.UTF8.GetBytes(QuestScriptSave.Serialize(new QuestScriptSnapshot([new QuestScriptEntry("MQ01", [])]))),
            [PapyrusStateSave.SectionName] = Encoding.UTF8.GetBytes(PapyrusStateSave.Serialize(new PapyrusStateSnapshot(blob, Sha256Hex.OfText(blob), []))),
            [GameTimersSave.SectionName] = Encoding.UTF8.GetBytes(GameTimersSave.Serialize([])),
            [SceneStateSave.SectionName] = Encoding.UTF8.GetBytes(SceneStateSave.Serialize(new SceneStateSnapshot([new SceneRunState("MS01", 1)], []))),
            [ScriptEventsSave.SectionName] = Encoding.UTF8.GetBytes(ScriptEventsSave.Serialize(ScriptEventsSnapshot.Empty)),
            ["perks.json"] = [1],
        };
    }
}

public sealed class SessionSaveLoadRefusalTests
{
    private static IReadOnlyDictionary<string, byte[]> Holding(params string[] names) => names.ToDictionary(name => name, _ => new byte[] { 1 });

    [Theory]
    [InlineData(QuestStateSave.SectionName)]
    [InlineData(QuestScriptSave.SectionName)]
    [InlineData(PapyrusStateSave.SectionName)]
    public void AnyPapyrusSectionIsRefusedWhenNoSessionIsRunning(string section)
    {
        var refusal = SessionSave.LoadRefusal(Holding("perks.json", section), hasSession: false);

        Assert.NotNull(refusal);
        Assert.Contains("no Papyrus session", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ASaveWithoutPapyrusSectionsLoadsWithoutASession()
    {
        Assert.Null(SessionSave.LoadRefusal(Holding("perks.json", "globals.json"), hasSession: false));
        Assert.Null(SessionSave.LoadRefusal(Holding(), hasSession: false));
    }

    [Fact]
    public void ARunningSessionAcceptsEveryPapyrusSection()
    {
        var all = Holding(QuestStateSave.SectionName, QuestScriptSave.SectionName, PapyrusStateSave.SectionName);

        Assert.Null(SessionSave.LoadRefusal(all, hasSession: true));
    }
}

public class PapyrusIntegerTests
{
    [Theory]
    [InlineData(2147483648L, int.MinValue)]
    [InlineData(-2147483649L, int.MaxValue)]
    [InlineData(4294967296L, 0)]
    [InlineData(4294967297L, 1)]
    [InlineData(long.MaxValue, -1)]
    [InlineData(long.MinValue, 0)]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(int.MinValue, int.MinValue)]
    [InlineData(-1L, -1)]
    public void FromIntKeepsOnlyTheLow32BitsAsASignedInteger(long input, int expected)
    {
        var value = PapyrusValue.FromInt(input);

        Assert.Equal(PapyrusValueKind.Int, value.Kind);
        Assert.Equal((long)expected, value.Integer);
    }

    [Fact]
    public void WrappedValuesCompareAndPrintAsTheirInt32()
    {
        Assert.Equal(PapyrusValue.FromInt(int.MinValue), PapyrusValue.FromInt((long)int.MaxValue + 1));
        Assert.Equal("-2147483648", PapyrusValue.FromInt((long)int.MaxValue + 1).ToString());
    }
}

public class PapyrusOwnerIdTests
{
    private const string Base = "000800:Quests.esp";

    [Fact]
    public void TwoPlacedReferencesWithOneBaseStayDistinct()
    {
        var first = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
        var second = PapyrusOwnerId.ForPlacedReference(Base, "000A01");

        Assert.Equal(Base, first.BaseFormKey);
        Assert.Equal(Base, second.BaseFormKey);
        Assert.NotEqual(first, second);
        Assert.NotEqual(first.Key, second.Key);
    }

    [Fact]
    public void KindsWithTheSameBaseStayDistinct()
    {
        var form = PapyrusOwnerId.ForForm(Base);
        var placed = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
        var dynamic = PapyrusOwnerId.ForDynamicReference(Base, "spawn-1");
        var instance = PapyrusOwnerId.ForRuntimeInstance(Base, 1);

        var all = new[] { form, placed, dynamic, instance };
        Assert.Equal(4, all.Distinct().Count());
        Assert.Equal(4, all.Select(owner => owner.Key).Distinct().Count());
    }

    [Fact]
    public void TwoAliasesOfOneQuestStayDistinct()
    {
        var first = PapyrusOwnerId.ForQuestAlias(Base, 3);
        var second = PapyrusOwnerId.ForQuestAlias(Base, 4);

        Assert.NotEqual(first, second);
        Assert.Equal("alias:000800:Quests.esp#3", first.Key);
    }

    [Fact]
    public void IdentityMapsKeepBothOwnersOfOneBaseFormKey()
    {
        var properties = new Dictionary<PapyrusOwnerId, string>();
        var first = PapyrusOwnerId.ForPlacedReference(Base, "000A00");
        var second = PapyrusOwnerId.ForRuntimeInstance(Base, 7);

        properties[first] = "first script";
        properties[second] = "second script";

        Assert.Equal(2, properties.Count);
        Assert.Equal("first script", properties[first]);
        Assert.Equal("second script", properties[second]);
        Assert.Single(properties.Keys.Select(owner => owner.BaseFormKey).Distinct());
    }

    [Fact]
    public void TheSameOwnerHasTheSameKey()
    {
        Assert.Equal(PapyrusOwnerId.ForForm(Base).Key, PapyrusOwnerId.ForForm(Base).Key);
        Assert.Equal(PapyrusOwnerId.ForQuestAlias(Base, 2), PapyrusOwnerId.ForQuestAlias(Base, 2));
        Assert.NotEqual(PapyrusOwnerId.ForQuestAlias(Base, 2), PapyrusOwnerId.ForQuestAlias(Base, 3));
    }

    [Fact]
    public void AnOwnerWithoutABaseFormKeyIsRefused()
    {
        Assert.Throws<ArgumentException>(() => PapyrusOwnerId.ForForm(""));
        Assert.Throws<ArgumentException>(() => PapyrusOwnerId.ForPlacedReference(Base, "  "));
        Assert.Throws<ArgumentException>(() => PapyrusOwnerId.ForDynamicReference("", "token"));
    }
}

public sealed class SaveReportLineTests
{
    [Fact]
    public void The_quest_script_restore_line_names_every_count_in_order()
    {
        Assert.Equal(
            "quest scripts: wrote 1 propert(ies), reset 2 to initial values, dropped 3 quest(s), 4 script(s) and 5 propert(ies) not in this session, 6 started quest(s) not in the save",
            new QuestScriptRestoreReport(1, 2, 3, 4, 5, 6).ToLine());
    }

    [Fact]
    public void The_papyrus_state_restore_line_names_every_count_in_order()
    {
        Assert.Equal(
            "papyrus state: restored 5 variable(s) on 2 instance(s), skipped 1 instance(s) and 3 variable(s) not in this session, 4 reference(s) left unbound",
            new PapyrusStateRestoreReport(2, 5, 1, 3, 4, null).ToLine());
    }

    [Fact]
    public void A_refused_papyrus_state_restore_line_carries_only_the_reason()
    {
        Assert.Equal(
            "papyrus state: refused, instance state left as started: the session has no Radicle host",
            new PapyrusStateRestoreReport(0, 0, 0, 0, 0, "the session has no Radicle host").ToLine());
    }
}

public sealed class SaveTextHelperTests
{
    [Fact]
    public void Text_returns_only_non_empty_string_values()
    {
        var node = new JsonObject { ["name"] = "quest", ["empty"] = "", ["number"] = JsonValue.Create(3) };

        Assert.Equal("quest", PapyrusStateSave.Text(node, "name"));
        Assert.Null(PapyrusStateSave.Text(node, "empty"));
        Assert.Null(PapyrusStateSave.Text(node, "number"));
        Assert.Null(PapyrusStateSave.Text(node, "missing"));
    }
}

public sealed class StateReferencesTests
{
    private const string Quest = "000800:QuestProbe.esp";
    private const string Second = "000802:QuestProbe.esp";

    private static string Instance(string script, string owner, string disc, string variables) =>
        "{\"owner\":{\"kind\":0,\"base\":\"" + owner + "\",\"disc\":\"" + disc + "\"},\"script\":\"" + script + "\",\"state\":\"\",\"variables\":[" + variables + "]}";

    private static string Blob(string instances, string pool = "") =>
        "{\"format\":\"test\",\"version\":1,\"instances\":[" + instances + "],\"pool\":[" + pool + "],\"engine\":[]}";

    [Fact]
    public void ADirectObjectValueNamesTheHolderTheVariableAndTheTarget()
    {
        var blob = Blob(
            Instance("StateScript", Quest, "", "[\"::friend_var\",{\"t\":\"o\",\"i\":1,\"type\":\"StateScript\",\"state\":\"\"}]") + "," +
            Instance("StateScript", Second, "", ""));

        var reference = Assert.Single(StateReferences.Scan(blob));

        Assert.Equal($"StateScript on {Quest}.::friend_var -> StateScript on {Second}", reference.Name);
        Assert.Equal((new SavedInstanceId(0, Quest, "", "StateScript"), new SavedInstanceId(0, Second, "", "StateScript")), (reference.Holder, reference.Target));
        Assert.Equal(("StateScript", ""), (reference.Type, reference.State));
        Assert.False(reference.Nested);
    }

    [Fact]
    public void AnEngineReferenceANoneValueAndAnObjectOutsideTheBlobAreNotListed()
    {
        var blob = Blob(Instance("StateScript", Quest, "", string.Join(",",
            "[\"::a_var\",{\"t\":\"e\",\"h\":\"9223372036854775813\",\"type\":\"\",\"state\":\"\"}]",
            "[\"::b_var\",{\"t\":\"n\"}]",
            "[\"::c_var\",{\"t\":\"o\",\"type\":\"StateScript\",\"state\":\"\"}]",
            "[\"::d_var\",{\"t\":\"o\",\"i\":7,\"type\":\"StateScript\",\"state\":\"\"}]",
            "[\"::e_var\",{\"t\":\"i\",\"v\":3}]")));

        Assert.Empty(StateReferences.Scan(blob));
    }

    [Fact]
    public void AReferenceInsideAnArrayOrStructIsListedAsNested()
    {
        var blob = Blob(
            Instance("StateScript", Quest, "", "[\"::items_var\",{\"t\":\"a\",\"r\":0}],[\"::snap_var\",{\"t\":\"st\",\"r\":1}]") + "," +
            Instance("StateScript", Second, "alias2", ""),
            "{\"k\":\"a\",\"et\":0,\"etn\":\"StateScript\",\"e\":[{\"t\":\"o\",\"i\":1,\"type\":\"StateScript\",\"state\":\"\"}]}," +
            "{\"k\":\"s\",\"t\":\"Pair\",\"m\":[[\"link\",{\"t\":\"o\",\"i\":1,\"type\":\"StateScript\",\"state\":\"\"}]]}");

        var references = StateReferences.Scan(blob);

        Assert.Equal(2, references.Count);
        Assert.All(references, reference => Assert.True(reference.Nested));
        Assert.Equal(new[] { "::items_var", "::snap_var" }, references.Select(reference => reference.Variable));
        Assert.Contains("(inside an array or struct)", references[0].Name);
        Assert.Equal($"StateScript on {Second}:alias2", references[0].Target.Name);
    }

    [Fact]
    public void ASelfReferencingPoolEntryEndsTheScan()
    {
        var blob = Blob(
            Instance("StateScript", Quest, "", "[\"::items_var\",{\"t\":\"a\",\"r\":0}]"),
            "{\"k\":\"a\",\"et\":0,\"etn\":\"\",\"e\":[{\"t\":\"a\",\"r\":0}]}");

        Assert.Empty(StateReferences.Scan(blob));
    }

    [Fact]
    public void ABlobWithNoInstancesHasNoReferences() =>
        Assert.Empty(StateReferences.Scan("{\"format\":\"test\",\"version\":1,\"instances\":[],\"pool\":[],\"engine\":[]}"));
}

public sealed class RestoredStateLoadTests : HostFixture
{
    private static readonly PapyrusOwnerId Owner = PapyrusOwnerId.ForPlacedReference("00002A:Test.esm", "0000A1:Test.esm");

    private sealed class Clips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => new("Idle", 2f, Array.Empty<AnimationKey>());
    }

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
        TestHosts.Stub("ScriptObject", null),
        new ScriptSpec("Plain", "Scriptname Plain extends ScriptObject\n")));

    [Fact]
    public void AFailingActorsStageStepAfterClearRestoresTheCapturedScriptEventState()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, Owner);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        var ownerless = host.Attach("Plain", null);
        Assert.True(timers.Start(instance, 7, 1));
        Assert.True(timers.Start(ownerless, 8, 2));
        Assert.True(gameTimers.Start(ownerless, 9, 3));
        registrations.Add(instance, "HitEvent", "none");
        registrations.Add(ownerless, "OnDeath", "none");
        custom.Register(ownerless, "sender", "Boom");
        var captured = RestoredStateOperations.CaptureScriptEvents(timers, gameTimers, registrations, custom);
        var idle = new ScriptTimers();
        var idleGameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var idleRegistrations = new EventRegistrations();
        var idleCustom = new CustomEventRegistry();

        void Undo(Exception error) => RestoredStateOperations.UndoActorsStageClear(new UndoActorsStageClearContext(captured, host.Instances, new RestoredStateTables(idle, idleGameTimers, idleRegistrations, idleCustom, new ReferenceAnimations(new Clips()), new AttackTiming())));

        var result = new LoadTransaction()
            .Add(LoadStage.Actors, "clear stale script state", () => ScriptEventTables.Clear(idle, idleGameTimers, new ReferenceAnimations(new Clips()), new AttackTiming(), idleRegistrations, idleCustom))
            .Add(LoadStage.Actors, "scene restore", () => throw new InvalidOperationException("boom"), Undo, LoadStage.Quests, LoadStage.Scripts)
            .Run();

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { (instance, 1, 7.0), (ownerless, 2, 8.0) }, idle.Scheduled);
        Assert.Equal(new[] { (ownerless, 3, 9.0) }, idleGameTimers.Scheduled);
        Assert.Equal(new[] { (instance, "HitEvent", "none"), (ownerless, "OnDeath", "none") }, idleRegistrations.All);
        Assert.Equal(new[] { (ownerless, "sender", "boom") }, idleCustom.Receivers);
    }

    [Fact]
    public void UndoActorsStageClearMatchesTheActorsLoadRollbackUndoPath()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, Owner);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        Assert.True(timers.Start(instance, 2, 1));
        var captured = RestoredStateOperations.CaptureScriptEvents(timers, gameTimers, registrations, custom);
        ScriptEventTables.Clear(timers, gameTimers, new ReferenceAnimations(new Clips()), new AttackTiming(), registrations, custom);
        Assert.Equal(0, timers.Count);
        RestoredStateOperations.UndoActorsStageClear(new UndoActorsStageClearContext(captured, host.Instances, new RestoredStateTables(timers, gameTimers, registrations, custom, new ReferenceAnimations(new Clips()), new AttackTiming())));
        Assert.Equal(1, timers.Count);
        Assert.Equal(new[] { (instance, 1, 2.0) }, timers.Scheduled);
    }

    [Fact]
    public void CaptureAndRestorePutBackScriptEventsClearedOnLoad()
    {
        var host = NewHost();
        var instance = host.Attach("Plain", null, Owner);
        var timers = new ScriptTimers();
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        Assert.True(timers.Start(instance, 4, 1));
        registrations.Add(instance, "OnDeath", "none");
        var captured = RestoredStateOperations.CaptureScriptEvents(timers, gameTimers, registrations, custom);
        RestoredStateOperations.UndoActorsStageClear(new UndoActorsStageClearContext(captured, host.Instances, new RestoredStateTables(timers, gameTimers, registrations, custom, new ReferenceAnimations(new Clips()), new AttackTiming())));
        Assert.Equal(1, timers.Count);
        Assert.Equal(new[] { (instance, 1, 4.0) }, timers.Scheduled);
        Assert.Equal(new[] { (instance, "OnDeath", "none") }, registrations.All);
    }
}
}
