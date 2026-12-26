namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

public sealed class SceneFlowTests
{
    private const string Quest = "027411:Test.esm";
    private const string Scene = "03467E:Test.esm";

    private sealed class World : ISceneWorld
    {
        public List<string> Calls { get; } = new();

        public Dictionary<ushort, CtdaVerdict> Verdicts { get; } = new();

        public Dictionary<(string From, string To), double> Distances { get; } = new();

        public SpeechCompletion? Reply { get; set; }

        public SpeechCompletion? AskPlayer(string scene, int phase, string? actor) => Reply;

        public string? ResolveActor(string quest, int alias) => alias == SceneRuntime.PlayerAliasId ? SceneRuntime.PlayerRefKey : $"A{alias}:Test.esm";

        public double? Distance(string from, string to) => Distances.TryGetValue((from, to), out var apart) ? apart : null;

        public CtdaOutcome JudgeStartConditions(string scene, IReadOnlyList<DialogueCondition> conditions) =>
            new(Verdicts[conditions[0].Function], 0, conditions[0].Function, 1);

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak {topic}");
            return new SpeechResult(SpeechStatus.Spoken, 1.0, "");
        }

        public void StopSpeech(string context, string actor) => Calls.Add("stop-speech");

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage)
        {
            Calls.Add($"stage {stage}");
            return true;
        }

        public void StopQuest(string quest) => Calls.Add($"stop-quest {quest}");

        public bool StageIsDone { get; set; }

        public bool? StageDone(string quest, int stage) => StageIsDone;

        public double? MaxDialogueDistance => 500;

        public double? GlobalValue(string global) => global == "G:Test.esm" ? 0 : null;
    }

    private static DialogueCondition Row(ushort function) => new(0, 0x3F800000, function, 0, 0, 0, 0, 0, 0, null, null);

    private static SceneActionDef Line(int phase) => new($"Dialogue#{phase}", SceneActionKind.Dialogue, 1, phase, phase, false, $"T{phase}", 0);

    private static SceneRuntime Runtime(SceneDef def, World world, List<string>? log = null) =>
        new(key => key == Scene ? def : null, world, log is null ? null : log.Add);

    private static void Run(SceneRuntime runtime, int ticks = 20)
    {
        for (var i = 0; i < ticks; i++) runtime.Tick(1.1);
    }

    [Theory]
    [InlineData(CtdaVerdict.True, new[] { "stage 5", "stage 20", "speak T0", "stage 21", "speak T1", "stage 10" })]
    [InlineData(CtdaVerdict.False, new[] { "stage 5", "speak T1", "stage 10" })]
    public void APhaseWithAFalseStartListIsSkippedWhole(CtdaVerdict verdict, string[] calls)
    {
        var world = new World { Verdicts = { [1] = verdict } };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", 20, 21, [Row(1)]), new(1, "p1", null, null)], [Line(0), Line(1)], 5, 10);
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        Run(runtime);

        Assert.Equal(calls, world.Calls);
    }

    [Fact]
    public void ASceneWithEveryPhaseFalseStillBeginsAndEnds()
    {
        var world = new World { Verdicts = { [1] = CtdaVerdict.False } };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", 20, 21, [Row(1)])], [Line(0)], 5, 10);
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        Run(runtime);

        Assert.Equal(["stage 5", "stage 10"], world.Calls);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Theory]
    [InlineData(100.0, true)]
    [InlineData(900.0, false)]
    public void AStartDistanceIsMeasuredThroughTheWorld(double apart, bool plays)
    {
        var distance = new DialogueCondition(0xA0, 0x43AF0000, 1, 0, 43, 0, 5, 0, 7, null, null);
        SceneCompletionCondition[] rules = [new(distance, null, null, Distance: ((null, 7), (null, 43)))];
        var world = new World { Distances = { [("A7:Test.esm", "A43:Test.esm")] = apart } };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null, [distance], StartRules: rules)], [Line(0)], null, null);
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        Run(runtime);

        Assert.Equal(plays, world.Calls.Contains("speak T0"));
    }

    private static SceneRuntime Scripted(World world, string? hostRefusal = null)
    {
        var fragments = new SceneFragmentsDef("SF", [], null, new("SF", "End"), [new(1, true, "SF", "Phase1End")]);
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null), new(1, "p1", null, 21)], [Line(0), Line(1)], null, 10, HostRefusal: hostRefusal, Fragments: fragments);
        return new SceneRuntime(_ => def, world, runFragment: (_, _, _, _, function) =>
        {
            world.Calls.Add(function);
            return (true, "");
        });
    }

    [Fact]
    public void AScriptStopRunsTheSceneEndingButNotThePhaseEnding()
    {
        var world = new World();
        var runtime = Scripted(world);
        runtime.Start(Scene);
        for (var i = 0; i < 20 && !world.Calls.Contains("speak T1"); i++) runtime.Tick(1.1);
        world.Calls.Clear();

        Assert.True(runtime.Stop(Scene));
        Assert.False(runtime.Stop(Scene));

        Assert.Equal(["stop-speech", "stage 10", "End"], world.Calls);
    }

    [Fact]
    public void ASuspendedSceneRunsNothingAndDoesNotResumeOnceStopped()
    {
        var world = new World();
        var runtime = Scripted(world);
        runtime.Start(Scene);
        var state = Assert.Single(runtime.Capture());
        world.Calls.Clear();

        Assert.True(runtime.Suspend(Scene));
        Assert.Empty(world.Calls);
        Assert.True(runtime.Stop(Scene));

        Assert.Equal(["stage 10", "End"], world.Calls);
        Assert.True(runtime.IsDropped(Scene));
        Assert.Equal(SceneStartOutcome.AlreadyPlaying, runtime.Resume(state).Outcome);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStopQuestOnEndSceneStopsItsQuestAfterTheEndStage(bool stopped)
    {
        var world = new World();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)], [Line(0)], null, 10, Flags: 0x2);
        var runtime = Runtime(def, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        if (stopped) runtime.Stop(Scene);
        else Run(runtime);

        Assert.Equal(["stage 10", $"stop-quest {Quest}"], world.Calls.Where(call => call.StartsWith("stage") || call.StartsWith("stop-quest")));
    }

    [Theory]
    [InlineData((byte)0, null)]
    [InlineData((byte)4, "G:Test.esm")]
    public void ARepeatingSceneStartsOverUntilItsListTurnsFalse(byte flags, string? global)
    {
        var function = Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value;
        var world = new World();
        SceneCompletionCondition[] list = [new(Row(function) with { FlagsByte = flags, ComparisonRaw = 0 }, Quest, null, ComparisonGlobal: global)];
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)], [Line(0)], 5, 10, Flags: 0x8, RepeatConditions: list);
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        Run(runtime);

        Assert.True(world.Calls.Count(call => call == "speak T0") > 1);
        Assert.Single(world.Calls, "stage 5");
        Assert.DoesNotContain("stage 10", world.Calls);

        world.StageIsDone = true;
        Run(runtime);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.Single(world.Calls, "stage 10");
    }

    [Fact]
    public void ARepeatingSceneWithNoPhaseToPlayWaitsAndResumes()
    {
        var world = new World { Verdicts = { [1] = CtdaVerdict.False } };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null, [Row(1)])], [Line(0)], null, 10, Flags: 0x8);
        var runtime = Runtime(def, world);
        runtime.Start(Scene);
        Run(runtime);
        var state = Assert.Single(runtime.Capture());
        runtime.StopAll();

        Assert.Equal(SceneStartOutcome.Started, runtime.Resume(state).Outcome);
        world.Verdicts[1] = CtdaVerdict.True;
        Run(runtime, 2);

        Assert.Contains("speak T0", world.Calls);
        Assert.DoesNotContain("stage 10", world.Calls);
    }

    [Fact]
    public void ARepeatingSceneJudgesTheNextPassAsAFreshOne()
    {
        var world = new World();
        SceneCompletionCondition[] unplayed = [new(Row(1) with { ComparisonRaw = 0 }, null, "Dialogue#0")];
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null, [unplayed[0].Rule], StartRules: unplayed)], [Line(0)], null, null, Flags: 0x8);
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        Run(runtime);

        Assert.True(world.Calls.Count(call => call == "speak T0") > 1);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public void ANewPassWaitsOnlyForItsOwnSpeakersTrailingLine(int alias, int passesBeforeTheLineEnds)
    {
        var world = new World();
        SceneCompletionCondition[] half = [new(Row(1) with { FlagsByte = 0x60, ComparisonRaw = 0x42480000 }, null, "Dialogue#1", Percent: true)];
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null), new(1, "p1", null, null, CompletionConditions: half)], [Line(0), Line(1) with { Alias = alias }], null, null, Flags: 0x8);
        var runtime = Runtime(def, world);
        runtime.Start(Scene);
        for (var i = 0; i < 30 && !world.Calls.Contains("speak T1"); i++) runtime.Tick(0.1);

        for (var i = 0; i < 7; i++) runtime.Tick(0.1);
        Assert.Equal(passesBeforeTheLineEnds, world.Calls.Count(call => call == "speak T0"));

        for (var i = 0; i < 5; i++) runtime.Tick(0.1);
        Assert.Equal(2, world.Calls.Count(call => call == "speak T0"));
    }

    [Fact]
    public void AStoppingQuestEndsItsScenesWithoutSettingTheirEndStage()
    {
        var world = new World();
        var runtime = Scripted(world);
        runtime.Start(Scene);
        runtime.Tick(0.1);
        world.Calls.Clear();

        runtime.StopQuestScenes("000001:Test.esm");
        Assert.True(runtime.IsPlaying(Scene));
        runtime.StopQuestScenes(Quest);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.Equal(["stop-speech", "End"], world.Calls);
    }

    private const string MenuOnly = "action PlayerDialogue#9 is a player dialogue action, which only the dialogue menu runs";

    private static SceneDef Conversation(uint flags) => new(Scene, Quest,
        [new(0, "p0", null, null), new(1, "away", null, null, Flags: 0x1), new(2, "p2", null, null)],
        [Line(0), Line(1), Line(2), new("PlayerDialogue#9", SceneActionKind.PlayerDialogue, 1, 2, 2, false, null, 0)],
        null, 10, HostRefusal: MenuOnly, Flags: flags);

    private static void Apart(World world, double distance) => world.Distances[(SceneRuntime.PlayerRefKey, "A1:Test.esm")] = distance;

    [Theory]
    [InlineData(0x20u, false, new[] { "speak T0", "speak T2" })]
    [InlineData(0x20u, true, new[] { "speak T0", "speak T1" })]
    [InlineData(0x60u, true, new[] { "speak T0", "speak T2" })]
    public void WalkingOffPlaysOnlyTheWalkAwayPhases(uint flags, bool leaves, string[] spoken)
    {
        var reply = new SpeechCompletion();
        reply.Complete();
        var world = new World { Reply = reply };
        Apart(world, 100);
        var runtime = Runtime(Conversation(flags), world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        if (leaves) Apart(world, 900);
        Run(runtime);

        Assert.Equal(spoken, world.Calls.Where(call => call.StartsWith("speak")));
        Assert.False(runtime.IsPlaying(Scene));
        Assert.Single(world.Calls, "stage 10");
    }

    [Fact]
    public void ClosingAHostedConversationFromAfarPlaysTheWalkAwayPhase()
    {
        var world = new World();
        Apart(world, 900);
        var runtime = Runtime(Conversation(0x20), world);
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        runtime.HostPhase(Scene, 0);
        runtime.Tick(0.1);

        Assert.True(runtime.StopHosted(Scene));
        Assert.True(runtime.IsPlaying(Scene));
        Run(runtime);

        Assert.Equal(["speak T1"], world.Calls.Where(call => call.StartsWith("speak")));
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void DiscardingAHostedSceneRunsNoEndHandling()
    {
        var world = new World();
        var runtime = Scripted(world, "hosted");
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        runtime.HostPhase(Scene, 0);
        runtime.Tick(0.1);
        world.Calls.Clear();

        Assert.True(runtime.DiscardHosted(Scene));

        Assert.False(runtime.IsPlaying(Scene));
        Assert.Empty(world.Calls);
        Assert.False(runtime.DiscardHosted(Scene));
    }

    [Fact]
    public void AWalkAwayDecisionSurvivesASaveBeforeTheNextTick()
    {
        var world = new World();
        Apart(world, 900);
        var runtime = Runtime(Conversation(0x20), world);
        runtime.StartHosted(Scene);
        runtime.HostPhase(Scene, 0);
        runtime.Tick(0.1);
        Assert.True(runtime.StopHosted(Scene));
        var state = Assert.Single(runtime.Capture());
        runtime.StopAll();
        Apart(world, 100);
        world.Calls.Clear();

        Assert.Equal(SceneStartOutcome.Started, runtime.Resume(state).Outcome);
        Run(runtime);

        Assert.Equal(["speak T1"], world.Calls.Where(call => call.StartsWith("speak")));
    }

    [Fact]
    public void AHostedStartRetiresTheParkedRunSoTheSceneEndsOnce()
    {
        var world = new World();
        var runtime = Scripted(world, "hosted");
        runtime.Start(Scene);
        Assert.True(runtime.Suspend(Scene));
        runtime.StartHosted(Scene);

        Assert.True(runtime.Stop(Scene));
        Assert.False(runtime.Stop(Scene));
        Assert.Single(world.Calls, "stage 10");
    }

    [Fact]
    public void AnEarlierHostCannotReleaseANewerRun()
    {
        var runtime = Scripted(new World(), "hosted");
        var held = runtime.StartHosted(Scene).Run;
        Assert.True(runtime.DiscardHosted(Scene, held));
        runtime.StartHosted(Scene);

        Assert.False(runtime.HostEnd(Scene, held));
        Assert.False(runtime.DiscardHosted(Scene, held));
        Assert.True(runtime.IsPlaying(Scene));
    }

    [Theory]
    [InlineData(false, new[] { "End" })]
    [InlineData(true, new string[0])]
    public void AStoppedQuestRetiresASceneStillWaitingToResume(bool rollingBack, string[] calls)
    {
        var world = new World();
        var runtime = Scripted(world);
        var resumes = new SceneResumeQueue();
        resumes.Enqueue([new SceneRunState(Scene, 0)]);

        runtime.QuestStopped(Quest, forLoad: false, rollingBack, resumes);

        Assert.Empty(resumes.States);
        Assert.Equal(calls, world.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStartRetiresTheQueuedSnapshotSoANewerSuspensionSurvives(bool restored)
    {
        var runtime = Scripted(new World());
        var resumes = new SceneResumeQueue();
        SceneRunState[] queued = [new(Scene, 1)];
        if (restored) SceneStateSave.Restore(new SceneStateSnapshot(queued, []), runtime, null, resumes);
        else
        {
            resumes.Tick(0, runtime);
            resumes.Enqueue(queued);
        }

        runtime.Start(Scene);
        Assert.True(runtime.Suspend(Scene));

        Assert.Empty(resumes.States);
        Assert.Equal(0, resumes.Tick(1, runtime).resumed);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void AStopInsideAScriptCallHoldsTheEndScriptAndQuestStopForTheNextTick()
    {
        var world = new World();
        var inScript = false;
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)], [Line(0)], null, 10, Flags: 0x2, Fragments: new("SF", [], null, new("SF", "End"), []));
        var runtime = new SceneRuntime(_ => def, world, inScriptCall: () => inScript, runFragment: (_, _, _, _, function) =>
        {
            world.Calls.Add(function);
            return (true, "");
        });
        runtime.Start(Scene);
        runtime.Tick(0.1);
        world.Calls.Clear();

        inScript = true;
        Assert.True(runtime.Stop(Scene));
        Assert.Equal(["stop-speech", "stage 10"], world.Calls);
        inScript = false;
        runtime.Tick(0.1);
        runtime.Tick(0.1);

        Assert.Equal(["stop-speech", "stage 10", "End", $"stop-quest {Quest}"], world.Calls);
    }

    [Fact]
    public void SettlingRunsAnEndingHeldByAnotherHeldEndScript()
    {
        const string Other = "03467F:Test.esm";
        var world = new World();
        var inScript = false;
        SceneRuntime? runtime = null;
        var fragments = new SceneFragmentsDef("SF", [], null, new("SF", "End"), []);
        runtime = new SceneRuntime(key => new SceneDef(key, Quest, [new(0, "p0", null, null)], [Line(0)], null, null, Fragments: fragments), world,
            inScriptCall: () => inScript, runFragment: (scene, _, _, _, _) =>
            {
                world.Calls.Add($"end {scene}");
                inScript = true;
                if (scene == Scene) runtime!.Stop(Other);
                inScript = false;
                return (true, "");
            });
        runtime.Start(Scene);
        runtime.Start(Other);
        inScript = true;
        runtime.Stop(Scene);
        Assert.False(runtime.SettleHeldEndings());
        Assert.DoesNotContain($"end {Scene}", world.Calls);
        inScript = false;

        Assert.True(runtime.SettleHeldEndings());

        Assert.Equal([$"end {Scene}", $"end {Other}"], world.Calls.Where(call => call.StartsWith("end ", System.StringComparison.Ordinal)).ToList());
    }

    [Fact]
    public void SettlingStopsAtItsPassLimitAndFinishesALongerChainOnTheNextCall()
    {
        var world = new World();
        var inScript = false;
        SceneRuntime? runtime = null;
        var chain = Enumerable.Range(0, 20).Select(i => $"0347{i:X2}:Test.esm").ToArray();
        var fragments = new SceneFragmentsDef("SF", [], null, new("SF", "End"), []);
        runtime = new SceneRuntime(
            key => new SceneDef(key, Quest, [new(0, "p0", null, null)], [Line(0)], null, null,
                Fragments: fragments),
            world,
            inScriptCall: () => inScript,
            runFragment: (scene, _, _, _, _) =>
            {
                world.Calls.Add($"end {scene}");
                var next = chain.ElementAtOrDefault(System.Array.IndexOf(chain, scene) + 1);
                if (next is null) return (true, "");
                inScript = true;
                runtime!.Stop(next);
                inScript = false;
                return (true, "");
            });
        foreach (var name in chain) runtime.Start(name);

        inScript = true;
        runtime.Stop(chain[0]);
        inScript = false;
        Assert.False(runtime.SettleHeldEndings());
        Assert.DoesNotContain($"end {chain[^1]}", world.Calls);

        Assert.True(runtime.SettleHeldEndings());
        var ends = world.Calls.Where(call => call.StartsWith("end ", System.StringComparison.Ordinal));
        Assert.Equal(chain.Select(scene => $"end {scene}").ToList(), ends.ToList());
    }

    [Theory]
    [InlineData(false, false, Quest, new[] { "stop-speech", "End", "stop-quest " + Quest })]
    [InlineData(false, true, Quest, new[] { "stop-speech", "End" })]
    [InlineData(true, true, Quest, new[] { "stop-speech", "End" })]
    [InlineData(true, false, Quest, new[] { "stop-speech" })]
    [InlineData(true, false, "000999:Test.esm", new[] { "stop-speech", "End", "stop-quest " + Quest })]
    public void ARestartOrRollbackSparesTheQuestFromAnOlderSceneEnding(bool held, bool restarts, string rolledBack, string[] calls)
    {
        var world = new World();
        var inScript = false;
        SceneRuntime? runtime = null;
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)], [Line(0)], null, null, Flags: 0x2, Fragments: new("SF", [], null, new("SF", "End"), []));
        runtime = new SceneRuntime(_ => def, world, inScriptCall: () => inScript, runFragment: (_, _, _, _, function) =>
        {
            world.Calls.Add(function);
            if (restarts) runtime!.QuestBegan(Quest);
            return (true, "");
        });
        runtime.Start(Scene);
        runtime.Tick(0.1);
        world.Calls.Clear();

        inScript = held;
        runtime.Stop(Scene);
        inScript = false;
        if (held && !restarts) runtime.QuestStopped(rolledBack, forLoad: false, rollingBack: true);
        runtime.Tick(0.1);

        Assert.Equal(calls, world.Calls);
    }

    [Theory]
    [InlineData(false, false, false, new[] { "stop-speech", "End" })]
    [InlineData(true, false, true, new string[0])]
    [InlineData(false, true, false, new[] { "stop-speech" })]
    public void AStoppedQuestRunsSceneEndingsOnlyOutsideALoadOrRollback(bool forLoad, bool rollingBack, bool playing, string[] calls)
    {
        var world = new World();
        var runtime = Scripted(world);
        runtime.Start(Scene);
        runtime.Tick(0.1);
        world.Calls.Clear();

        runtime.QuestStopped(Quest, forLoad, rollingBack);

        Assert.Equal(playing, runtime.IsPlaying(Scene));
        Assert.Equal(calls, world.Calls);
    }

    [Theory]
    [InlineData("GetStageDone", false)]
    [InlineData("GetGlobalValue", false)]
    public void AListThatCannotBeValuedKeepsItsEarlierResultAndIsReportedOnce(string name, bool plays)
    {
        var function = Radicle.Interop.ConditionFunctions.Id(name)!.Value;
        var world = new World { Verdicts = { [function] = CtdaVerdict.Unevaluable } };
        var log = new List<string>();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null, [Row(function)]), new(1, "p1", null, null, [Row(function)])], [Line(0), Line(1)], null, null);
        var runtime = Runtime(def, world, log);

        runtime.Start(Scene);
        Run(runtime);

        Assert.Equal(plays, world.Calls.Contains("speak T0"));
        Assert.Equal(plays, world.Calls.Contains("speak T1"));
        Assert.Single(log.Where(line => line.Contains("condition-unknown")));
    }

    [Theory]
    [InlineData(Quest, true)]
    [InlineData("027412:Test.esm", false)]
    public void ALineStartedSceneEndsAContenderOnlyWhenBothBelongToOneQuest(string nextQuest, bool ends)
    {
        const string Other = "03467F:Test.esm";
        var world = new World();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)], [Line(0)], null, 10, Flags: 0x2);
        var next = def with { Key = Other, Quest = nextQuest };
        var runtime = new SceneRuntime(key => key == Scene ? def : key == Other ? next : null, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        runtime.LineStartsScene(Other, null);
        runtime.Tick(0.1);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.IsPlaying(Other));
        Assert.Equal(ends, world.Calls.Contains("stage 10"));
        Assert.Equal(ends, world.Calls.Contains($"stop-quest {Quest}"));
    }
}
}
