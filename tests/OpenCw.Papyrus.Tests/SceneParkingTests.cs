using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class SceneParkingTests
{
    private const string Quest = "000100:Test.esm";

    private sealed class ParkingWorld : ISceneWorld
    {
        public Dictionary<int, string> Actors { get; } = new();
        public List<string> Calls { get; } = new();
        public List<int> Stages { get; } = new();
        public Func<string, IReadOnlyList<Radicle.Interop.DialogueCondition>, bool>? StartConditions { get; set; }
        public string? ResolveActor(string quest, int alias) => Actors.GetValueOrDefault(alias);
        public bool StartConditionsHold(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) => StartConditions?.Invoke(scene, conditions) ?? true;
        public SpeechResult Speak(string context, string topic, string? actor) { Calls.Add($"speak {topic} {actor ?? "-"}"); return new(SpeechStatus.Spoken, 1.0, ""); }
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) { Calls.Add($"package {package} {actor ?? "-"}"); return new(true, ""); }
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) { Stages.Add(stage); return true; }
    }

    private static SceneDef MakeScene(string key, int phases, SceneActionDef[] actions, int? beginStage = null, int? endStage = null) =>
        new(key, Quest, Enumerable.Range(0, phases).Select(i => new ScenePhaseDef(i, $"P{i}", null, null)).ToArray(), actions, beginStage, endStage);

    private static SceneActionDef Dialogue(string topic, int alias, int phase, int? endPhase = null) =>
        new(topic, SceneActionKind.Dialogue, alias, phase, endPhase ?? phase, false, topic, 0);

    private static SceneActionDef Timer(string name, int alias, int phase, double seconds = 1.0) =>
        new(name, SceneActionKind.Timer, alias, phase, phase, false, null, seconds);

    [Fact]
    public void SceneWithAllAbsentActorsParksWithoutBurningPhasesAndResumesWhenActorLoads()
    {
        const string sceneKey = "000200:Test.esm";
        var world = new ParkingWorld();
        var def = MakeScene(sceneKey, 2, [Dialogue("Line0", 1, 0), Dialogue("Line1", 1, 1)], beginStage: 5, endStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(sceneKey).Outcome);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPlaying(sceneKey));
        Assert.True(runtime.IsParked(sceneKey));
        Assert.Equal(1, runtime.ParkedCount);
        Assert.Empty(world.Calls);
        Assert.Empty(world.Stages);
        Assert.Equal(0, runtime.ReportOf(sceneKey)!.ActorAbsent);
        Assert.False(runtime.ReportOf(sceneKey)!.Completed);

        runtime.Tick(10.0);
        Assert.True(runtime.IsParked(sceneKey));
        Assert.Empty(world.Calls);
        Assert.Equal(0, runtime.NotifyActorLoaded("000999:Test.esm"));
        Assert.True(runtime.IsParked(sceneKey));

        world.Actors[1] = "000A01:Test.esm";
        Assert.Equal(1, runtime.NotifyActorLoaded("000A01:Test.esm"));
        Assert.False(runtime.IsParked(sceneKey));
        Assert.Equal(0, runtime.ParkedCount);

        runtime.Tick(0.1);
        runtime.Tick(1.5);
        runtime.Tick(1.5);
        var report = runtime.ReportOf(sceneKey)!;
        Assert.True(report.Completed);
        Assert.True(report.EndStageSet);
        Assert.Equal(2, report.Spoken);
        Assert.Equal(0, report.ActorAbsent);
        Assert.Equal([5, 10], world.Stages);
        Assert.Equal(["speak Line0 000A01:Test.esm", "speak Line1 000A01:Test.esm"], world.Calls);
    }

    [Fact]
    public void WakeParkedScenesResumesOnlyScenesWithNowLiveActors()
    {
        const string sceneA = "000201:Test.esm", sceneB = "000202:Test.esm";
        var world = new ParkingWorld();
        var defs = new Dictionary<string, SceneDef>
        {
            [sceneA] = MakeScene(sceneA, 1, [Dialogue("TopicA", 1, 0)]),
            [sceneB] = MakeScene(sceneB, 1, [Dialogue("TopicB", 2, 0)]),
        };
        var runtime = new SceneRuntime(k => defs.GetValueOrDefault(k), world);

        runtime.Start(sceneA);
        runtime.Start(sceneB);
        runtime.Tick(0.1);
        Assert.Equal(2, runtime.ParkedCount);

        world.Actors[1] = "000A01:Test.esm";
        Assert.Equal(1, runtime.WakeParkedScenes());
        Assert.False(runtime.IsParked(sceneA));
        Assert.True(runtime.IsParked(sceneB));
        Assert.Equal(1, runtime.ParkedCount);

        runtime.Tick(0.1);
        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(sceneA)!.Completed);
        Assert.False(runtime.ReportOf(sceneB)!.Completed);
        Assert.True(runtime.IsParked(sceneB));
    }

    [Fact]
    public void PureTimerAndRadioScenesDoNotParkWhenNoActorsAreLive()
    {
        const string timerScene = "000203:Test.esm", radioScene = "000204:Test.esm";
        var world = new ParkingWorld();
        var defs = new Dictionary<string, SceneDef>
        {
            [timerScene] = MakeScene(timerScene, 1, [Timer("Wait", -1, 0)]),
            [radioScene] = MakeScene(radioScene, 1, [new SceneActionDef("Broadcast", SceneActionKind.Radio, 1, 0, 0, false, "RadioTopic", 0)]),
        };
        var runtime = new SceneRuntime(k => defs.GetValueOrDefault(k), world);

        runtime.Start(timerScene);
        runtime.Start(radioScene);
        runtime.Tick(0.1);
        Assert.Equal(0, runtime.ParkedCount);
        Assert.False(runtime.IsParked(timerScene));
        Assert.False(runtime.IsParked(radioScene));

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(timerScene)!.Completed);
        Assert.True(runtime.ReportOf(radioScene)!.Completed);
    }

    [Fact]
    public void StopClearsParkedScene()
    {
        const string sceneKey = "000205:Test.esm";
        var world = new ParkingWorld();
        var def = MakeScene(sceneKey, 1, [Dialogue("Topic", 1, 0)]);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.True(runtime.IsParked(sceneKey));

        Assert.True(runtime.Stop(sceneKey));
        Assert.False(runtime.IsPlaying(sceneKey));
        Assert.False(runtime.IsParked(sceneKey));
        Assert.Equal(0, runtime.ParkedCount);
    }

    [Fact]
    public void SceneSkipsIneligiblePhaseZeroAndRunsEligiblePhaseOneWithoutParking()
    {
        const string sceneKey = "000206:Test.esm";
        var world = new ParkingWorld { StartConditions = (_, _) => false };
        var cond = new Radicle.Interop.DialogueCondition(0, 0x3F800000, 0, 0, 0, 0, 0, 0, 0, null, null);
        var phases = new[] { new ScenePhaseDef(0, "P0", null, null, StartConditions: [cond]), new ScenePhaseDef(1, "P1", null, null) };
        var def = new SceneDef(sceneKey, Quest, phases, [Dialogue("AbsentLine", 1, 0), Timer("Timer1", -1, 1)], BeginStage: 5, EndStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.False(runtime.IsParked(sceneKey));
        Assert.Equal([5], world.Stages);

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(sceneKey)!.Completed);
        Assert.Equal([5, 10], world.Stages);
    }

    [Fact]
    public void LineJumpFromParkedPhaseToNoActorPhaseUnparksScene()
    {
        const string sceneKey = "000207:Test.esm";
        var world = new ParkingWorld();
        var def = MakeScene(sceneKey, 2, [Dialogue("AbsentLine", 1, 0), Timer("Timer1", -1, 1)], endStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.True(runtime.IsParked(sceneKey));

        runtime.LineStartsScene(sceneKey, "P1");
        runtime.Tick(0.1);
        Assert.False(runtime.IsParked(sceneKey));

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(sceneKey)!.Completed);
        Assert.Equal([10], world.Stages);
    }

    [Fact]
    public void LineJumpExcludesSpanningDialogueFromParkedCheck()
    {
        const string sceneKey = "000208:Test.esm";
        var world = new ParkingWorld();
        var def = MakeScene(sceneKey, 2, [Dialogue("SpanningTalk", 1, 0, endPhase: 1), Timer("Timer1", -1, 1)], endStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.True(runtime.IsParked(sceneKey));

        runtime.LineStartsScene(sceneKey, "P1");
        runtime.Tick(0.1);
        Assert.False(runtime.IsParked(sceneKey));

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(sceneKey)!.Completed);
        Assert.Equal([10], world.Stages);
    }

    [Fact]
    public void ParkedSceneWakesOnBoundedRecheckWhenAliasBecomesResolvable()
    {
        const string sceneKey = "000209:Test.esm";
        var world = new ParkingWorld();
        var def = MakeScene(sceneKey, 1, [Dialogue("AliasLine", 1, 0)], endStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.True(runtime.IsParked(sceneKey));

        world.Actors[1] = "000A09:Test.esm";
        runtime.Tick(0.2);
        Assert.True(runtime.IsParked(sceneKey));

        runtime.Tick(SceneRuntime.ParkedRecheckIntervalSeconds);
        Assert.False(runtime.IsParked(sceneKey));

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(sceneKey)!.Completed);
        Assert.Equal([10], world.Stages);
    }

    [Fact]
    public void BeginStageMakingSkippedTimerPhaseEligibleDoesNotParkOnLaterAbsentActorPhase()
    {
        const string sceneKey = "000210:Test.esm";
        var world = new ParkingWorld();
        var requireBeginStage = new[] { new Radicle.Interop.DialogueCondition(0, 0, 0, 58, 0, 0, 0, 0, 0, null, null) };
        world.StartConditions = (_, conditions) => !ReferenceEquals(conditions, requireBeginStage) || world.Stages.Contains(5);
        var phases = new[] { new ScenePhaseDef(0, "P0", null, null, StartConditions: requireBeginStage), new ScenePhaseDef(1, "P1", null, null) };
        var def = new SceneDef(sceneKey, Quest, phases, [Timer("Timer0", -1, 0), Dialogue("Line1", 1, 1)], BeginStage: 5, EndStage: 10);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world);

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPlaying(sceneKey));
        Assert.False(runtime.IsParked(sceneKey));
        Assert.Contains(5, world.Stages);
        Assert.Equal(0, runtime.ReportOf(sceneKey)!.ActorAbsent);
    }

    [Fact]
    public void TimerWithAliasIsNotActorBearingForParking()
    {
        const string timerOnlyScene = "000211:Test.esm", mixedScene = "000212:Test.esm";
        var world = new ParkingWorld();
        world.Actors[2] = "000A02:Test.esm";
        var defs = new Dictionary<string, SceneDef>
        {
            [timerOnlyScene] = MakeScene(timerOnlyScene, 1, [Timer("AliasedTimer", 1, 0)], endStage: 10),
            [mixedScene] = MakeScene(mixedScene, 1, [Timer("LiveAliasedTimer", 2, 0), Dialogue("AbsentLine", 1, 0)]),
        };
        var runtime = new SceneRuntime(k => defs.GetValueOrDefault(k), world);

        runtime.Start(timerOnlyScene);
        runtime.Start(mixedScene);
        runtime.Tick(0.1);
        Assert.False(runtime.IsParked(timerOnlyScene));
        Assert.True(runtime.IsParked(mixedScene));

        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(timerOnlyScene)!.Completed);
        Assert.True(runtime.IsParked(mixedScene));
    }

    [Fact]
    public void PhaseStartFragmentFillingDialogueAliasIsNotBlockedByParking()
    {
        const string sceneKey = "000213:Test.esm";
        var world = new ParkingWorld();
        var fragments = new SceneFragmentsDef("SF_Test", [], null, null, [new ScenePhaseFragmentDef(0, false, "SF_Test", "Fragment_Phase_01_Begin")]);
        var def = new SceneDef(sceneKey, Quest, [new ScenePhaseDef(0, "P0", null, null)], [Dialogue("InitLine", 1, 0)], null, 10, Fragments: fragments);
        var runtime = new SceneRuntime(k => k == sceneKey ? def : null, world, runFragment: (_, _, _, _, _) => { world.Actors[1] = "000A13:Test.esm"; return (true, ""); });

        runtime.Start(sceneKey);
        runtime.Tick(0.1);
        Assert.False(runtime.IsParked(sceneKey));
        Assert.Equal(["speak InitLine 000A13:Test.esm"], world.Calls);
        Assert.Equal(0, runtime.ReportOf(sceneKey)!.ActorAbsent);
    }
}
