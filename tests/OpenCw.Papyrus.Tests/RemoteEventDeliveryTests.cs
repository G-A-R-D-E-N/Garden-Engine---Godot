using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Simulation.Services;
using System.Linq;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class RemoteEventDeliveryTests : HostFixture
{
    private sealed class NoClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;
    }

    [Fact]
    public void AnObjectEventReachesAScriptRegisteredForItOnThatObject()
    {
        const string playerRef = "000014:Fallout4.esm";
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form", "Event OnActivate(ObjectReference akActionRef)\nEndEvent"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null, "Function Ping(ObjectReference akSender, ObjectReference akOther) global native"),
            new ScriptSpec("ListenerScript",
                "Scriptname ListenerScript extends ObjectReference\n" +
                "Event ObjectReference.OnActivate(ObjectReference akSender, ObjectReference akActionRef)\n" +
                "  Probe.Ping(akSender, akActionRef)\n" +
                "EndEvent\n")));
        var pings = new List<(string? Sender, string? Other)>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            pings.Add(((args[0].Reference as EngineObjectReference)?.Identity, (args[1].Reference as EngineObjectReference)?.Identity));
            return PapyrusValue.None;
        });
        var registrations = new EventRegistrations();
        var session = new GameSession(host, gate) { RemoteEventRegistrations = registrations };
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", playerRef);
        var listener = PapyrusOwnerId.ForPlacedReference("000001:Test.esm", "000002:Test.esm");
        var other = PapyrusOwnerId.ForPlacedReference("000003:Test.esm", "000004:Test.esm");
        Assert.True(session.AttachReference("Town", listener, "[{\"name\":\"ListenerScript\",\"properties\":[]}]").Ready);
        var script = Assert.Single(host.Instances);

        session.Activate(player, other);
        registrations.Add(script, "RemoteEvent", player.Key + "|OnActivate");
        session.Activate(other, player);
        session.Activate(player, other);
        session.DetachCell("Town");
        session.Activate(player, other);

        Assert.Equal(new (string?, string?)[] { (player.Key, other.Key) }, pings);
    }

    [Fact]
    public void UnregisterForAllEventsDropsOnlyTheScriptsAnimationRegistrations()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("ScriptObject", null, "Function UnregisterForAllEvents() native"),
            new ScriptSpec("Quitter", "Scriptname Quitter extends ScriptObject\nFunction All()\n  UnregisterForAllEvents()\nEndFunction\n"),
            new ScriptSpec("Bystander", "Scriptname Bystander extends ScriptObject\n")));
        var animations = new ReferenceAnimations(new NoClips());
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
                () => animations, () => null, () => null, () => null, () => null),
        };
        ScriptEventServiceAdoption.Enable(host, services);
        var quitter = host.Attach("Quitter");
        var bystander = host.Attach("Bystander");
        Assert.True(host.Initialize(quitter).Completed, quitter.Failure);
        Assert.True(animations.Register(quitter, PapyrusValue.None, "000A00", "Latch"));
        Assert.True(animations.Register(bystander, PapyrusValue.None, "000A00", "Latch"));

        var all = host.RunEvent(quitter, "All");

        Assert.True(all.Completed, TestHosts.Describe(host, all));
        Assert.Same(bystander, Assert.Single(animations.AnimationRegistrations).Instance);
    }

    [Fact]
    public void AScriptDropsOnlyItsOwnRegistrationsAndKeepsRunning()
    {
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("ScriptObject", null, "Function UnregisterForAllEvents() native", "Function UnregisterForAllRemoteEvents() native"),
            new ScriptSpec("Quitter", "Scriptname Quitter extends ScriptObject\nBool Property Finished Auto\n" +
                "Function RemoteOnly()\n  UnregisterForAllRemoteEvents()\nEndFunction\n" +
                "Function All()\n  UnregisterForAllEvents()\n  Finished = true\nEndFunction\n"),
            new ScriptSpec("Bystander", "Scriptname Bystander extends ScriptObject\n")));
        var registrations = new EventRegistrations();
        var custom = new CustomEventRegistry();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), registrations, custom,
                () => null, () => null, () => null, () => null, () => null),
        };
        ScriptEventServiceAdoption.Enable(host, services);
        var quitter = host.Attach("Quitter");
        var bystander = host.Attach("Bystander");
        Assert.True(host.Initialize(quitter).Completed, quitter.Failure);
        foreach (var owner in new[] { quitter, bystander })
        {
            registrations.Add(owner, "RemoteEvent", "a|OnActivate");
            registrations.Add(owner, "PlayerSleep", "");
            registrations.Add(owner, "InventoryEventFilter", "form");
            custom.Register(owner, "sender", "Done");
        }

        var remote = host.RunEvent(quitter, "RemoteOnly");

        Assert.True(remote.Completed, TestHosts.Describe(host, remote));
        Assert.Equal(new[] { "PlayerSleep", "InventoryEventFilter" },
            registrations.All.Where(entry => entry.Receiver == quitter).Select(entry => entry.Kind));

        var all = host.RunEvent(quitter, "All");

        Assert.True(all.Completed, TestHosts.Describe(host, all));
        Assert.True(host.TryReadScalarProperty(quitter, "Finished", out var finished) && (bool)finished);
        Assert.Equal(new[] { "InventoryEventFilter" },
            registrations.All.Where(entry => entry.Receiver == quitter).Select(entry => entry.Kind));
        Assert.Equal(3, registrations.All.Count(entry => entry.Receiver == bystander));
        Assert.Equal(new[] { bystander }, custom.ReceiversOf("sender", "Done"));
    }
}
