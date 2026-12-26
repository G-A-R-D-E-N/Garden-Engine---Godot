using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class WorkbenchScriptEventTests : HostFixture
{
    private const string PlayerRef = "000014:Fallout4.esm";

    [Fact]
    public void ARemoteListenerHearsThePlayerUseABenchAndModGear()
    {
        var done = new List<string>();
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "bool Function RegisterForRemoteEvent(ScriptObject akSender, string asEventName) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("Weapon", "Form"),
            TestHosts.Stub("Armor", "Form"),
            TestHosts.Stub("ObjectMod", "Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Event OnPlayerUseWorkBench(ObjectReference akWorkBench)\nEndEvent",
                "Event OnPlayerModArmorWeapon(Form akBaseObject, ObjectMod akModBaseObject)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Actor Function Player() global native", "Function Record(string asTag) global native"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ScriptObject\n" +
                "Function Listen()\n" +
                "  Actor who = Probe.Player()\n" +
                "  RegisterForRemoteEvent(who, \"OnPlayerUseWorkBench\")\n" +
                "  RegisterForRemoteEvent(who, \"OnPlayerModArmorWeapon\")\n" +
                "EndFunction\n" +
                "Event Actor.OnPlayerUseWorkBench(Actor akSender, ObjectReference akWorkBench)\n" +
                "  if akWorkBench != none\n" +
                "    Probe.Record(\"bench\")\n" +
                "  endif\n" +
                "EndEvent\n" +
                "Event Actor.OnPlayerModArmorWeapon(Actor akSender, Form akBaseObject, ObjectMod akModBaseObject)\n" +
                "  if akModBaseObject == none\n" +
                "    Probe.Record(\"no mod\")\n" +
                "  elseif akBaseObject is Weapon\n" +
                "    Probe.Record(\"weapon\")\n" +
                "  elseif akBaseObject is Armor\n" +
                "    Probe.Record(\"armor\")\n" +
                "  endif\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Player"), _ => PapyrusValue.FromObject(new EngineObjectReference(PlayerRef) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Record"), args => { done.Add(args[0].Text ?? ""); return PapyrusValue.None; });
        var registrations = new EventRegistrations();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), registrations, new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null),
        };
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ScriptObject", "RegisterForRemoteEvent"), services, NativeTargetKind.ScriptInstance));
        var session = new GameSession(host, gate) { RemoteEventRegistrations = registrations };
        var listener = host.Attach("Listener");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        var listen = host.RunEvent(listener, "Listen");
        Assert.True(listen.Completed, TestHosts.Describe(host, listen));
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", PlayerRef);

        PlayerRemoteEvents.UsedWorkbench(session, player, PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm"));
        PlayerRemoteEvents.ModdedItem(session, player, "000003:Test.esm", "WEAP", "000004:Test.esm");
        PlayerRemoteEvents.ModdedItem(session, player, "000005:Test.esm", "ARMO", "000006:Test.esm");

        Assert.Equal(new[] { "bench", "weapon", "armor" }, done, StringComparer.OrdinalIgnoreCase);
    }
}
