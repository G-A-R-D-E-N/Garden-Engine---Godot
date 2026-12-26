using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class OpeningAnimEventsTests
{
    [Theory]
    [InlineData("MaleAtMirror", AnimationEventKind.CharGen, "")]
    [InlineData("FemaleAtMirror", AnimationEventKind.CharGen, "")]
    [InlineData("CharGenSkeletonReset", AnimationEventKind.CharGen, "")]
    [InlineData("FirstPersonInitialized", AnimationEventKind.CharGen, "")]
    [InlineData("initiateStart", AnimationEventKind.CharGen, "")]
    [InlineData("dyn_talkGeneric", AnimationEventKind.CharGen, "")]
    [InlineData("AnimFaceArchetype:AnimFaceArchetypeNeutral", AnimationEventKind.FaceArchetype, "AnimFaceArchetypeNeutral")]
    [InlineData("AnimFaceArchetype:AnimFaceArchetypeFriendly", AnimationEventKind.FaceArchetype, "AnimFaceArchetypeFriendly")]
    public void Classify_recognizes_chargen_and_face_archetype_events(string name, AnimationEventKind expectedKind, string expectedArg)
    {
        var kind = AnimationEventNames.Classify(name, out var arg);
        Assert.Equal(expectedKind, kind);
        Assert.Equal(expectedArg, arg);
    }

    [Fact]
    public void Debug_SendAnimationEvent_forwards_to_script_host_state()
    {
        var state = new FakeAnimationState();
        var sender = EngineValue.FromReference(new EngineRefHandle("00000014:Fallout4.esm", "Actor"));
        HostEventServiceNativeAdapters.SendAnimationEvent(state, sender, EngineValue.FromString("MaleAtMirror"));

        Assert.Single(state.Sent);
        Assert.Equal(("00000014:Fallout4.esm", "MaleAtMirror"), state.Sent[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_intro_weather_calls_reach_the_weather_system_and_never_stop_the_script(bool connected)
    {
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("Weather", "Form", "Function ReleaseOverride() global native", "Function SetActive(Bool abOverride = false, Bool abAccelerate = false) native", "Function ForceActive(Bool abOverride = false) native"),
            new ScriptSpec("NukeWeatherCaller", """
                Scriptname NukeWeatherCaller
                Weather Property Fog Auto
                Bool Property Finished Auto
                Function Run()
                  Weather.ReleaseOverride()
                  Fog.SetActive(true, true)
                  Fog.ForceActive(false)
                  Fog.ForceActive(true)
                  Fog.ForceActive()
                  Finished = true
                EndFunction

                """));
        var calls = new List<string>();
        var logs = new List<string>();
        new SupplementNativeAdapters(host, logs.Add,
            releaseWeather: connected ? () => { calls.Add("release"); return true; } : null,
            overrideWeather: connected ? (key, locked, instant) => { calls.Add($"{key} {locked} {instant}"); return true; } : null).Bind();
        var instance = host.Attach("NukeWeatherCaller", new Dictionary<string, PapyrusValue> { ["Fog"] = Ref("001F61FD:Fallout4.esm") });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");

        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "Finished", out var finished));
        Assert.Equal(true, finished);
        Assert.Equal(connected ? ["release", "1F61FD:Fallout4.esm True True", "1F61FD:Fallout4.esm False True", "1F61FD:Fallout4.esm True True", "1F61FD:Fallout4.esm False True"] : [], calls);
        Assert.Equal(connected ? 0 : 5, logs.Count);
    }

    [Fact]
    public void The_runner_trigger_can_ask_whether_the_player_sees_a_reference()
    {
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, TestHosts.DefaultGate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Actor", "ObjectReference", "Bool Function HasDetectionLOS(ObjectReference akOther) native"),
            new ScriptSpec("SightCaller", """
                Scriptname SightCaller
                Actor Property Viewer Auto
                ObjectReference Property Runner Auto
                Bool Property Seen Auto
                Function Run()
                  Seen = Viewer.HasDetectionLOS(Runner)
                EndFunction

                """));
        var state = new FakeAnimationState();
        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(), new ActorPresentationService(),
            new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(), new AudioVisualService(), new UiMenuService()) { ScriptHostState = state };
        var native = new NativeId("Actor", "HasDetectionLOS");
        Assert.Contains(native, WorldStateServiceNativeAdapters.Adopted);
        Assert.True(host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject));
        var instance = host.Attach("SightCaller", new Dictionary<string, PapyrusValue> { ["Viewer"] = Ref("000014:Fallout4.esm"), ["Runner"] = Ref("1256FF:Fallout4.esm") });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");

        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.True(host.TryReadScalarProperty(instance, "Seen", out var seen));
        Assert.Equal(true, seen);
        Assert.Single(state.Sight);
    }

    private static PapyrusValue Ref(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private sealed class FakeAnimationState : IScriptHostStateService
    {
        public List<string> Sight { get; } = [];
        public bool WorldHasDirectLos(string viewer, string target, string sourceNode, string targetNode) { Sight.Add(target); return true; }

        public List<(string Source, string EventName)> Sent { get; } = [];

        public bool SendAnimationEvent(string sourceKey, string eventName)
        {
            Sent.Add((sourceKey, eventName));
            return true;
        }
    }
}
