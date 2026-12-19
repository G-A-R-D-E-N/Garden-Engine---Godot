using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class FrontDoorFlowTests : HostFixture
{
    private const string TvKey = "04D1C6:Fallout4.esm";

    private sealed class TvClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation)
        {
            if (refKey != TvKey) return null;
            var screen = TelevisionPlaybackPlan.Classify([TelevisionPlaybackPlan.CommercialMeshName], 0, [], 12.0f);
            return TelevisionPlaybackPlan.ResolveClip(new AnimationClip(animation, 12.0f, []), screen);
        }
    }

    private sealed class TvSink : IAnimationSink
    {
        public readonly List<(string Clip, double Seconds, string Mesh, float OffsetU)> SteppedRows = [];
        public readonly List<bool> EndedRows = [];

        public void Started(string refKey, AnimationClip clip) { }

        public void Ended(string refKey, AnimationClip clip, bool completed) => EndedRows.Add(completed);

        public void Stepped(string refKey, AnimationClip clip, double seconds)
        {
            var frame = TelevisionPlaybackPlan.SampleFlipbook(TelevisionPlaybackPlan.ModeForClip(clip), seconds);
            SteppedRows.Add((clip.Name, seconds, frame.MeshName, frame.OffsetU));
        }
    }

    [Fact]
    public void GoingThroughALoadDoorFiresOnOpenByTheActivatorBeforeTravel()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form",
                "Event OnOpen(ObjectReference akActionRef)\nEndEvent",
                "Event OnClose(ObjectReference akActionRef)\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(String asEvent, ObjectReference akActionRef) global native"),
            new ScriptSpec("DoorListenerScript",
                "Scriptname DoorListenerScript extends ObjectReference\n" +
                "Event OnOpen(ObjectReference akActionRef)\n  Probe.Ping(\"open\", akActionRef)\nEndEvent\n" +
                "Event OnClose(ObjectReference akActionRef)\n  Probe.Ping(\"close\", akActionRef)\nEndEvent\n")));
        var order = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            order.Add(args[0].Text + ":" + (args[1].Reference as EngineObjectReference)?.Identity);
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var door = PapyrusOwnerId.ForPlacedReference("000900:Test.esm", "000478:Fallout4.esm");
        var player = PapyrusOwnerId.ForPlacedReference("000007:Fallout4.esm", "000014:Fallout4.esm");
        Assert.True(session.AttachReference("Cell", door, "[{\"name\":\"DoorListenerScript\",\"properties\":[]}]").Ready);

        var actions = new DoorTravelActions(
            () => session.OpenStateChanged(door, true, player),
            () => order.Add("teleport"),
            () => { order.Add("travel"); return true; });
        Assert.True(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false,
            () => { order.Add("probe"); return true; }, actions));
        Assert.Equal(new[] { "probe", "open:" + player.Key, "travel" }, order);

        order.Clear();
        session.OpenStateChanged(door, false, player);
        Assert.Equal(new[] { "close:" + player.Key }, order);

        order.Clear();
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false,
            () => { order.Add("probe"); return false; }, actions));
        Assert.Equal(new[] { "probe" }, order);

        order.Clear();
        var failedTravel = new DoorTravelActions(
            () => session.OpenStateChanged(door, true, player),
            () => order.Add("teleport"),
            () => { order.Add("travel-failed"); return false; });
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false,
            () => { order.Add("probe"); return true; }, failedTravel));
        Assert.Equal(new[] { "probe", "open:" + player.Key, "travel-failed" }, order);
    }

    [Fact]
    public void GrabbingAndLettingGoOfAReferenceFiresOnGrabThenOnRelease()
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", "Form",
                "Event OnGrab()\nEndEvent",
                "Event OnRelease()\nEndEvent"),
            TestHosts.Stub("Probe", null, "Function Ping(String asEvent) global native"),
            new ScriptSpec("GrabListenerScript",
                "Scriptname GrabListenerScript extends ObjectReference\n" +
                "Event OnGrab()\n  Probe.Ping(\"grab\")\nEndEvent\n" +
                "Event OnRelease()\n  Probe.Ping(\"release\")\nEndEvent\n")));
        var order = new List<string>();
        host.RegisterNative(new NativeId("Probe", "Ping"), args =>
        {
            order.Add(args[0].Text);
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate);
        var crate = PapyrusOwnerId.ForPlacedReference("000900:Test.esm", "000478:Fallout4.esm");
        Assert.True(session.AttachReference("Cell", crate, "[{\"name\":\"GrabListenerScript\",\"properties\":[]}]").Ready);

        session.GrabStateChanged(crate, true);
        session.GrabStateChanged(crate, false);

        Assert.Equal(new[] { "grab", "release" }, order);
    }

    [Fact]
    public void TelevisionCommercialClipTicksAndSamplesFlipbookFromReferenceAnimations()
    {
        var host = Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
            TestHosts.Stub("ScriptObject", null)));
        var sink = new TvSink();
        var animations = new ReferenceAnimations(new TvClips(), sink);

        Assert.True(animations.Play(TvKey, "com"));
        animations.Deliver(host, 1.0);
        animations.Deliver(host, 11.0);

        Assert.Equal(new[]
        {
            ("com", 1.0, TelevisionPlaybackPlan.CommercialMeshName, 0.5f),
            ("com", 12.0, TelevisionPlaybackPlan.CommercialMeshName, 0f),
        }, sink.SteppedRows);
        Assert.Equal(new[] { true }, sink.EndedRows);
        Assert.Equal(0, animations.Playing);
    }
}
