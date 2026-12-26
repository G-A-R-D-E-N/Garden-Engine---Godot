using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class RemoteEventAndOnInitParityTests : HostFixture
{
    private static EngineServicesContainer CreateServices(EventRegistrations registrations)
    {
        var world = new WorldQueryService();
        return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), registrations, new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null),
        };
    }

    [Fact]
    public void RegisterForRemoteEventRejectsNoneSenderAndEmptyEventName()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("ScriptObject", null,
                "Bool Function RegisterForRemoteEvent(ScriptObject akSender, String asEventName) native",
                "Function UnregisterForAllRemoteEvents() native"),
            TestHosts.Stub("Form", "ScriptObject"),
            new ScriptSpec("Validator",
                "Scriptname Validator extends ScriptObject\n" +
                "Form Property ValidSender Auto\n" +
                "Bool Property NoneResult Auto\n" +
                "Bool Property EmptyNameResult Auto\n" +
                "Bool Property ValidResult Auto\n" +
                "Function Run()\n" +
                "  NoneResult = RegisterForRemoteEvent(None, \"OnActivate\")\n" +
                "  EmptyNameResult = RegisterForRemoteEvent(ValidSender, \"\")\n" +
                "  ValidResult = RegisterForRemoteEvent(ValidSender, \"OnActivate\")\n" +
                "EndFunction\n" +
                "Function ClearAll()\n" +
                "  UnregisterForAllRemoteEvents()\n" +
                "EndFunction\n")));
        var registrations = new EventRegistrations();
        ScriptEventServiceAdoption.Enable(host, CreateServices(registrations));
        var senderOwner = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        var instance = host.Attach("Validator", new Dictionary<string, PapyrusValue>
        {
            ["ValidSender"] = PapyrusValue.FromObject(new EngineObjectReference(senderOwner)),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "NoneResult", out var noneResult) && !(bool)noneResult);
        Assert.True(host.TryReadScalarProperty(instance, "EmptyNameResult", out var emptyResult) && !(bool)emptyResult);
        Assert.True(host.TryReadScalarProperty(instance, "ValidResult", out var validResult) && (bool)validResult);
        Assert.Single(registrations.Of("RemoteEvent"));

        var clear = host.RunEvent(instance, "ClearAll");
        Assert.True(clear.Completed, TestHosts.Describe(host, clear));
        Assert.Empty(registrations.Of("RemoteEvent"));
    }

    [Fact]
    public void PapyrusEventBridgeDeliverFansOutRemoteEventsWithPrependedSender()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnActivate(ObjectReference akActionRef)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Record(ObjectReference akSender, ObjectReference akOther) global native"),
            new ScriptSpec("RemoteWatcher",
                "Scriptname RemoteWatcher extends ObjectReference\n" +
                "Event ObjectReference.OnActivate(ObjectReference akSender, ObjectReference akActionRef)\n" +
                "  Probe.Record(akSender, akActionRef)\n" +
                "EndEvent\n")));
        var calls = new List<(string? Sender, string? Other)>();
        host.RegisterNative(new NativeId("Probe", "Record"), args =>
        {
            calls.Add(((args[0].Reference as EngineObjectReference)?.Identity, (args[1].Reference as EngineObjectReference)?.Identity));
            return PapyrusValue.None;
        });

        var registrations = new EventRegistrations();
        var bridge = new PapyrusEventBridge(host, gate) { RemoteEventRegistrations = registrations };
        var sender = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        var listenerOwner = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        var activator = PapyrusOwnerId.ForPlacedReference("000003:Test.esm", "000004:Test.esm");
        var watcher = host.Attach("RemoteWatcher", owner: listenerOwner);
        Assert.True(host.Initialize(watcher).Completed, watcher.Failure);
        bridge.Register(listenerOwner, watcher);
        registrations.Add(watcher, "RemoteEvent", sender.Key + "|OnActivate");

        var batch = bridge.Send(new EngineEvent("OnActivate", [PapyrusValue.FromObject(new EngineObjectReference(activator))], sender));

        Assert.Equal(1, batch.Delivered);
        Assert.Equal(new (string?, string?)[] { (sender.Key, activator.Key) }, calls);
    }

    [Fact]
    public void RadicleScriptHostDefaultsToQueuingEventsDuringOnInit()
    {
        var gate = TestHosts.DefaultGate();
        var compiled = ConformanceScripts.Compile([
            ("ScriptObject", "Scriptname ScriptObject\n"),
            ("Waiter", "Scriptname Waiter\nFunction Pause() global native\n"),
            ("QueuedInit",
                "Scriptname QueuedInit extends ScriptObject\n" +
                "Int Property Hits Auto\n" +
                "Event OnInit()\n" +
                "  Waiter.Pause()\n" +
                "EndEvent\n" +
                "Event OnPing()\n" +
                "  Hits = Hits + 1\n" +
                "EndEvent\n")]);
        using var host = new RadicleScriptHost(gate, compiled.Values);
        long pendingToken = 0;
        host.RegisterNative(new NativeId("Waiter", "Pause"), _ =>
        {
            pendingToken = 42;
            throw new NativeWait(pendingToken);
        });
        var instance = host.Attach("QueuedInit");

        var init = host.Initialize(instance);
        Assert.Equal(VmStopReason.Waiting, init.Reason);
        Assert.Equal(42, pendingToken);

        var duringInit = host.RunEvent(instance, "OnPing");
        Assert.Equal(VmStopReason.Waiting, duringInit.Reason);
        Assert.Equal(0, host.RefusedEvents);

        Assert.True(host.CompleteLatent(pendingToken, PapyrusValue.None));
        host.RunStep(10_000);

        Assert.Equal(ScriptLifecycle.Ready, instance.Lifecycle);
        Assert.True(host.TryReadScalarProperty(instance, "Hits", out var hits) && (int)hits == 1);
    }

    [Fact]
    public void PapyrusEventBridgeDeduplicatesCaseVariantRemoteRegistrationsPerReceiver()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnActivate(ObjectReference akActionRef)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Hit(String asTag) global native"),
            new ScriptSpec("RemoteWatcher",
                "Scriptname RemoteWatcher extends ObjectReference\n" +
                "String Property Tag Auto\n" +
                "Event ObjectReference.OnActivate(ObjectReference akSender, ObjectReference akActionRef)\n" +
                "  Probe.Hit(Tag)\n" +
                "EndEvent\n")));
        var hits = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        var registrations = new EventRegistrations();
        var bridge = new PapyrusEventBridge(host, gate) { RemoteEventRegistrations = registrations };
        var sender = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        var ownerA = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        var ownerB = PapyrusOwnerId.ForPlacedReference("000005:Test.esm", "000006:Test.esm");
        var activator = PapyrusOwnerId.ForPlacedReference("000003:Test.esm", "000004:Test.esm");

        var watcherA = host.Attach("RemoteWatcher", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString("A") }, owner: ownerA);
        var watcherB = host.Attach("RemoteWatcher", new Dictionary<string, PapyrusValue> { ["Tag"] = PapyrusValue.FromString("B") }, owner: ownerB);
        Assert.True(host.Initialize(watcherA).Completed, watcherA.Failure);
        Assert.True(host.Initialize(watcherB).Completed, watcherB.Failure);
        bridge.Register(ownerA, watcherA);
        bridge.Register(ownerB, watcherB);
        registrations.Add(watcherA, "RemoteEvent", sender.Key + "|OnActivate");
        registrations.Add(watcherA, "RemoteEvent", sender.Key + "|onactivate");
        registrations.Add(watcherB, "RemoteEvent", sender.Key + "|OnActivate");

        var batch = bridge.Send(new EngineEvent("OnActivate", [PapyrusValue.FromObject(new EngineObjectReference(activator))], sender));

        Assert.Equal(2, batch.Delivered);
        Assert.Equal(new[] { "A", "B" }, hits);
    }

    [Fact]
    public void SceneActionExecutorPreservesTrailingRadioOnPhaseReleaseAndStopsOnCleanup()
    {
        var calls = new List<string>();
        var world = new RecordingSceneWorld(calls);
        var executor = new SceneActionExecutor(world, _ => new SceneStartResult(SceneStartOutcome.Started, "ok"), (_, _, _, _) => { }, () => 0.0);
        var radio = new SceneActionDef("Broadcast", SceneActionKind.Radio, -1, 0, 0, false, "RadioTopic", 0);
        var sceneDef = new SceneDef("S_Radio", "Q_Radio", [new ScenePhaseDef(0, "P0", null, null)], [radio], null, null);
        var run = new SceneRun(sceneDef, new SceneRunReport());
        var state = new SceneActionState(radio, "ActorRef");

        executor.Release("S_Radio", run, state, speech: false);
        Assert.Empty(calls);

        executor.Release("S_Radio", run, state, speech: false, stopRadio: true);
        Assert.Single(calls);
        Assert.Equal("stop:scene S_Radio action Broadcast", calls[0]);
    }

    private sealed class RecordingSceneWorld(List<string> calls) : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");
        public SpeechResult PlaySound(string context, string sound) => new(SpeechStatus.NoLine, 0, "");
        public PackageResult BeginPackage(string context, string package, string actor) => new(false, "");
        public void EndPackage(string package, string? actor, object? invocation = null) { }
        public void StopSpeech(string context, string actor) => calls.Add($"stop:{context}");
        public bool SetStage(string quest, int stage) => false;
    }
}
