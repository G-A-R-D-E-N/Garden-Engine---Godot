using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class LineOfSightEventTests : HostFixture
{
    [Fact]
    public void ALineOfSightRegistrationFiresOnceWhenSightChangesAndCanBeUndone()
    {
        const string viewer = "000014:Fallout4.esm";
        const string door = "00110010:Fallout4.esm";
        const string lamp = "00110011:Fallout4.esm";
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "Function RegisterForDirectLOSGain(ObjectReference akViewer, ObjectReference akTarget, String asViewerNode, String asTargetNode) native",
                "Function RegisterForDirectLOSLost(ObjectReference akViewer, ObjectReference akTarget, String asViewerNode, String asTargetNode) native",
                "Function RegisterForDetectionLOSLost(Actor akViewer, ObjectReference akTarget) native",
                "Function UnregisterForLOS(ObjectReference akViewer, ObjectReference akTarget) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference"),
            new ScriptSpec("SightProbe",
                "Scriptname SightProbe extends ScriptObject\n" +
                "Actor Property Viewer Auto\n" +
                "ObjectReference Property Door Auto\n" +
                "ObjectReference Property Lamp Auto\n" +
                "Int Property Lost Auto\n" +
                "Int Property Gained Auto\n" +
                "Function Register()\n" +
                "  RegisterForDirectLOSLost(Viewer, Door, \"Head\", \"\")\n" +
                "  RegisterForDirectLOSGain(Viewer, Lamp, \"\", \"\")\n" +
                "EndFunction\n" +
                "Function RegisterThenForget()\n" +
                "  RegisterForDirectLOSGain(Viewer, Lamp, \"\", \"\")\n" +
                "  RegisterForDetectionLOSLost(Viewer, Lamp)\n" +
                "  UnregisterForLOS(Viewer, Lamp)\n" +
                "EndFunction\n" +
                "Event OnLostLOS(ObjectReference akViewer, ObjectReference akTarget)\n" +
                "  Lost += 1\n" +
                "EndEvent\n" +
                "Event OnGainLOS(ObjectReference akViewer, ObjectReference akTarget)\n" +
                "  Gained += 1\n" +
                "EndEvent\n")));
        var registrations = new EventRegistrations();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), registrations, new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null),
        };
        new CoreNativeAdapters(host, gate, () => null, () => viewer, _ => { }).Bind();
        ScriptEventServiceAdoption.Enable(host, services);
        PapyrusValue Reference(string key, string type) =>
            PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });
        var probe = host.Attach("SightProbe", new Dictionary<string, PapyrusValue>
        {
            ["Viewer"] = Reference(viewer, "Actor"),
            ["Door"] = Reference(door, "ObjectReference"),
            ["Lamp"] = Reference(lamp, "ObjectReference"),
        });
        Assert.True(host.Initialize(probe).Completed, probe.Failure);
        var registered = host.RunEvent(probe, "Register");
        Assert.True(registered.Completed, TestHosts.Describe(host, registered));

        var loaded = false;
        var seen = new HashSet<string> { door };
        var doorNode = "";
        var events = new ReferenceDistanceEvents(registrations, _ => null,
            key => new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", key)) { ScriptType = "ObjectReference" },
            _ => { },
            (_, target, viewerNode, _) =>
            {
                if (target == door) doorNode = viewerNode;
                return loaded ? seen.Contains(target) : null;
            });

        Assert.Equal(0, events.Deliver(host, null, 1));
        loaded = true;
        Assert.Equal(0, events.Deliver(host, null, 1));
        Assert.Equal("Head", doorNode);

        seen.Clear();
        Assert.Equal(0, events.Deliver(host, null, double.NaN));
        Assert.Equal(0, events.Deliver(host, null, -1.0));
        Assert.Equal(1, events.Deliver(host, null, 1));
        Assert.Equal(0, events.Deliver(host, null, 1));
        seen.Add(lamp);
        Assert.Equal(1, events.Deliver(host, null, 1));

        Assert.True(host.TryReadScalarProperty(probe, "Lost", out var lost));
        Assert.Equal("1", lost!.ToString());
        Assert.True(host.TryReadScalarProperty(probe, "Gained", out var gained));
        Assert.Equal("1", gained!.ToString());
        Assert.Equal(0, registrations.Count);

        registrations.Add(probe, ScriptEventNativeAdapters.DistanceLessKind, $"{viewer}|{door}|10");
        registrations.Add(probe, ScriptEventNativeAdapters.DistanceLessKind, $"{viewer}|{door}|NaN");
        var badDist = new ReferenceDistanceEvents(registrations, _ => (double.NaN, 0, 0),
            key => new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", key)) { ScriptType = "ObjectReference" },
            _ => { });
        Assert.Equal(0, badDist.Deliver(host, null, 1));
        registrations.Clear();

        var forgotten = host.RunEvent(probe, "RegisterThenForget");
        Assert.True(forgotten.Completed, TestHosts.Describe(host, forgotten));
        Assert.Equal(0, registrations.Count);
    }
}
