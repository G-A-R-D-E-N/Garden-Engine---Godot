namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;
using Radicle.Interop;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Quest;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Vm;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Tests;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Conditions;
using System.IO;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Lists;
using System.Reflection;
using OpenCommonwealth.Generated;
using System.Buffers.Binary;
using OpenCommonwealth.Services.Dialogue;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using OpenCommonwealth.Services.Papyrus.Vmad;

public sealed class SceneRuntimeTests
{
    private const string Quest = "027411:Test.esm";
    private const string Scene = "03467E:Test.esm";

    private sealed class FakeWorld : ISceneWorld
    {
        public Dictionary<int, string> Actors { get; } = new() { [1] = "A1:Test.esm", [2] = "A2:Test.esm", [3] = "A3:Test.esm" };

        public Dictionary<string, SpeechResult> Lines { get; } = new();

        public List<string> Calls { get; } = new();

        public bool PackagesApply { get; set; } = true;

        public Action? OnStage { get; set; }

        public Action? OnSpeak { get; set; }

        public string? ResolveActor(string quest, int alias) => Actors.GetValueOrDefault(alias);

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak {topic} {actor}");
            OnSpeak?.Invoke();
            return Lines.GetValueOrDefault(topic) ?? new SpeechResult(SpeechStatus.Spoken, 1.0, "");
        }

        public SpeechResult SpeakSceneLine(string context, string topic, string? actor)
        {
            Calls.Add($"scene-line {topic} {actor}");
            return new SpeechResult(SpeechStatus.Spoken, 1.0, "");
        }

        public void StopSpeech(string context, string actor) => Calls.Add($"stop-speech {actor}");

        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            Calls.Add($"package {package} {actor}");
            return new PackageResult(PackagesApply, PackagesApply ? "" : "override absent");
        }

        public void EndPackage(string package, string? actor, object? invocation) => Calls.Add($"package-end {package} {actor}");

        public bool SetStage(string quest, int stage)
        {
            Calls.Add($"stage {quest} {stage}");
            OnStage?.Invoke();
            return true;
        }
    }

    private static SceneActionDef Say(string topic, int alias, int phase, bool ignore = false) =>
        new($"Dialogue#{topic}", SceneActionKind.Dialogue, alias, phase, phase, ignore, topic, 0);

    private static SceneDef Def(int phases, IReadOnlyList<SceneActionDef> actions, int? begin = null, int? end = 10, string? refusal = null, string? condition = null) =>
        new(Scene, Quest, Enumerable.Range(0, phases).Select(i => new ScenePhaseDef(i, "", null, null)).ToArray(), actions, begin, end, refusal, condition);

    private static SceneRuntime Runtime(SceneDef def, FakeWorld world) => new(key => key == Scene ? def : null, world);

    private static void Run(SceneRuntime runtime, double seconds, double step = 0.25)
    {
        for (var elapsed = 0.0; elapsed < seconds; elapsed += step) runtime.Tick(step);
    }

    [Fact]
    public void OnlyAPlayerAliasActionAsksForASceneLine()
    {
        var world = new FakeWorld();
        world.Actors[SceneRuntime.PlayerAliasId] = "Player";
        var tape = new SceneActionDef("Radio#T1", SceneActionKind.Radio, SceneRuntime.PlayerAliasId, 0, 0, false, "T1", 0);
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0), tape, Say("T2", SceneRuntime.PlayerAliasId, 0) }), world);
        runtime.Start(Scene);
        runtime.Tick(0);
        Assert.Contains("speak T0 A1:Test.esm", world.Calls);
        Assert.Contains("scene-line T1 Player", world.Calls);
        Assert.Contains("scene-line T2 Player", world.Calls);
        Assert.DoesNotContain(world.Calls, call => call.StartsWith("speak T1") || call.StartsWith("speak T2") || call.StartsWith("scene-line T0"));
    }

    [Fact]
    public void ATapeSceneWithASceneConditionStillPlaysButARefusedOrHostedOneDoesNot()
    {
        var plain = Def(1, Array.Empty<SceneActionDef>());
        Assert.True(Runtime(plain, new FakeWorld()).RunsAsTape(Scene));
        var conditioned = Runtime(Def(1, Array.Empty<SceneActionDef>(), condition: "scene conditions"), new FakeWorld());
        Assert.True(conditioned.RunsAsTape(Scene));
        Assert.False(conditioned.RunsItself(Scene));
        Assert.Equal(SceneStartOutcome.Started, conditioned.Start(Scene).Outcome);
        Assert.False(Runtime(Def(1, Array.Empty<SceneActionDef>(), refusal: "bad shape"), new FakeWorld()).RunsAsTape(Scene));
        Assert.False(Runtime(plain with { HostRefusal = "hosted" }, new FakeWorld()).RunsAsTape(Scene));
        Assert.False(Runtime(plain, new FakeWorld()).RunsAsTape("missing"));
    }

    [Fact]
    public void OnlyAScenePlayerLineOffTheRadioTakesTheInfoSpeaker()
    {
        var player = new FormKey("Test.esm", 7);
        var recorded = new FormKey("Test.esm", 0x900);
        Assert.Equal(recorded, DialogueRules.SpeakerOf(player, recorded, sceneLine: true, actorIsPlayer: true, onRadio: false));
        Assert.Equal(player, DialogueRules.SpeakerOf(player, null, sceneLine: true, actorIsPlayer: true, onRadio: false));
        Assert.Equal(player, DialogueRules.SpeakerOf(player, recorded, sceneLine: false, actorIsPlayer: true, onRadio: false));
        Assert.Equal(player, DialogueRules.SpeakerOf(player, recorded, sceneLine: true, actorIsPlayer: true, onRadio: true));
        Assert.Equal(player, DialogueRules.SpeakerOf(player, recorded, sceneLine: false, actorIsPlayer: true, onRadio: true));
        var npc = new FormKey("Test.esm", 0x901);
        Assert.Equal(npc, DialogueRules.SpeakerOf(npc, recorded, sceneLine: true, actorIsPlayer: false, onRadio: false));
    }

    [Fact]
    public void ATopicRecordedOnlyForOneOtherSpeakerNamesThatVoice()
    {
        FormKey spouse = new("Test.esm", 0x901), baby = new("Test.esm", 0x900), other = new("Test.esm", 0x902);
        Assert.Equal(baby, DialogueRules.VoiceOnlySpeaker(spouse, new FormKey?[] { baby }));
        Assert.Equal(baby, DialogueRules.VoiceOnlySpeaker(spouse, new FormKey?[] { baby, baby }));
        Assert.Null(DialogueRules.VoiceOnlySpeaker(spouse, new FormKey?[] { baby, other }));
        Assert.Null(DialogueRules.VoiceOnlySpeaker(spouse, new FormKey?[] { baby, null }));
        Assert.Null(DialogueRules.VoiceOnlySpeaker(spouse, new FormKey?[] { spouse }));
        Assert.Null(DialogueRules.VoiceOnlySpeaker(spouse, Array.Empty<FormKey?>()));
    }

    [Fact]
    public void DiagnosticsIncludeHostedRunsWithoutChangingSaveCapture()
    {
        var runtime = Runtime(Def(1, Array.Empty<SceneActionDef>()) with { HostRefusal = "hosted" }, new FakeWorld());
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        Assert.Empty(runtime.Capture());
        Assert.Equal(new SceneRunState(Scene, -1), Assert.Single(runtime.InspectRuns()));
        runtime.StopHosted(Scene);
        Assert.Empty(runtime.InspectRuns());
    }

    [Fact]
    public void HostedSceneRejectsNegativePhasesWithoutEnding()
    {
        var runtime = Runtime(Def(1, Array.Empty<SceneActionDef>()) with { HostRefusal = "hosted" }, new FakeWorld());
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        Assert.False(runtime.HostPhase(Scene, -1));
        Assert.False(runtime.HostPhase(Scene, int.MinValue));
        runtime.Tick(0);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.True(runtime.HostEnd(Scene));
        runtime.Tick(0);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void PhaseBlockIsReportedAgainForTheSameActionNameInTheNextPhase()
    {
        var first = new SpeechCompletion();
        var second = new SpeechCompletion();
        var world = new FakeWorld();
        world.Lines["T0"] = new SpeechResult(SpeechStatus.Spoken, 1, "", first);
        world.Lines["T1"] = new SpeechResult(SpeechStatus.Spoken, 1, "", second);
        var actions = new[] { Say("T0", 1, 0) with { Name = "same" }, Say("T1", 1, 1) with { Name = "same" } };
        var runtime = Runtime(Def(2, actions), world);
        runtime.Start(Scene);
        runtime.Tick(0);
        first.Complete();
        runtime.Tick(0);

        var blocks = runtime.Trace.Where(entry => entry.Kind == "phase-blocked").ToArray();
        Assert.Equal(new[] { 0, 1 }, blocks.Select(entry => entry.Phase));
        Assert.All(blocks, entry => Assert.Contains("same", entry.Detail));
    }

    [Fact]
    public void ALineThatRunsAcrossPhasesOnlyHoldsItsLastPhase()
    {
        var closing = new SpeechCompletion();
        var world = new FakeWorld();
        world.Lines["T0"] = new SpeechResult(SpeechStatus.Spoken, 1, "", closing);
        var line = Say("T0", 1, 0) with { EndPhase = 2 };
        var cut = new SceneActionDef("Timer#16", SceneActionKind.Timer, -1, 0, 0, false, null, 2.5);
        var hold = new SceneActionDef("Timer#17", SceneActionKind.Timer, -1, 1, 1, false, null, 4.5);
        var def = Def(3, new[] { line, cut, hold }, end: null) with
        {
            Phases = new ScenePhaseDef[] { new(0, "", null, null), new(1, "", null, 120), new(2, "", null, null) },
        };
        var runtime = Runtime(def, world);
        runtime.Start(Scene);

        Run(runtime, 8);

        Assert.Contains($"stage {Quest} 120", world.Calls);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.DoesNotContain(world.Calls, call => call.StartsWith("stop-speech", StringComparison.Ordinal));
        closing.Complete();
        runtime.Tick(0);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void ALineStillRunningWhenTheGameWasSavedSpeaksAgainAfterTheLoad()
    {
        var def = Def(2, new[] { Say("T0", 1, 0) with { EndPhase = 1 } });
        var before = new FakeWorld();
        before.Lines["T0"] = new SpeechResult(SpeechStatus.Spoken, 1, "", new SpeechCompletion());
        var runtime = Runtime(def, before);
        runtime.Start(Scene);
        runtime.Tick(0);
        var saved = Assert.Single(runtime.Capture());
        Assert.Equal(1, saved.Phase);

        var after = new FakeWorld();
        after.Lines["T0"] = new SpeechResult(SpeechStatus.Spoken, 1, "", new SpeechCompletion());
        var loaded = Runtime(def, after);
        loaded.Resume(saved);
        loaded.Tick(0);

        Assert.Contains("speak T0 A1:Test.esm", after.Calls);
        Assert.True(loaded.IsPlaying(Scene));
    }

    [Fact]
    public void SceneWaitsForPlaybackCompletionInsteadOfEstimatedDuration()
    {
        var completion = new SpeechCompletion();
        var world = new FakeWorld();
        world.Lines["T0"] = new SpeechResult(SpeechStatus.Spoken, 1, "", completion);
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }), world);
        runtime.Start(Scene);
        runtime.Tick(0);
        runtime.Tick(20);
        Assert.True(runtime.IsPlaying(Scene));
        completion.Complete();
        runtime.Tick(0);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void ResponseQueueWaitsForEveryPlaybackAndSkipAdvancesOnlyOne()
    {
        var queue = new SpeechQueue<int>();
        queue.Enqueue(1, 1);
        queue.Enqueue(2, 1);
        var played = new List<int>();
        Action? finish = null;
        bool Play(int item, Action done) { played.Add(item); finish = done; return true; }
        queue.Tick(0, Play);
        queue.Tick(20, Play);
        Assert.Equal(new[] { 1 }, played);
        finish!();
        queue.Tick(0, Play);
        Assert.Equal(new[] { 1, 2 }, played);
        Assert.False(queue.Completion.Completed);
        finish!();
        queue.Tick(0, Play);
        Assert.True(queue.Completion.Completed);
    }

    [Fact]
    public void BlockingActionIsReported()
    {
        var world = new FakeWorld();
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }), world);
        runtime.Start(Scene);
        runtime.Tick(0);
        Assert.Contains(runtime.Trace, e => e.Kind == "phase-blocked" && e.Detail.Contains("Dialogue#T0"));
    }

    [Fact]
    public void MissingAudioWithoutDurationStillWaitsBeforeAdvancing()
    {
        var world = new FakeWorld();
        world.Lines["T0"] = new SpeechResult(SpeechStatus.MissingAudio, 0, "missing");
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }), world);
        runtime.Start(Scene);
        runtime.Tick(0);
        runtime.Tick(1);
        Assert.True(runtime.IsPlaying(Scene));
        runtime.Tick(1);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void RadioPlaysThroughSpeechAndLinkedSceneStarts()
    {
        const string child = "03467F:Test.esm";
        var world = new FakeWorld();
        var parent = Def(1, new[] {
            new SceneActionDef("radio", SceneActionKind.Radio, 1, 0, 0, false, "T0", 0),
            new SceneActionDef("start", SceneActionKind.StartScene, -1, 0, 0, false, child, 0) });
        var runtime = new SceneRuntime(key => key == Scene ? parent : key == child ? new SceneDef(child, Quest, Array.Empty<ScenePhaseDef>(), Array.Empty<SceneActionDef>(), null, null) : null, world);
        runtime.Start(Scene);
        runtime.Tick(0);
        Assert.Contains("speak T0 A1:Test.esm", world.Calls);
        Assert.True(runtime.IsPlaying(child));
        runtime.Tick(1);
        Assert.True(runtime.ReportOf(child)!.Completed);
    }

    [Fact]
    public void ResponseQueueMovesOnWhenPlaybackNeverReportsFinished()
    {
        var queue = new SpeechQueue<int>();
        queue.Enqueue(1, 2);
        queue.Enqueue(2, 2);
        var played = new List<int>();
        bool Play(int item, Action done) { played.Add(item); return true; }
        queue.Tick(0, Play);
        queue.Tick(2 + SpeechQueue<int>.LostPlaybackSeconds - 1, Play);
        Assert.Equal(new[] { 1 }, played);
        queue.Tick(1, Play);
        Assert.Equal(new[] { 1, 2 }, played);
        queue.Tick(2 + SpeechQueue<int>.LostPlaybackSeconds, Play);
        Assert.True(queue.Completion.Completed);
    }

    [Fact]
    public void ResponseQueueUsesFallbackForMissingAudio()
    {
        var queue = new SpeechQueue<int>();
        queue.Enqueue(1, 2);
        queue.Tick(0, (_, _) => false);
        queue.Tick(1, (_, _) => false);
        Assert.False(queue.Completion.Completed);
        queue.Tick(1, (_, _) => false);
        Assert.True(queue.Completion.Completed);
    }

    [Fact]
    public void CancelClearsResponsesAndIgnoresLatePlaybackSignal()
    {
        var queue = new SpeechQueue<int>();
        queue.Enqueue(1, 1);
        queue.Enqueue(2, 1);
        Action? finish = null;
        var played = new List<int>();
        bool Play(int item, Action done) { played.Add(item); finish = done; return true; }
        queue.Tick(0, Play);
        queue.Cancel();
        finish!();
        queue.Tick(10, Play);
        Assert.True(queue.Completion.Completed);
        Assert.Equal(new[] { 1 }, played);
    }

    [Fact]
    public void StageCallbackStoppingAndRestartingSceneDoesNotAdvanceOrRemoveNewRun()
    {
        var world = new FakeWorld();
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }, begin: 10), world);
        runtime.Start(Scene);
        var oldReport = runtime.ReportOf(Scene)!;
        world.OnStage = () =>
        {
            world.OnStage = null;
            Assert.True(runtime.Stop(Scene));
            Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        };

        runtime.Tick(0);

        Assert.True(oldReport.Stopped);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.DoesNotContain(world.Calls, call => call.StartsWith("speak"));
        runtime.Tick(0);
        Assert.Contains("speak T0 A1:Test.esm", world.Calls);
    }

    [Fact]
    public void BeginFragmentStoppingScenePreventsActionsAndRunsTheEnding()
    {
        var world = new FakeWorld();
        var fragments = new SceneFragmentsDef("SF", Array.Empty<SceneFragmentProperty>(), new("SF", "Begin"), null, Array.Empty<ScenePhaseFragmentDef>());
        var def = Def(1, new[] { Say("T0", 1, 0) }) with { Fragments = fragments };
        SceneRuntime runtime = null!;
        runtime = new SceneRuntime(_ => def, world, runFragment: (_, _, _, _, _) =>
        {
            runtime.Stop(Scene);
            return (true, "");
        });
        runtime.Start(Scene);
        runtime.Tick(0);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.ReportOf(Scene)!.Stopped);
        Assert.Equal([$"stage {Quest} 10"], world.Calls);
    }

    [Fact]
    public void EndFragmentCanRestartSceneWithoutOldRunRemovingReplacement()
    {
        var world = new FakeWorld();
        var fragments = new SceneFragmentsDef("SF", Array.Empty<SceneFragmentProperty>(), null, new("SF", "End"), Array.Empty<ScenePhaseFragmentDef>());
        var def = Def(0, Array.Empty<SceneActionDef>(), end: null) with { Fragments = fragments };
        SceneRuntime runtime = null!;
        runtime = new SceneRuntime(_ => def, world, runFragment: (_, _, _, _, _) =>
        {
            Assert.False(runtime.Stop(Scene));
            Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
            return (true, "");
        });
        runtime.Start(Scene);
        var oldReport = runtime.ReportOf(Scene)!;

        runtime.Tick(0);

        Assert.False(oldReport.Stopped);
        Assert.True(oldReport.Completed);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.False(runtime.ReportOf(Scene)!.Stopped);
    }

    [Fact]
    public void StopDuringZeroDurationDialogueCancelsQueuedSpeech()
    {
        var world = new FakeWorld();
        world.Lines["T0"] = new SpeechResult(SpeechStatus.MissingAudio, 0, "");
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }), world);
        world.OnSpeak = () => Assert.True(runtime.Stop(Scene));
        runtime.Start(Scene);

        runtime.Tick(0);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.Contains("stop-speech A1:Test.esm", world.Calls);
    }

    [Fact]
    public void MultiplePackageActionStartsWithFirstPackageAndReportsNote()
    {
        var first = new Radicle.Interop.FormKey("Test.esm", 0x100);
        var second = new Radicle.Interop.FormKey("Test.esm", 0x101);
        var source = new Radicle.Interop.SceneAction((ushort)Radicle.Interop.SceneActionType.Package, null, 1, 7, 1u << 19, 0, 0, Array.Empty<Radicle.Interop.ScenePayload>())
        {
            Target = new Radicle.Interop.PackageActionTarget(false, new[] { first, second })
        };
        var refusals = new List<string>();
        var notes = new List<string>();
        var action = RadicleSceneSource.ReadAction(source, refusals, notes: notes);
        var world = new FakeWorld();
        var def = Def(1, new[] { action! }) with { Notes = string.Join("; ", notes) };
        var runtime = Runtime(def, world);

        Assert.Empty(refusals);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Assert.Contains("multiple packages", Assert.Single(runtime.Trace).Detail);
        runtime.Tick(0);
        Assert.Contains(world.Calls, call => call.Contains(first.ToString()));
    }

    [Fact]
    public void NotesDoNotPreventStartingAndAreReported()
    {
        var def = Def(1, Array.Empty<SceneActionDef>()) with { Notes = "multiple packages; only the first can run" };
        var runtime = Runtime(def, new FakeWorld());

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Assert.Contains("multiple packages", Assert.Single(runtime.Trace).Detail);
    }

    [Fact]
    public void RefusedQuestSceneDoesNotStopLaterScenes()
    {
        var log = new List<string>();
        var bad = Def(1, Array.Empty<SceneActionDef>(), refusal: "malformed VMAD");
        var good = bad with { Key = "other", Refusal = null };
        var runtime = new SceneRuntime(key => key == Scene ? bad : good, new FakeWorld(), log.Add, _ => new[] { Scene, "other" });

        Assert.Equal(1, runtime.StartQuestScenes(Quest));
        Assert.True(runtime.IsPlaying("other"));
        Assert.Contains(log, line => line.Contains("malformed VMAD"));
    }

    [Fact]
    public void TraceRetainsOnlyNewestEventsWhileLogReceivesAllEvents()
    {
        var world = new FakeWorld();
        var def = Def(1, Array.Empty<SceneActionDef>(), end: null);
        var logged = new List<string>();
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world, logged.Add);
        for (var i = 0; i < 600; i++)
        {
            runtime.Start(Scene);
            runtime.Stop(Scene);
        }

        Assert.Equal(1200, logged.Count);
        Assert.Equal(SceneRuntime.TraceCapacity, runtime.Trace.Count);
        Assert.Equal(1200L - SceneRuntime.TraceCapacity, runtime.TraceDropped);
        Assert.Equal(logged.Skip(logged.Count - SceneRuntime.TraceCapacity), runtime.Trace.Select(e => e.ToString()));
    }

    [Fact]
    public void TraceSinceStillFindsEventsAfterTheRingBufferDropsOlderOnes()
    {
        var world = new FakeWorld();
        var def = Def(1, Array.Empty<SceneActionDef>());
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);
        runtime.Start(Scene);
        var marker = runtime.Now;
        for (var i = 0; i < SceneRuntime.TraceCapacity + 40; i++)
        {
            runtime.Start(Scene);
            runtime.Stop(Scene);
        }

        Assert.True(runtime.TraceDropped > 0);
        Assert.Contains(runtime.TraceSince(marker), e => e.Kind == "start");
    }

    [Fact]
    public void PhasesRunInOrderAndTheEndStageIsSetOnceAfterTheLastLine()
    {
        var world = new FakeWorld();
        var runtime = Runtime(Def(3, new[] { Say("T0", 1, 0), Say("T1", 2, 1), Say("T2", 3, 2) }), world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Assert.Empty(world.Calls);
        runtime.Tick(0);
        Assert.Equal(new[] { "speak T0 A1:Test.esm" }, world.Calls);
        Run(runtime, 1.5);
        Assert.Equal(new[] { "speak T0 A1:Test.esm", "speak T1 A2:Test.esm" }, world.Calls);
        Assert.True(runtime.IsPlaying(Scene));
        Run(runtime, 3);

        Assert.Equal(new[] { "speak T0 A1:Test.esm", "speak T1 A2:Test.esm", "speak T2 A3:Test.esm", $"stage {Quest} 10" }, world.Calls);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.ReportOf(Scene)!.Completed);
        Assert.Equal(3, runtime.ReportOf(Scene)!.Spoken);
        Assert.Equal(new[] { 0, 1, 2 }, runtime.Trace.Where(e => e.Kind == "phase-start").Select(e => e.Phase));
    }

    [Fact]
    public void ParallelLinesInOnePhaseWaitForTheLongestAndAnIgnoredPackageDoesNotBlock()
    {
        var world = new FakeWorld();
        world.Lines["Short"] = new SpeechResult(SpeechStatus.Spoken, 0.5, "");
        world.Lines["Long"] = new SpeechResult(SpeechStatus.Spoken, 2.0, "");
        var package = new SceneActionDef("Package#P", SceneActionKind.Package, 3, 0, 1, true, "PKG:Test.esm", 0);
        var runtime = Runtime(Def(2, new[] { Say("Short", 1, 0), Say("Long", 2, 0), package, Say("Next", 1, 1) }), world);
        runtime.Start(Scene);

        Run(runtime, 1.5);
        Assert.DoesNotContain("speak Next A1:Test.esm", world.Calls);
        Run(runtime, 2.5);

        Assert.Contains("speak Next A1:Test.esm", world.Calls);
        Assert.Equal(new[] { "package PKG:Test.esm A3:Test.esm" }, world.Calls.Where(c => c.StartsWith("package ")));
        Assert.True(world.Calls.IndexOf("speak Next A1:Test.esm") < world.Calls.IndexOf("package-end PKG:Test.esm A3:Test.esm"));
        Assert.Equal(1, runtime.ReportOf(Scene)!.PackagesApplied);
    }

    [Fact]
    public void AWalkSpanningPhasesKeepsRunningUntilItsLastPhaseEnds()
    {
        var world = new FakeWorld();
        var walk = new SceneActionDef("Package#Escort", SceneActionKind.Package, 3, 0, 1, false, "PKG:Test.esm", 0);
        var runtime = Runtime(Def(3, new[] { Say("First", 1, 0), walk, Say("Second", 1, 1), Say("Third", 1, 2) }), world);
        runtime.Start(Scene);

        Run(runtime, 5.0);

        var end = world.Calls.IndexOf("package-end PKG:Test.esm A3:Test.esm");
        Assert.True(world.Calls.IndexOf("speak Second A1:Test.esm") < end);
        Assert.True(end < world.Calls.IndexOf("speak Third A1:Test.esm"));
    }

    [Fact]
    public void AnIgnoreForCompletionLineDoesNotHoldItsPhase()
    {
        var world = new FakeWorld();
        world.Lines["Bark"] = new SpeechResult(SpeechStatus.Spoken, 30.0, "");
        world.Lines["Main"] = new SpeechResult(SpeechStatus.Spoken, 1.0, "");
        var runtime = Runtime(Def(2, new[] { Say("Bark", 1, 0, ignore: true), Say("Main", 2, 0), Say("Next", 3, 1) }), world);
        runtime.Start(Scene);

        Run(runtime, 2.0);

        Assert.Contains("speak Next A3:Test.esm", world.Calls);
    }

    [Fact]
    public void AMissingAudioLineStillHoldsItsPhaseForTheResponsesThatPlay()
    {
        var world = new FakeWorld();
        world.Lines["Partial"] = new SpeechResult(SpeechStatus.MissingAudio, 3.0, "one response has no voice file");
        var runtime = Runtime(Def(2, new[] { Say("Partial", 1, 0), Say("Next", 2, 1) }), world);
        runtime.Start(Scene);

        Run(runtime, 2.0);
        Assert.DoesNotContain("speak Next A2:Test.esm", world.Calls);
        Run(runtime, 2.0);

        Assert.Contains("speak Next A2:Test.esm", world.Calls);
        Assert.Equal(1, runtime.ReportOf(Scene)!.MissingAudio);
        Assert.Equal(1, runtime.ReportOf(Scene)!.Spoken);
    }

    [Fact]
    public void EmptyMissingAndAbsentLinesAdvanceButAreNeverCountedAsSpoken()
    {
        var world = new FakeWorld();
        world.Lines["Empty"] = new SpeechResult(SpeechStatus.NoLine, 0, "no INFO");
        world.Lines["Mute"] = new SpeechResult(SpeechStatus.MissingAudio, 0, "no voice file");
        world.Actors.Remove(3);
        var runtime = Runtime(Def(1, new[] { Say("Empty", 1, 0), Say("Mute", 2, 0), Say("Gone", 3, 0) }), world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(2);

        var report = runtime.ReportOf(Scene)!;
        Assert.True(report.Completed);
        Assert.Equal((0, 1, 1, 1), (report.Spoken, report.NoLine, report.MissingAudio, report.ActorAbsent));
        Assert.DoesNotContain(world.Calls, c => c.Contains("Gone"));
    }

    [Fact]
    public void PlayerAliasMinusTwoResolvesAndSpeaksPlayerDialogueActions()
    {
        var world = new FakeWorld();
        world.Actors[SceneRuntime.PlayerAliasId] = SceneRuntime.PlayerRefKey;
        var runtime = Runtime(Def(1, new[] { Say("MirrorPlayerLine", SceneRuntime.PlayerAliasId, 0) }), world);
        runtime.Start(Scene);

        Run(runtime, 3.0);

        var report = runtime.ReportOf(Scene)!;
        Assert.True(report.Completed);
        Assert.Equal(1, report.Spoken);
        Assert.Equal(0, report.ActorAbsent);
        Assert.Contains($"scene-line MirrorPlayerLine {SceneRuntime.PlayerRefKey}", world.Calls);
    }

    [Fact]
    public void StartWhilePlayingIsANoOpAndAFinishedSceneCanStartAgain()
    {
        var world = new FakeWorld();
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }), world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Assert.Equal(SceneStartOutcome.AlreadyPlaying, runtime.Start(Scene).Outcome);
        Run(runtime, 3);
        Assert.Single(world.Calls, c => c.StartsWith("speak"));
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Run(runtime, 3);
        Assert.Equal(2, world.Calls.Count(c => c.StartsWith("speak")));
    }

    [Fact]
    public void StopCancelsSpeechAndPackagesAndSetsTheEndStage()
    {
        var world = new FakeWorld();
        var package = new SceneActionDef("Package#P", SceneActionKind.Package, 3, 0, 1, true, "PKG:Test.esm", 0);
        var runtime = Runtime(Def(2, new[] { Say("T0", 1, 0), package, Say("T1", 2, 1) }), world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        Assert.True(runtime.Stop(Scene));
        runtime.Tick(5);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.Contains("stop-speech A1:Test.esm", world.Calls);
        Assert.Contains("package-end PKG:Test.esm A3:Test.esm", world.Calls);
        Assert.Contains($"stage {Quest} 10", world.Calls);
        Assert.DoesNotContain("speak T1 A2:Test.esm", world.Calls);
        Assert.True(runtime.ReportOf(Scene)!.Stopped);
        Assert.False(runtime.Stop(Scene));
    }

    [Fact]
    public void UnsupportedShapesRefuseAtStartAndNameTheSceneAndAction()
    {
        var world = new FakeWorld();
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }, refusal: "action Player Dialogue#4 is a Player Dialogue action, which Garden does not run"), world);

        var result = runtime.Start(Scene);

        Assert.Equal(SceneStartOutcome.Refused, result.Outcome);
        Assert.Contains(Scene, result.Detail);
        Assert.Contains("Player Dialogue#4", result.Detail);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.Equal(SceneStartOutcome.Unknown, runtime.Start("000001:Test.esm").Outcome);
    }

    [Fact]
    public void ConditionsDefaultGracefullyOnStartAndForceStart()
    {
        var runtime = Runtime(Def(1, new[] { Say("T0", 1, 0) }, condition: "the scene has 2 start condition(s)"), new FakeWorld());

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        Assert.DoesNotContain(runtime.Trace, e => e.Kind == "start" && e.Detail.Contains("conditions defaulted"));
        runtime.Stop(Scene);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene, force: true).Outcome);
    }

    [Fact]
    public void BeginAndPhaseStagesFireInOrder()
    {
        var world = new FakeWorld();
        var def = Def(2, new[] { Say("T0", 1, 0) }, begin: 5) with
        {
            Phases = new[] { new ScenePhaseDef(0, "", 20, 21), new ScenePhaseDef(1, "", null, 22) },
        };
        var runtime = Runtime(def, world);
        runtime.Start(Scene);

        Run(runtime, 3);

        Assert.Equal(new[] { $"stage {Quest} 5", $"stage {Quest} 20", "speak T0 A1:Test.esm", $"stage {Quest} 21", $"stage {Quest} 22", $"stage {Quest} 10" }, world.Calls);
    }

    [Fact]
    public void AliasResolverFillsLazilyAndForceRefToAndClearOverrideIt()
    {
        var live = new Dictionary<string, string> { ["BASE:Test.esm"] = "REF1:Test.esm" };
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "BASE:Test.esm"), new AliasFillDef(quest, 2, true, "REF2:Test.esm") },
            fill => live.GetValueOrDefault(fill.Target));

        Assert.Equal("REF1:Test.esm", resolver.Resolve(Quest, 1));
        Assert.Null(resolver.Resolve(Quest, 2));
        Assert.Null(resolver.Resolve(Quest, 9));
        live["REF2:Test.esm"] = "REF2:Test.esm";
        Assert.Equal("REF2:Test.esm", resolver.Resolve(Quest, 2));
        resolver.ForceRefTo(Quest, 1, "OTHER:Test.esm");
        Assert.Equal("OTHER:Test.esm", resolver.Resolve(Quest, 1));
        resolver.Clear(Quest, 1);
        Assert.Null(resolver.Resolve(Quest, 1));
    }
}

[Trait("Category", "RealData")]
public sealed class SceneRealDataTests
{
    private const string Scene = "03467E:Fallout4.esm";
    private const string Quest = "027411:Fallout4.esm";

    [RealDataFact]
    public void TheGoodneighborStartSceneDecodesIntoTwelvePhasesWithTheQuestEndStage()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });

        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Scene)!;

        Assert.NotNull(def);
        Assert.Equal(Quest, def.Quest);
        Assert.Equal(12, def.Phases.Count);
        Assert.Null(def.Refusal);
        Assert.Null(def.ConditionRefusal);
        Assert.Null(def.BeginStage);
        Assert.Equal(10, def.EndStage);
        Assert.Equal(15, def.Actions.Count(a => a.Kind == SceneActionKind.Dialogue));
        Assert.Equal(4, def.Actions.Count(a => a.Kind == SceneActionKind.Package && a.IgnoreForCompletion));
        Assert.Equal(new[] { 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 7, 8, 9, 10, 11 }, def.Actions.Where(a => a.Kind == SceneActionKind.Dialogue).Select(a => a.StartPhase).OrderBy(p => p));
        Assert.All(def.Actions.Where(a => a.Kind == SceneActionKind.Dialogue), a => Assert.Matches(@"^[0-9A-F]{6}:Fallout4\.esm$", a.Target!));
        Assert.Contains(def.Actions, a => a.Target == "034671:Fallout4.esm" && a.StartPhase == 0);
        Assert.Contains(def.Actions, a => a.Target == "034666:Fallout4.esm" && a.StartPhase == 11);
        Assert.Equal(new[] { 1, 2, 3 }, def.Actions.Select(a => a.Alias).Distinct().OrderBy(a => a));
    }

    [RealDataFact]
    public void TheThreeSceneActorsAreUniqueActorAliasesOfTheQuest()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });

        var fills = RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(env), Quest);

        Assert.Contains(fills, f => f.AliasId == 1 && !f.Specific);
        Assert.Contains(fills, f => f.AliasId == 2 && !f.Specific);
        Assert.Contains(fills, f => f.AliasId == 3 && !f.Specific);
    }

    [RealDataFact]
    public void ThreeSceneTopicsHaveNoInfoAndTheRestHaveOne()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Scene)!;

        var counts = def.Actions.Where(a => a.Kind == SceneActionKind.Dialogue).ToDictionary(a => a.Target!, a =>
        {
            RadicleSceneSource.TryParseKey(a.Target!, out var key);
            return env.TopicChildren(env.Winner(key)!.Value).Count;
        });

        Assert.Equal(new[] { "01B29B:Fallout4.esm", "01B29C:Fallout4.esm", "065E70:Fallout4.esm" }, counts.Where(c => c.Value == 0).Select(c => c.Key).OrderBy(k => k));
        Assert.All(counts.Where(c => c.Value != 0), c => Assert.Equal(1, c.Value));
    }

    [RealDataFact]
    public void TheMacCreadyMeetSceneIsHostedByTheDialogueMenuAndNotRefusedForItsPlayerDialogue()
    {
        const string Meet = "066DC3:Fallout4.esm";
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });

        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Meet)!;
        var runtime = new SceneRuntime(key => key == Meet ? def : null, new NoWorld());

        Assert.Null(def.Refusal);
        Assert.Equal(5, def.Actions.Count(a => a.Kind == SceneActionKind.PlayerDialogue));
        Assert.Contains("player dialogue action", def.HostRefusal);
        Assert.Contains("package action package#20 spans phases", def.HostRefusal);
        Assert.True(def.PhaseConditionsOnly);
        Assert.False(runtime.RunsItself(Meet));
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Meet).Outcome);
    }

    private sealed class NoWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;

        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");

        public void StopSpeech(string context, string actor)
        {
        }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "");

        public void EndPackage(string package, string? actor, object? invocation)
        {
        }

        public bool SetStage(string quest, int stage) => true;
    }
}

public sealed class SceneSaveLoadTests
{
    internal const string Quest = "027411:Test.esm";
    internal const string SceneKey = "03467E:Test.esm";

    internal sealed class World : ISceneWorld
    {
        private readonly QuestStateMachine _machine;

        public World(QuestStateMachine machine) => _machine = machine;

        public Dictionary<int, string> Actors { get; } = new() { [1] = "A1:Test.esm", [2] = "A2:Test.esm", [3] = "A3:Test.esm" };

        public List<string> Spoken { get; } = new();

        public List<string> Packages { get; } = new();

        public List<int> Stages { get; } = new();

        public PackageOverrideBook<string> Overrides { get; } = new();

        public string? ResolveActor(string quest, int alias) => Actors.GetValueOrDefault(alias);

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Spoken.Add(topic);
            return new SpeechResult(SpeechStatus.Spoken, 1.0, "");
        }

        public void StopSpeech(string context, string actor) { }

        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            Packages.Add(package);
            var invocation = actor is null ? null : Overrides.Begin(actor, package, package);
            return new PackageResult(invocation is not null, "", invocation);
        }

        public void EndPackage(string package, string? actor, object? invocation)
        {
            if (invocation is PackageOverrideBook<string>.Invocation token) Overrides.End(token);
        }

        public bool SetStage(string quest, int stage)
        {
            Stages.Add(stage);
            return _machine.Apply(quest, QuestNative.SetStage, stage);
        }
    }

    internal static SceneDef Def() => new(SceneKey, Quest,
        new[] { new ScenePhaseDef(0, "p0", null, null), new ScenePhaseDef(1, "p1", 6, null), new ScenePhaseDef(2, "p2", null, 7), new ScenePhaseDef(3, "p3", null, null) },
        new[]
        {
            new SceneActionDef("Say0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
            new SceneActionDef("Say1", SceneActionKind.Dialogue, 2, 1, 1, false, "T1", 0),
            new SceneActionDef("Say2", SceneActionKind.Dialogue, 3, 2, 2, false, "T2", 0),
            new SceneActionDef("Say3", SceneActionKind.Dialogue, 1, 3, 3, false, "T3", 0),
            new SceneActionDef("Walk", SceneActionKind.Package, 2, 0, 2, true, "Pkg", 0),
        }, null, 10);

    internal sealed class Game
    {
        public Game(SceneDef? def = null)
        {
            Machine = new QuestStateMachine(TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY")));
            Machine.BindFragments(Quest, new[] { new QuestStartupFragment(5, 0, "QF_Start", "Fragment_Stage_0005"), new QuestStartupFragment(10, 0, "QF_Start", "Fragment_Stage_0010") });
            Machine.Apply(Quest, QuestNative.Start);
            World = new World(Machine);
            Aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
            var scene = def ?? Def();
            Scenes = new SceneRuntime(key => key == scene.Key ? scene : null, World);
        }

        public QuestStateMachine Machine { get; }

        public World World { get; }

        public QuestAliasResolver Aliases { get; }

        public SceneRuntime Scenes { get; }

        public SceneResumeQueue Resumes { get; } = new();

        public void Run(double seconds, double step = 0.25)
        {
            for (var elapsed = 0.0; elapsed < seconds; elapsed += step)
            {
                Resumes.Tick(step, Scenes);
                Scenes.Tick(step);
            }
        }

        public IReadOnlyDictionary<string, byte[]> Save()
        {
            var sections = QuestStateSave.Sections(Machine).ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var (name, payload) in SceneStateSave.Sections(Scenes.Capture().Concat(Resumes.States), Aliases)) sections[name] = payload;
            return sections;
        }

        public void Load(IReadOnlyDictionary<string, byte[]> sections)
        {
            var stages = QuestStateSave.Read(sections);
            var scenes = SceneStateSave.Read(sections);
            Machine.Restore(stages);
            World.Overrides.Clear();
            SceneStateSave.Restore(scenes, Scenes, Aliases, Resumes);
        }
    }

    [Fact]
    public void StoppingOlderScenePreservesNewerSamePackageInvocation()
    {
        var machine = new QuestStateMachine(TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY")));
        var world = new World(machine);
        var first = Def() with { Key = "first" };
        var second = first with { Key = "second" };
        var runtime = new SceneRuntime(key => key == first.Key ? first : key == second.Key ? second : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(first.Key).Outcome);
        runtime.Tick(0);
        var older = world.Overrides.InvocationOf("A2:Test.esm");
        Assert.NotNull(older);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(second.Key).Outcome);
        runtime.Tick(0);
        var newer = world.Overrides.InvocationOf("A2:Test.esm");
        Assert.NotNull(newer);
        Assert.NotSame(older, newer);
        Assert.Equal(2, world.Overrides.Count);

        Assert.True(runtime.Stop(first.Key));
        Assert.Same(newer, world.Overrides.InvocationOf("A2:Test.esm"));
        Assert.Equal(1, world.Overrides.Count);
        Assert.True(runtime.Stop(second.Key));
        Assert.Null(world.Overrides.InvocationOf("A2:Test.esm"));
        Assert.Equal(0, world.Overrides.Count);
    }

    private static Game ThroughPhaseOne()
    {
        var game = new Game();
        game.Machine.Apply(Quest, QuestNative.SetStage, 5);
        Assert.Equal(SceneStartOutcome.Started, game.Scenes.Start(SceneKey).Outcome);
        game.Run(1.5);
        Assert.Equal(new[] { new SceneRunState(SceneKey, 1) }, game.Scenes.Capture());
        return game;
    }

    [Fact]
    public void SaveMidSceneThenLoadResumesTheSavedPhaseAndSetsTheEndStageOnce()
    {
        var before = ThroughPhaseOne();
        var save = before.Save();
        Assert.Contains(SceneStateSave.SectionName, save.Keys);
        Assert.Equal(new[] { 6 }, before.World.Stages);

        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(save));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var after = new Game();
        after.Load(read.Sections);
        after.Run(8);

        Assert.Equal(new[] { "T1", "T2", "T3" }, after.World.Spoken);
        Assert.Equal(new[] { 7, 10 }, after.World.Stages);
        Assert.Equal(new[] { "Pkg" }, after.World.Packages);
        Assert.False(after.Scenes.IsPlaying(SceneKey));
        Assert.True(after.Scenes.ReportOf(SceneKey)!.Completed);
        Assert.Equal(10, after.Machine.StageOf(Quest));
    }

    [Fact]
    public void AResumedPhaseDoesNotSetItsStartStageAgainSoTheStageNeverMovesBackwards()
    {
        var before = ThroughPhaseOne();
        before.Machine.Apply(Quest, QuestNative.SetStage, 8);

        var after = new Game();
        after.Load(before.Save());
        after.Run(0.5);

        Assert.Equal(8, after.Machine.StageOf(Quest));
        Assert.DoesNotContain(6, after.World.Stages);
    }

    [Fact]
    public void ASceneThatCompletedBeforeTheSaveIsNotResumedOrRestartedByTheLoad()
    {
        var before = new Game();
        before.Machine.Apply(Quest, QuestNative.SetStage, 5);
        before.Scenes.Start(SceneKey);
        before.Run(10);
        Assert.True(before.Scenes.ReportOf(SceneKey)!.Completed);
        before.Machine.TakeQueuedFragments();
        var save = before.Save();
        Assert.False(SceneStateSave.Read(save).Runs.Any());

        var after = new Game();
        after.Load(save);
        after.Run(40);

        Assert.Empty(after.World.Spoken);
        Assert.Empty(after.World.Stages);
        Assert.False(after.Scenes.IsPlaying(SceneKey));
        Assert.Null(after.Scenes.ReportOf(SceneKey));
        Assert.Equal(0, after.Machine.QueuedFragments);
        Assert.True(after.Machine.StageDone(Quest, 10));
        Assert.True(after.Machine.Apply(Quest, QuestNative.SetStage, 5));
        Assert.Equal(0, after.Machine.QueuedFragments);
    }

    [Fact]
    public void LoadingTheSameSaveTwiceLeavesOneRunAndOneEndStage()
    {
        var save = ThroughPhaseOne().Save();
        var game = new Game();

        game.Load(save);
        game.Run(0.5);
        game.Load(save);
        game.Run(8);

        Assert.Equal(1, game.World.Stages.Count(stage => stage == 10));
        Assert.Equal(new[] { "T1", "T1", "T2", "T3" }, game.World.Spoken);
    }

    [Fact]
    public void LoadingASaveWithNoSceneStateStopsTheLiveSceneAndDropsItsAliasesWithoutSettingAStage()
    {
        var empty = new Game().Save();
        var game = ThroughPhaseOne();
        game.Aliases.ForceRefTo(Quest, 1, "F1:Test.esm");

        game.Load(empty);
        game.Run(8);

        Assert.False(game.Scenes.IsPlaying(SceneKey));
        Assert.Null(game.Scenes.ReportOf(SceneKey));
        Assert.Empty(game.Aliases.Capture());
        Assert.Equal(0, game.Resumes.Pending);
        Assert.DoesNotContain(10, game.World.Stages);
    }

    [Fact]
    public void ForcedAliasesAndForcedClearsSurviveALoadIntoAFreshProcess()
    {
        var before = new Game();
        before.Aliases.ForceRefTo(Quest, 1, "F1:Test.esm");
        before.Aliases.Clear(Quest, 2);
        before.Aliases.ForceRefTo("000800:Other.esp", 4, "F2:Test.esm");

        var after = new Game();
        after.Aliases.ForceRefTo(Quest, 9, "STALE:Test.esm");
        after.Load(before.Save());

        Assert.Equal("F1:Test.esm", after.Aliases.Resolve(Quest, 1));
        Assert.Null(after.Aliases.Resolve(Quest, 2));
        Assert.Equal("F2:Test.esm", after.Aliases.Resolve("000800:Other.esp", 4));
        Assert.Null(after.Aliases.Resolve(Quest, 9));
        Assert.Equal(3, after.Aliases.Capture().Count);
    }

    [Fact]
    public void AFragmentQueuedAtTheSaveRunsOnceAfterTheLoadAndNeverQueuesAgain()
    {
        var before = new Game();
        Assert.True(before.Machine.Apply(Quest, QuestNative.SetStage, 5));
        Assert.Equal(1, before.Machine.QueuedFragments);
        var save = before.Save();

        var after = new Game();
        after.Load(save);

        var queued = Assert.Single(after.Machine.TakeQueuedFragments());
        Assert.Equal((Quest, 5, "Fragment_Stage_0005"), (queued.Quest, queued.Stage, queued.Function));
        Assert.True(after.Machine.Apply(Quest, QuestNative.SetStage, 5));
        Assert.Equal(0, after.Machine.QueuedFragments);
    }

    [Fact]
    public void AFragmentAlreadyRunAtTheSaveIsNotQueuedByTheLoad()
    {
        var before = new Game();
        before.Machine.Apply(Quest, QuestNative.SetStage, 5);
        before.Machine.TakeQueuedFragments();
        var save = before.Save();

        var after = new Game();
        after.Load(save);

        Assert.Equal(0, after.Machine.QueuedFragments);
        Assert.DoesNotContain("queued", Encoding.UTF8.GetString(save[QuestStateSave.SectionName]));
    }

    [Fact]
    public void LeavingTheCellAndReturningResumesTheParkedSceneOnceItsActorsAreBack()
    {
        var game = ThroughPhaseOne();
        var parked = game.Scenes.Capture();
        Assert.True(game.Scenes.Suspend(SceneKey));
        game.World.Actors.Clear();
        var spokenBefore = game.World.Spoken.Count;

        game.Resumes.Enqueue(parked);
        game.Run(10);
        Assert.Equal(1, game.Resumes.Pending);
        Assert.Equal(spokenBefore, game.World.Spoken.Count);
        Assert.DoesNotContain(10, game.World.Stages);

        game.World.Actors[1] = "A1:Test.esm";
        game.World.Actors[2] = "A2:Test.esm";
        game.World.Actors[3] = "A3:Test.esm";
        game.Run(8);

        Assert.Equal(0, game.Resumes.Pending);
        Assert.Equal(new[] { "T0", "T1", "T1", "T2", "T3" }, game.World.Spoken);
        Assert.Equal(1, game.World.Stages.Count(stage => stage == 10));
        Assert.Equal(1, game.World.Stages.Count(stage => stage == 6));
    }

    [Fact]
    public void AParkedSceneWhoseActorsNeverReturnResumesAfterTheWaitSoItsEndStageIsNotLostForever()
    {
        var game = ThroughPhaseOne();
        var parked = game.Scenes.Capture();
        game.Scenes.Suspend(SceneKey);
        game.World.Actors.Clear();
        game.Resumes.Enqueue(parked);

        game.Run(SceneResumeQueue.MaxWaitSeconds - 1);
        Assert.Equal(1, game.Resumes.Pending);
        game.Run(10);

        Assert.Equal(0, game.Resumes.Pending);
        Assert.Equal(1, game.World.Stages.Count(stage => stage == 10));
        Assert.True(game.Scenes.ReportOf(SceneKey)!.EndStageSet);
    }

    [Fact]
    public void ASceneLeftRunningWhileItsActorsAreGoneFinishesWithNoLineSpoken()
    {
        var game = ThroughPhaseOne();
        game.World.Actors.Clear();
        var spoken = game.World.Spoken.Count;

        game.Run(5);

        Assert.Equal(spoken, game.World.Spoken.Count);
        Assert.Equal(1, game.World.Stages.Count(stage => stage == 10));
    }

    [Fact]
    public void ASavedRunQueuedButNotBegunStartsFromItsBeginningAfterTheLoad()
    {
        var before = new Game();
        before.Scenes.Start(SceneKey);
        var save = before.Save();
        Assert.Equal(new[] { new SceneRunState(SceneKey, -1) }, SceneStateSave.Read(save).Runs);

        var after = new Game();
        after.Load(save);
        after.Run(8);

        Assert.Equal(new[] { "T0", "T1", "T2", "T3" }, after.World.Spoken);
        Assert.Equal(1, after.World.Stages.Count(stage => stage == 10));
    }

    [Fact]
    public void ASavedSceneUnknownOrOutOfRangeInThisPluginSetIsRefusedByNameAndNotRun()
    {
        var game = new Game();
        game.Resumes.Enqueue(new[] { new SceneRunState("000111:Gone.esm", 2), new SceneRunState(SceneKey, 99) });

        game.Run(1);

        Assert.Equal(0, game.Resumes.Pending);
        Assert.False(game.Scenes.IsPlaying(SceneKey));
        Assert.Equal(2, game.Resumes.Refusals.Count);
        Assert.Contains("not a known scene", game.Resumes.Refusals[0]);
        Assert.Contains("no phase 99", game.Resumes.Refusals[1]);
        Assert.Equal(new[] { new SceneRunState("000111:Gone.esm", 2), new SceneRunState(SceneKey, 99) }, SceneStateSave.Read(game.Save()).Runs);
    }

    [Fact]
    public void ASavePutsASceneStillWaitingToResumeBackIntoTheSave()
    {
        var game = new Game();
        game.Resumes.Enqueue(new[] { new SceneRunState(SceneKey, 2) });

        Assert.Equal(new[] { new SceneRunState(SceneKey, 2) }, SceneStateSave.Read(game.Save()).Runs);
    }

    [Fact]
    public void ALoadDropsARunStillWaitingToResumeFromAnEarlierLoad()
    {
        var game = new Game();
        game.Resumes.Enqueue(new[] { new SceneRunState(SceneKey, 2) });

        game.Load(new Game().Save());
        game.Run(40);

        Assert.Equal(0, game.Resumes.Pending);
        Assert.False(game.Scenes.IsPlaying(SceneKey));
        Assert.Empty(game.World.Spoken);
    }

    [Fact]
    public void TheSceneStateSectionRoundTripsAndRefusesMalformedInput()
    {
        var snapshot = new SceneStateSnapshot(new[] { new SceneRunState("000222:Test.esm", 1, true), new SceneRunState(SceneKey, 3) }, new[] { new ForcedAlias(Quest, 1, "F1:Test.esm"), new ForcedAlias(Quest, 2, null) });

        var read = SceneStateSave.Deserialize(SceneStateSave.Serialize(snapshot));

        Assert.Equal(snapshot.Runs, read.Runs);
        Assert.Equal(snapshot.Aliases, read.Aliases);
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize("{}"));
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize("{\"version\":2,\"runs\":[],\"aliases\":[]}"));
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize("{\"version\":1,\"runs\":[{\"scene\":\"A\",\"phase\":-2}],\"aliases\":[]}"));
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize("{\"version\":1,\"runs\":[{\"scene\":\"A\",\"phase\":1},{\"scene\":\"A\",\"phase\":2}],\"aliases\":[]}"));
        Assert.Throws<FormatException>(() => SceneStateSave.Deserialize("{\"version\":1,\"runs\":[],\"aliases\":[{\"quest\":\"Q\",\"alias\":1},{\"quest\":\"Q\",\"alias\":1}]}"));
    }

    [Fact]
    public void AQueuedFragmentForAStageThatIsNotDoneRefusesTheQuestSection()
    {
        var bad = new QuestStateSnapshot(
            new[] { new QuestStateEntry(Quest, QuestState.Running, 5, new[] { 5 }) },
            new[] { new QueuedFragment(Quest, 9, 0, "QF_Start", "Fragment_Stage_0009") });

        Assert.Throws<FormatException>(() => QuestStateSave.Deserialize(QuestStateSave.Serialize(bad)));
    }

    [Fact]
    public void ASceneWithAPackageActionSpanningTheSavedPhaseAppliesThatPackageAgain()
    {
        var game = new Game();
        game.Resumes.Enqueue(new[] { new SceneRunState(SceneKey, 2) });

        game.Run(0.5);

        Assert.Equal(new[] { "Pkg" }, game.World.Packages);
        Assert.Equal(new[] { "T2" }, game.World.Spoken);
    }
}

[Trait("Category", "RealData")]
public sealed class SceneSaveLoadRealTests
{
    private const string Scene = "03467E:Fallout4.esm";
    private const string Quest = "027411:Fallout4.esm";

    [RealDataFact]
    public void TheGoodneighborStartSceneSavedMidwayResumesItsPhaseAndSetsQuestStageTenOnce()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Scene)!;
        Assert.Equal(Quest, def.Quest);
        var before = new SceneSaveLoadTests.Game(def);
        before.Machine.Apply(Quest, OpenCommonwealth.Services.Papyrus.Quest.QuestNative.SetStage, 5);
        Assert.Equal(SceneStartOutcome.Started, before.Scenes.Start(Scene).Outcome);
        for (var i = 0; i < 400 && before.Scenes.Capture().FirstOrDefault()?.Phase < 5; i++) before.Run(0.25);
        var saved = Assert.Single(before.Scenes.Capture());
        Assert.Equal(5, saved.Phase);
        Assert.DoesNotContain(10, before.World.Stages);
        var spokenBefore = before.World.Spoken.Count;
        var save = before.Save();

        var after = new SceneSaveLoadTests.Game(def);
        after.Load(save);
        after.Run(120);

        Assert.False(after.Scenes.IsPlaying(Scene));
        Assert.True(after.Scenes.ReportOf(Scene)!.Completed);
        Assert.Equal(1, after.World.Stages.Count(stage => stage == 10));
        var startPhaseLines = def.Actions.Count(a => a.Kind == SceneActionKind.Dialogue && a.StartPhase == 5);
        var laterLines = def.Actions.Count(a => a.Kind == SceneActionKind.Dialogue && a.StartPhase > 5);
        Assert.Equal(startPhaseLines + laterLines, after.World.Spoken.Count);
        Assert.True(spokenBefore > 0);
        Assert.Equal(4, def.Actions.Count(a => a.Kind == SceneActionKind.Package && a.IgnoreForCompletion));
        Assert.Equal(def.Actions.Count(a => a.Kind == SceneActionKind.Package && a.StartPhase <= 5 && a.EndPhase >= 5), after.World.Packages.Count);
    }

    [RealDataFact]
    public void TheCompletedGoodneighborStartSceneIsNotReplayedByALoad()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Scene)!;
        var before = new SceneSaveLoadTests.Game(def);
        before.Scenes.Start(Scene);
        before.Run(200);
        Assert.True(before.Scenes.ReportOf(Scene)!.Completed);

        var after = new SceneSaveLoadTests.Game(def);
        after.Load(before.Save());
        after.Run(200);

        Assert.Empty(after.World.Spoken);
        Assert.Empty(after.World.Packages);
        Assert.False(after.Scenes.IsPlaying(Scene));
    }

    [RealDataFact]
    public void EveryPackageActionOfTheGoodneighborStartSceneIgnoresCompletion()
    {
        using var env = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var def = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), Scene)!;

        var packages = def.Actions.Where(a => a.Kind == SceneActionKind.Package).ToList();

        Assert.NotEmpty(packages);
        Assert.All(packages, action => Assert.True(action.IgnoreForCompletion));
    }
}

public sealed class GameTimeAndWeatherRealTests
{
    [RealDataFact]
    [Trait("Category", "RealData")]
    public void Fallout4GlobalsAndTheDowntownRegionListComeFromTypedRadicleReads()
    {
        var master = Fo4Data.Master!;
        using var env = RadicleEnvironment.Load(new[] { master });

        double? Global(string id) => env.FindEditorId(id, "GLOB") is { } record ? env.GlobalValue(record, constantOnly: false).Value : null;
        var start = GameCalendar.ReadStart(Global);
        Assert.Empty(start.Missing);
        var calendar = GameCalendar.Following(new OpenCommonwealth.Services.Lighting.GameClock(start.Epoch, start.Hour!.Value, start.DaysPassed) { TimeScale = start.TimeScale!.Value });
        foreach (var (id, value) in calendar.Globals()) Assert.Equal(Global(id)!.Value, value, 6);

        var world = env.FindEditorId("Commonwealth", "WRLD")!.Value;
        var climate = env.EffectiveClimate(world);
        var (region, list) = WeatherRecords.FromRegions(RecordEnvironmentAdapter.Of(env), env.RegionsAt(env.Info(world).FormKey, 0f, 0f), climate);
        Assert.NotNull(region);
        Assert.Equal(8, list.Count);
        var clear = list.Single(candidate => candidate.FormKey == "02B52A:Fallout4.esm");
        Assert.Equal(49, clear.Chance);
        Assert.Equal(WeatherClassification.Pleasant, clear.Classification);
        Assert.NotNull(clear.HoldHours);
        Assert.Equal(WeatherClassification.Rainy, list.Single(candidate => candidate.FormKey == "1CA7E4:Fallout4.esm").Classification);
        Assert.Equal(WeatherClassification.Rainy, WeatherRecords.Classify(RecordEnvironmentAdapter.Of(env), new FormKey("Fallout4.esm", 0x1CA7E4)));

        var selection = new WeatherSelection(() => 0.0);
        selection.SetCandidates(region, list);
        Assert.Equal("02B52A:Fallout4.esm", selection.Current);
    }
}

public sealed class SceneHostedTests
{
    private const string Quest = "027411:Test.esm";
    private const string Scene = "03467E:Test.esm";

    private sealed class World : ISceneWorld
    {
        public List<string> Calls { get; } = new();

        public SpeechCompletion? Reply { get; init; }

        public bool ReplyPerAsk { get; init; }

        public SpeechCompletion? AskPlayer(string scene, int phase, string? actor) => ReplyPerAsk ? new SpeechCompletion() : Reply;

        public bool Holds { get; init; }

        public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions) => Holds;

        public string? ResolveActor(string quest, int alias) => alias == SceneRuntime.PlayerAliasId ? SceneRuntime.PlayerRefKey : $"A{alias}:Test.esm";

        public SpeechCompletion? Audio { get; init; }

        public string? EndingTopic { get; init; }

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak {topic}");
            return new SpeechResult(SpeechStatus.Spoken, 1.0, "", Audio, topic == EndingTopic);
        }

        public void StopSpeech(string context, string actor) => Calls.Add("stop-speech");

        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            Calls.Add($"package {package}");
            return new PackageResult(true, "");
        }

        public void EndPackage(string package, string? actor, object? invocation) => Calls.Add($"package-end {package}");

        public bool SetStage(string quest, int stage)
        {
            Calls.Add($"stage {stage}");
            return true;
        }

        public HashSet<int>? Done { get; init; }

        public bool? StageDone(string quest, int stage) => Done?.Contains(stage);

        public Dictionary<(string From, string To), double> Distances { get; } = new();

        public double? Distance(string from, string to) => Distances.TryGetValue((from, to), out var apart) ? apart : null;

        public HashSet<string>? Loaded { get; init; }

        public bool? Is3DLoaded(string reference) => Loaded?.Contains(reference);

        public HashSet<int> Empty { get; } = [];

        public string? ResolveReference(string quest, int alias) => Empty.Contains(alias) ? null : ResolveActor(quest, alias);

        public List<IReadOnlyList<DialogueCondition>> Asked { get; } = [];

        public double? Dead { get; set; }

        public IReadOnlyList<CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions)
        {
            Asked.Add(conditions);
            return Dead is { } value ? conditions.Select(row => new CtdaInput(true, value, false, 0, row.RunOn, row.Reference)).ToList() : null;
        }
    }

    private static SceneActionDef Menu(int phase) => new($"PlayerDialogue#{phase}", SceneActionKind.PlayerDialogue, 1, phase, phase, false, null, 0);

    private static SceneActionDef Package(string name, int start, int end) => new($"Package#{name}", SceneActionKind.Package, 2, start, end, false, name, 0);

    private static SceneDef Def(string? host = "action PlayerDialogue#0 is a player dialogue action, which only the dialogue menu runs", string? condition = null, bool phaseOnly = false, params SceneActionDef[] extra) =>
        new(Scene, Quest, [new(0, "Begin", 20, 21), new(1, "Middle", 30, 31), new(2, "Last", 40, 41)], [Menu(0), Menu(1), Menu(2), .. extra], 5, 10, null, condition, host, phaseOnly);

    private static SceneRuntime Runtime(SceneDef def, World world) => new(key => key == Scene ? def : null, world);

    [Theory]
    [InlineData(false, new[] { "stage 7", "speak T1", "package Pkg" })]
    [InlineData(true, new[] { "stage 5", "speak T0", "package Pkg" })]
    public void APhaseStartsOnlyWhenItsStartConditionsHold(bool holds, string[] calls)
    {
        var def = new SceneDef(Scene, Quest,
            [new(0, "p0", 5, 6, []), new(1, "p1", 7, null)],
            [
                new SceneActionDef("Say0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
                new SceneActionDef("Say1", SceneActionKind.Dialogue, 1, 1, 1, false, "T1", 0),
                new SceneActionDef("Walk", SceneActionKind.Package, 1, 0, 1, true, "Pkg", 0),
            ], null, null);
        var world = new World { Holds = holds };
        var runtime = Runtime(def, world);

        runtime.Start(Scene);
        runtime.Tick(0.1);

        Assert.Equal(calls, world.Calls);
    }

    [Fact]
    public void OnlyAListMadeEntirelyOfStageDoneChecksGatesAPhase()
    {
        var stageDone = new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value, 0, 0, 0, 0, 0, 0, null, null);
        var other = new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetGlobalValue")!.Value, 0, 0, 0, 0, 0, 0, null, null);
        DialogueCondition[] pure = [stageDone];

        Assert.Same(pure, RadicleSceneSource.StageGate(pure));
        Assert.Null(RadicleSceneSource.StageGate([stageDone, other]));
        Assert.Null(RadicleSceneSource.StageGate([]));
    }

    [Fact]
    public void AListOfQuestPropertyChecksGatesAPhase()
    {
        var property = new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetVMQuestVariable")!.Value, 0, 0, 0, 0, 0, 0, null, "::SequenceNumber_var");
        var plain = property with { Parameter2String = "OnBreak" };
        var stageDone = property with { Function = Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value };
        DialogueCondition[] properties = [property];

        Assert.Same(properties, RadicleSceneSource.StageGate(properties));
        Assert.Null(RadicleSceneSource.StageGate([property, plain]));
        Assert.Null(RadicleSceneSource.StageGate([property, stageDone]));
    }

    private static SceneCompletionCondition StageDone(int stage, byte flags = 0) =>
        new(new DialogueCondition(flags, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value, 0, 0, stage, 0, 0, 0, null, null), Quest, null);

    private static SceneCompletionCondition ActionDone(string action) =>
        new(new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("IsSceneActionComplete")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, action);

    private static SceneCompletionCondition ActionSaid(string action, uint percent = 0x42480000) =>
        new(new DialogueCondition(0x60, percent, Radicle.Interop.ConditionFunctions.Id("GetSceneActionPercent")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, action, true);

    private static SceneCompletionCondition Loaded3D(int alias, string? reference = null) =>
        new(new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("HasLoaded3D")!.Value, 0, 0, 0, reference is null ? 5u : 2u, 0, alias, null, null), null, null, Loaded: true, Reference: reference);

    private static SceneDef Gated(params SceneCompletionCondition[] completion) =>
        new(Scene, Quest,
            [new(0, "p0", null, null, null, completion), new(1, "p1", null, null)],
            [
                new SceneActionDef("Say0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
                new SceneActionDef("Say1", SceneActionKind.Dialogue, 1, 1, 1, false, "T1", 0),
            ], null, null);

    [Theory]
    [InlineData("T0", false)]
    [InlineData(null, true)]
    public void ALineFlaggedToEndTheSceneStopsItAfterItIsSaid(string? ending, bool goesOn)
    {
        var world = new World { EndingTopic = ending };
        var runtime = Runtime(Gated() with { Phases = [new(0, "p0", null, null), new(1, "p1", 7, null)], EndStage = 10 }, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        Assert.DoesNotContain("stage 10", world.Calls);
        runtime.Tick(5);
        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(goesOn, world.Calls.Contains("speak T1"));
        Assert.Equal(goesOn, world.Calls.Contains("stage 7"));
        Assert.Contains("stage 10", world.Calls);
    }

    [Fact]
    public void APickedReplyFlaggedToEndTheSceneStopsIt()
    {
        var reply = new SpeechCompletion();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null), new(1, "p1", 7, null)], [Menu(0)], null, 10);
        var world = new World { Reply = reply };
        var runtime = Runtime(def, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        reply.EndsScene = true;
        reply.Complete();
        runtime.Tick(0.1);

        Assert.DoesNotContain("stage 7", world.Calls);
        Assert.Contains("stage 10", world.Calls);
    }

    [Fact]
    public void APhaseWaitsUntilEveryModelItNamesIsLoaded()
    {
        var world = new World { Loaded = [SceneRuntime.PlayerRefKey] };
        var runtime = Runtime(Gated(Loaded3D(2), Loaded3D(-1, SceneRuntime.PlayerRefKey)), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);
        Assert.DoesNotContain("speak T1", world.Calls);

        world.Loaded.Add("A2:Test.esm");
        runtime.Tick(5);
        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AnEmptyAliasNothingCanFillDoesNotHoldThePhase()
    {
        var world = new World { Empty = { 2 } };
        var runtime = Runtime(Gated(Loaded3D(2) with { Unfillable = true }), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    [Fact]
    public void AnEmptyAliasHoldsThePhaseUntilSomethingFillsIt()
    {
        var world = new World { Loaded = ["A2:Test.esm"], Empty = { 2 } };
        var runtime = Runtime(Gated(Loaded3D(2)), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);
        Assert.DoesNotContain("speak T1", world.Calls);

        world.Empty.Clear();
        runtime.Tick(5);
        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AModelAlreadyLoadedStillLetsTheLineFinish()
    {
        var world = new World { Loaded = ["A2:Test.esm"] };
        var runtime = Runtime(Gated(Loaded3D(2)), world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void ALoadedStateTheWorldCannotAnswerFallsBackToTheActions()
    {
        var world = new World();
        var runtime = Runtime(Gated(Loaded3D(2)), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    [Fact]
    public void APhaseWithCompletionConditionsWaitsForThemAfterItsLineEnds()
    {
        var world = new World { Done = [] };
        var runtime = Runtime(Gated(ActionDone("Say0"), StageDone(270)), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);
        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        world.Done.Add(270);
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AnActionCompletionConditionWaitsForThatAction()
    {
        var world = new World { Done = [270] };
        var runtime = Runtime(Gated(ActionDone("Say0"), StageDone(270)), world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);

        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void ALineHalfSaidStartsTheNextOneAndKeepsPlaying()
    {
        var world = new World { Done = [] };
        var gated = Gated(ActionSaid("Say0"));
        var runtime = Runtime(gated with { Actions = [gated.Actions[0], gated.Actions[1] with { Alias = 2 }] }, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(0.4);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        runtime.Tick(0.2);
        Assert.Equal(new[] { "speak T0", "speak T1" }, world.Calls);
    }

    [Theory]
    [InlineData(0.0, 0.0, 2)]
    [InlineData(0.0, 0.5, 1)]
    [InlineData(2.0, 0.1, 2)]
    public void StoppingASceneStopsOnlyTheLinesStillBeingSaid(double paused, double later, int stopped)
    {
        var world = new World { Done = [] };
        var gated = Gated(ActionSaid("Say0"));
        var runtime = Runtime(gated with { Actions = [gated.Actions[0], gated.Actions[1] with { Alias = 2 }] }, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(0.6);
        runtime.Pause(Scene, true);
        runtime.Tick(paused);
        runtime.Pause(Scene, false);
        runtime.Tick(later);
        runtime.Stop(Scene);

        Assert.Equal(stopped, world.Calls.Count(call => call == "stop-speech"));
    }

    [Fact]
    public void ASpeakerFinishesALineBeforeStartingTheirNextOne()
    {
        var world = new World { Done = [] };
        var def = new SceneDef(Scene, Quest,
            [new(0, "p0", null, null, null, [ActionSaid("Say0")]), new(1, "p1", null, null, null, [ActionSaid("Say1", 0x41C80000)]), new(2, "p2", null, null)],
            [
                new SceneActionDef("Say0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
                new SceneActionDef("Say1", SceneActionKind.Dialogue, 2, 1, 1, false, "T1", 0),
                new SceneActionDef("Say2", SceneActionKind.Dialogue, 1, 2, 2, false, "T2", 0),
            ], null, null);
        var runtime = Runtime(def, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(0.6);
        runtime.Tick(0.3);
        Assert.Equal(new[] { "speak T0", "speak T1" }, world.Calls);

        runtime.Tick(0.2);
        Assert.Equal(new[] { "speak T0", "speak T1", "speak T2" }, world.Calls);
    }

    [Fact]
    public void ALaterPhaseStillWaitsOnALineThatIsPlayingOn()
    {
        var world = new World { Done = [] };
        var def = new SceneDef(Scene, Quest,
            [new(0, "p0", null, null, null, [ActionSaid("Say0")]), new(1, "p1", null, null, null, [ActionSaid("Say0", 0x42B40000)]), new(2, "p2", null, null)],
            [
                new SceneActionDef("Say0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
                new SceneActionDef("Say1", SceneActionKind.Dialogue, 2, 1, 1, false, "T1", 0),
                new SceneActionDef("Say2", SceneActionKind.Dialogue, 3, 2, 2, false, "T2", 0),
            ], null, null);
        var runtime = Runtime(def, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(0.6);
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
        Assert.DoesNotContain("speak T2", world.Calls);

        runtime.Tick(0.25);
        Assert.Contains("speak T2", world.Calls);
    }

    [Fact]
    public void ASpeakerWaitsForTheirAudioToFinishNotJustItsLength()
    {
        var audio = new SpeechCompletion();
        var world = new World { Done = [], Audio = audio };
        var runtime = Runtime(Gated(ActionSaid("Say0")), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        audio.Complete();
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AHalfRunTimerDoesNotHoldBackTheNextLine()
    {
        var world = new World { Done = [] };
        var gated = Gated(ActionSaid("Say0"));
        var runtime = Runtime(gated with { Actions = [gated.Actions[0] with { Kind = SceneActionKind.Timer, Seconds = 1 }, gated.Actions[1]] }, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        runtime.Tick(0.6);

        Assert.Equal(new[] { "speak T1" }, world.Calls);
    }

    [Fact]
    public void AnOrGroupOfCompletionConditionsEndsThePhaseWhenEitherHolds()
    {
        var world = new World { Done = [] };
        var runtime = Runtime(Gated(StageDone(270, flags: 1), StageDone(280)), world);
        runtime.Start(Scene);
        runtime.Tick(5);
        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);

        world.Done.Add(280);
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AGateOnAnActionTheSceneDoesNotRunFallsBackToTheActions()
    {
        var world = new World { Done = [] };
        var runtime = Runtime(Gated(ActionDone("Refused#9")), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    private static SceneCompletionCondition SpouseDead() =>
        new(new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetDead")!.Value, 0, 0, 0, 5, 0, 3, null, null), null, null, Live: true);

    [Fact]
    public void APhaseWaitsForAConditionOnlyTheWorldCanAnswer()
    {
        var world = new World { Done = [270], Dead = 0 };
        var runtime = Runtime(Gated(StageDone(270), SpouseDead()), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);
        Assert.DoesNotContain("speak T1", world.Calls);
        Assert.Equal(Radicle.Interop.ConditionFunctions.Id("GetDead"), Assert.Single(world.Asked[^1]).Function);

        world.Dead = 1;
        runtime.Tick(0.1);
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void AConditionTheWorldCannotAnswerFallsBackToTheActions()
    {
        var world = new World();
        var runtime = Runtime(Gated(SpouseDead()), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    [Fact]
    public void ATrueLiveConditionDoesNotCutItsPhaseLineShort()
    {
        var world = new World { Dead = 1 };
        var runtime = Runtime(Gated(SpouseDead()), world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void CompletionConditionsTheWorldCannotAnswerFallBackToTheActions()
    {
        var world = new World();
        var runtime = Runtime(Gated(StageDone(270)), world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    private static readonly (string, string) PlayerToAlias43 = (SceneRuntime.PlayerRefKey, "A43:Test.esm");

    private static SceneCompletionCondition PlayerWithin350() =>
        new(new DialogueCondition(0xA0, 0x43AF0000, Radicle.Interop.ConditionFunctions.Id("GetDistance")!.Value, 0, 43, 0, 2, 0x14, 0, null, null), null, null,
            Distance: ((SceneRuntime.PlayerRefKey, 0), (null, 43)));

    [Fact]
    public void APhaseWithNothingToDoWaitsForThePlayerToComeClose()
    {
        var world = new World { Distances = { [PlayerToAlias43] = 900 } };
        var def = Gated(PlayerWithin350());
        var runtime = Runtime(def with { Actions = [def.Actions[1]] }, world);
        runtime.Start(Scene);

        runtime.Tick(5);
        runtime.Tick(5);
        Assert.DoesNotContain("speak T1", world.Calls);

        world.Distances[PlayerToAlias43] = 200;
        runtime.Tick(0.1);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void ADistanceAlreadyMetStillLetsTheLineFinish()
    {
        var world = new World { Distances = { [PlayerToAlias43] = 200 } };
        var runtime = Runtime(Gated(PlayerWithin350()), world);
        runtime.Start(Scene);

        runtime.Tick(0.1);
        Assert.Equal(new[] { "speak T0" }, world.Calls);

        runtime.Tick(5);
        Assert.Contains("speak T1", world.Calls);
    }

    [Fact]
    public void ADistanceNobodyCanMeasureDoesNotHoldThePhase()
    {
        var world = new World();
        var def = Gated(PlayerWithin350());
        var runtime = Runtime(def with { Actions = [def.Actions[1]] }, world);
        runtime.Start(Scene);

        runtime.Tick(0.1);

        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains(runtime.Trace, e => e.Kind == "condition-unknown");
        Assert.DoesNotContain("speak T1", world.Calls);
    }

    [Fact]
    public void StoppingASceneReleasesTheReplyItWasWaitingOn()
    {
        var reply = new SpeechCompletion();
        var runtime = Runtime(Def() with { Actions = [Menu(0)] }, new World { Reply = reply });
        runtime.Start(Scene);
        runtime.Tick(0.1);
        Assert.False(reply.Completed);

        runtime.Stop(Scene);

        Assert.True(reply.Completed);
    }

    [Fact]
    public void AScriptStartedSceneThatCanOfferNoReplyMovesOn()
    {
        var runtime = Runtime(Def() with { Actions = [Menu(0)] }, new World());
        runtime.Start(Scene);

        runtime.Tick(0.1);

        Assert.True(runtime.IsPlaying(Scene));
        Assert.True(runtime.Stop(Scene));
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void AScriptStartedSceneWaitsForThePlayersReply()
    {
        var reply = new SpeechCompletion();
        var world = new World { Reply = reply };
        var runtime = Runtime(Def() with { Actions = [Menu(0) with { IgnoreForCompletion = true }] }, world);
        runtime.Start(Scene);

        runtime.Tick(60);
        Assert.Equal(0, Assert.Single(runtime.InspectRuns()).Phase);

        reply.Complete();
        runtime.Tick(0.1);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Theory]
    [InlineData(1, new[] { "speak No", "speak After" })]
    [InlineData(3, new[] { "speak After" })]
    [InlineData(null, new[] { "speak After" })]
    public void AnNpcResponseSaysTheLineThatMatchesThePlayersChoice(int? choice, string[] spoken)
    {
        var reply = new SpeechCompletion();
        var world = new World { Reply = reply };
        var answer = new SceneActionDef("Answer", SceneActionKind.Dialogue, 1, 1, 1, false, null, 0, Replies: ["Yes", "No", "Maybe", null]);
        var after = new SceneActionDef("After", SceneActionKind.Dialogue, 1, 2, 2, false, "After", 0);
        var runtime = Runtime(Def() with { Actions = [Menu(0), answer, after] }, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        reply.Choice = choice;
        reply.Complete();
        for (var i = 0; i < 4; i++) runtime.Tick(1.1);

        Assert.Equal(spoken, world.Calls.Where(call => call.StartsWith("speak ")));
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void ALineThatNamesAPhaseOfItsOwnSceneAsksTheQuestionAgain()
    {
        var reply = new SpeechCompletion();
        var world = new World { Reply = reply };
        var runtime = Runtime(Def() with { Actions = [Menu(1)] }, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        runtime.LineStartsScene(Scene, "middle");
        reply.Complete();
        runtime.Tick(0.1);

        Assert.Equal(2, world.Calls.Count(call => call == "stage 30"));
    }

    [Theory]
    [InlineData("Last", false)]
    [InlineData("Nowhere", true)]
    public void ALineJumpsForwardOnlyToAPhaseThatExists(string phase, bool playsMiddle)
    {
        var reply = new SpeechCompletion();
        var world = new World { Reply = reply };
        var runtime = Runtime(Def() with { Actions = [Menu(0)] }, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        runtime.LineStartsScene(Scene, phase);
        reply.Complete();
        runtime.Tick(0.1);

        Assert.Equal(playsMiddle, world.Calls.Contains("stage 30"));
        Assert.Contains("stage 40", world.Calls);
    }

    [Fact]
    public void ALineJumpEndsAPackageThatDoesNotReachThePhaseItJumpsTo()
    {
        var reply = new SpeechCompletion();
        var world = new World { Reply = reply };
        var wait = new SceneActionDef("Timer#2", SceneActionKind.Timer, -1, 2, 2, false, null, 60);
        var runtime = Runtime(Def() with { Actions = [Menu(0), Package("Follow", 0, 1) with { IgnoreForCompletion = true }, wait] }, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);
        Assert.DoesNotContain("package-end Follow", world.Calls);

        runtime.LineStartsScene(Scene, "Last");
        reply.Complete();
        runtime.Tick(0.1);

        Assert.Equal(2, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.Contains("package-end Follow", world.Calls);
    }

    [Fact]
    public void ALineThatStartsASceneAtAPhaseBeginsThere()
    {
        var world = new World { Reply = new SpeechCompletion() };
        var runtime = Runtime(Def() with { Actions = [Menu(1)] }, world);

        runtime.LineStartsScene(Scene, "Middle");
        runtime.Tick(0.1);

        Assert.Equal(1, Assert.Single(runtime.InspectRuns()).Phase);
        Assert.DoesNotContain("stage 20", world.Calls);
    }

    [Fact]
    public void ALineThatStartsASceneAtAPhaseBeginsThePackagesThatSpanIt()
    {
        var world = new World { Reply = new SpeechCompletion() };
        var runtime = Runtime(Def() with { Actions = [Menu(1), Package("Follow", 0, 2) with { IgnoreForCompletion = true }] }, world);

        runtime.LineStartsScene(Scene, "Middle");
        runtime.Tick(0.1);

        Assert.Contains("package Follow", world.Calls);
    }

    [Fact]
    public void ALineThatStartsAnotherSceneStopsOnlyTheOneSharingItsNpc()
    {
        const string Other = "03467F:Test.esm";
        const string Bystander = "034680:Test.esm";
        var player = Menu(0) with { Name = "PlayerLine", Alias = SceneRuntime.PlayerAliasId };
        var def = Def() with { Actions = [Menu(0), player] };
        var bystander = def with { Key = Bystander, Actions = [Menu(0) with { Alias = 3 }, player] };
        var runtime = new SceneRuntime(key => key == Scene ? def : key == Other ? def with { Key = Other } : key == Bystander ? bystander : null, new World { ReplyPerAsk = true });
        runtime.Start(Scene);
        runtime.Start(Bystander);
        runtime.Tick(0.1);

        runtime.LineStartsScene(Other, null);
        runtime.Tick(0.1);

        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.IsPlaying(Bystander));
        Assert.True(runtime.IsPlaying(Other));
    }

    [Fact]
    public void AScriptStartOfASceneWithPlayerDialogueStartsGracefullyOutsideDialogueMenu()
    {
        var runtime = Runtime(Def(), new World());

        var started = runtime.Start(Scene);
        Assert.Equal(SceneStartOutcome.Started, started.Outcome);
        Assert.Contains(runtime.Trace, e => e.Kind == "start" && e.Detail.Contains("player dialogue action"));
        Assert.True(runtime.IsPlaying(Scene));

        runtime.Stop(Scene);
        var forced = runtime.Start(Scene, force: true);
        Assert.Equal(SceneStartOutcome.Started, forced.Outcome);

        runtime.Stop(Scene);
        var resumed = runtime.Resume(new SceneRunState(Scene, 1));
        Assert.Equal(SceneStartOutcome.Started, resumed.Outcome);
    }

    [Fact]
    public void AHostedRunSetsNothingUntilTickAndTheMenuMovesAreAppliedInOrder()
    {
        var world = new World();
        var runtime = Runtime(Def(), world);

        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        Assert.True(runtime.HostPhase(Scene, 0));
        Assert.True(runtime.HostPhase(Scene, 2));
        Assert.True(runtime.HostEnd(Scene));
        Assert.Empty(world.Calls);
        Assert.True(runtime.IsPlaying(Scene));

        runtime.Tick(0.25);

        Assert.Equal(new[] { "stage 5", "stage 20", "stage 21", "stage 40", "stage 41", "stage 10" }, world.Calls);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.ReportOf(Scene)!.Completed);
        Assert.True(runtime.ReportOf(Scene)!.EndStageSet);
        Assert.DoesNotContain(world.Calls, c => c.StartsWith("speak", StringComparison.Ordinal));
    }

    [Fact]
    public void AHostedRunStaysInThePhaseTheMenuChoseAndIgnoresRepeatedAndUnknownPhases()
    {
        var world = new World();
        var runtime = Runtime(Def(), world);
        runtime.StartHosted(Scene);

        runtime.HostPhase(Scene, 1);
        runtime.Tick(0.25);
        runtime.HostPhase(Scene, 1);
        runtime.HostPhase(Scene, 7);
        runtime.Tick(30);

        Assert.Equal(new[] { "stage 5", "stage 30" }, world.Calls);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.Contains(runtime.Trace, e => e.Kind == "host-phase-ignored");
        Assert.Contains(runtime.Trace, e => e.Kind == "host-action" && e.Detail.StartsWith("PlayerDialogue#1", StringComparison.Ordinal));
    }

    [Fact]
    public void CancellingAHostedRunReleasesItsPackagesAndSetsTheEndStage()
    {
        var world = new World();
        var runtime = Runtime(Def(extra: Package("PKG:Test.esm", 0, 2)), world);
        runtime.StartHosted(Scene);
        runtime.HostPhase(Scene, 1);
        runtime.Tick(0.25);

        Assert.True(runtime.StopHosted(Scene));

        Assert.Equal(new[] { "stage 5", "stage 30", "package PKG:Test.esm", "package-end PKG:Test.esm", "stage 10" }, world.Calls);
        Assert.False(runtime.IsPlaying(Scene));
        Assert.True(runtime.ReportOf(Scene)!.Stopped);
        Assert.True(runtime.ReportOf(Scene)!.EndStageSet);
        Assert.False(runtime.HostPhase(Scene, 0));
        Assert.False(runtime.StopHosted(Scene));
    }

    [Fact]
    public void ASpanningPackageStaysThroughTheSpanAndEndsWhenThePhaseLeavesIt()
    {
        var world = new World();
        var runtime = Runtime(Def(extra: Package("PKG:Test.esm", 0, 1)), world);
        runtime.StartHosted(Scene);
        runtime.HostPhase(Scene, 0);
        runtime.HostPhase(Scene, 1);
        runtime.Tick(0.25);
        Assert.Equal(1, world.Calls.Count(c => c == "package PKG:Test.esm"));
        Assert.DoesNotContain("package-end PKG:Test.esm", world.Calls);

        runtime.HostPhase(Scene, 2);
        runtime.Tick(0.25);

        Assert.Single(world.Calls, "package-end PKG:Test.esm");
    }

    [Fact]
    public void AScriptRunCannotBeDrivenOrStoppedByTheMenu()
    {
        var world = new World();
        var runtime = Runtime(Def(host: null), world);
        runtime.Start(Scene);

        Assert.False(runtime.HostPhase(Scene, 0));
        Assert.False(runtime.HostEnd(Scene));
        Assert.False(runtime.StopHosted(Scene));
        Assert.True(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void AHostedRunIsNotSavedAndAFinishedOneCanBeHostedAgain()
    {
        var runtime = Runtime(Def(), new World());
        runtime.StartHosted(Scene);
        runtime.Tick(0.25);

        Assert.Empty(runtime.Capture());
        Assert.Equal(SceneStartOutcome.AlreadyPlaying, runtime.StartHosted(Scene).Outcome);
        runtime.HostEnd(Scene);
        runtime.Tick(0.25);
        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
    }

    [Fact]
    public void OnlyPhaseStartConditionsAreAcceptedByAHostedRun()
    {
        var phaseOnly = Runtime(Def(condition: "a phase has conditions", phaseOnly: true), new World());
        var scene = Runtime(Def(condition: "the scene has 1 start condition(s)"), new World());
        var broken = Runtime(Def() with { Refusal = "package action P must complete the phase" }, new World());

        Assert.Equal(SceneStartOutcome.Started, phaseOnly.StartHosted(Scene).Outcome);
        Assert.Equal(SceneStartOutcome.Refused, scene.StartHosted(Scene).Outcome);
        Assert.Equal(SceneStartOutcome.Refused, broken.StartHosted(Scene).Outcome);
        Assert.Equal(SceneStartOutcome.Unknown, phaseOnly.StartHosted("000001:Test.esm").Outcome);
    }

    [Fact]
    public void AHostedStartOfASceneWithNoHostOnlyPartRunsLikeAScriptStartAndSpeaksItsLines()
    {
        var world = new World();
        var say = new SceneActionDef("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "TOPIC:Test.esm", 0);
        var def = new SceneDef(Scene, Quest, [new(0, "Only", null, null)], [say], null, 10);
        var runtime = Runtime(def, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene).Outcome);
        Assert.False(runtime.HostPhase(Scene, 0));
        runtime.Tick(0.25);
        runtime.Tick(2);

        Assert.Equal(new[] { "speak TOPIC:Test.esm", "stage 10" }, world.Calls);
        Assert.True(runtime.ReportOf(Scene)!.Completed);
    }

    [Fact]
    public void OnlyAnUnconditionalSceneWithNoHostOnlyPartRunsItselfAndAPhaseConditionOnlySceneIsHosted()
    {
        var say = new SceneActionDef("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "TOPIC:Test.esm", 0);
        SceneDef Npc(string? condition, bool phaseOnly) => new(Scene, Quest, [new(0, "Only", null, null)], [say], null, 10, null, condition, null, phaseOnly);
        var plain = Runtime(Npc(null, false), new World());
        var world = new World();
        var phaseConditions = Runtime(Npc("a phase has conditions", true), world);
        var hostOnly = Runtime(Def(), new World());

        Assert.True(plain.RunsItself(Scene));
        Assert.False(hostOnly.RunsItself(Scene));
        Assert.False(phaseConditions.RunsItself(Scene));
        Assert.False(plain.RunsItself("000001:Test.esm"));
        Assert.Equal(SceneStartOutcome.Started, phaseConditions.StartHosted(Scene).Outcome);
        Assert.True(phaseConditions.HostPhase(Scene, 0));
        phaseConditions.Tick(0.25);
        Assert.DoesNotContain(world.Calls, c => c.StartsWith("speak", StringComparison.Ordinal));
    }
}

public sealed class SceneNativeAdaptersTests : HostFixture
{
    private const string Scene = "03467E:Test.esm";
    private const string Quest = "027411:Test.esm";

    private sealed class World : ISceneWorld
    {
        public List<string> Spoken { get; } = new();
        public List<bool> InHeadFlags { get; } = new();

        public string? ResolveActor(string quest, int alias) => "A1:Test.esm";

        public SpeechResult Speak(string context, string topic, string? actor) => Speak(context, topic, actor, false);

        public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead)
        {
            Spoken.Add($"{topic}|{actor}");
            InHeadFlags.Add(inPlayersHead);
            return new SpeechResult(SpeechStatus.Spoken, 1, "");
        }

        public void StopSpeech(string context, string actor) { }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "override absent");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage) => true;
    }

    private static SceneDef Def(string? refusal = null) => new(Scene, Quest, new[] { new ScenePhaseDef(0, "", null, null) },
        new[] { new SceneActionDef("Dialogue#1", SceneActionKind.Dialogue, 1, 0, 0, false, "T0:Test.esm", 0) }, null, 10, refusal);

    private (IScriptHost Host, SceneRuntime Runtime, World World, List<string> Logged) Setup(HostKind kind, string? refusal = null)
    {
        var gate = TestHosts.Gate((SceneNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Scene", null, "Function Start() native", "Function ForceStart() native", "Function Stop() native", "bool Function IsPlaying() native"),
            TestHosts.Stub("ObjectReference", null, "Function Say(ObjectReference akTopic, ObjectReference akSpeakAs = None, bool abInHead = false) native"),
            TestHosts.Stub("Probe", null, "Scene Function MakeScene() global native", "ObjectReference Function MakeRef() global native", "ObjectReference Function MakeTopic() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Twice()\n  Scene s = Probe.MakeScene()\n  s.Start()\n  s.Start()\n  Return s.IsPlaying()\nEndFunction\n" +
                "Bool Function StartThenStop()\n  Scene s = Probe.MakeScene()\n  s.Start()\n  s.Stop()\n  Return s.IsPlaying()\nEndFunction\n" +
                "Function SayIt()\n  ObjectReference r = Probe.MakeRef()\n  r.Say(Probe.MakeTopic())\nEndFunction\n" +
                "Function SayInHead()\n  ObjectReference r = Probe.MakeRef()\n  r.Say(Probe.MakeTopic(), None, true)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "MakeScene"), _ => PapyrusValue.FromObject(new EngineObjectReference(Scene)));
        host.RegisterNative(new NativeId("Probe", "MakeRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Test.esm", "A1:Test.esm"))));
        host.RegisterNative(new NativeId("Probe", "MakeTopic"), _ => PapyrusValue.FromObject(new EngineObjectReference("T0:Test.esm")));
        var world = new World();
        var runtime = new SceneRuntime(key => key == Scene ? Def(refusal) : null, world);
        var logged = new List<string>();
        var report = new SceneNativeAdapters(host, gate, runtime, world, logged.Add).Bind();
        Assert.Equal(7, report.Bound);
        return (host, runtime, world, logged);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void StartQueuesOneRunSoASecondStartIsANoOpAndStopCancelsIt(HostKind kind)
    {
        var (host, runtime, world, _) = Setup(kind);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var twice = host.RunEvent(instance, "Twice");
        Assert.True(twice.Completed, TestHosts.Describe(host, twice));
        Assert.True(twice.Value.Flag);
        Assert.Empty(world.Spoken);
        runtime.Tick(0);
        Assert.Single(world.Spoken);

        runtime.Stop(Scene);
        var stopped = host.RunEvent(instance, "StartThenStop");
        Assert.True(stopped.Completed, TestHosts.Describe(host, stopped));
        Assert.False(stopped.Value.Flag);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ARefusedSceneLogsWithoutAbortingTheScript(HostKind kind)
    {
        var (host, runtime, _, logged) = Setup(kind, "action Radio#2 is a Radio action, which Garden does not run");
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Twice");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.False(runtime.IsPlaying(Scene));
        Assert.Contains(logged, line => line.Contains(Scene) && line.Contains("Radio#2"));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SaySpeaksTheTopicAsTheReceiver(HostKind kind)
    {
        var (host, _, world, _) = Setup(kind);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "SayIt");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "T0:Test.esm|A1:Test.esm" }, world.Spoken);
        Assert.Equal(new[] { false }, world.InHeadFlags);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void SayHandlesSpeakInPlayersHeadCleanly(HostKind kind)
    {
        var (host, _, world, logged) = Setup(kind);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "SayInHead");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { "T0:Test.esm|A1:Test.esm" }, world.Spoken);
        Assert.Equal(new[] { true }, world.InHeadFlags);
        Assert.Contains(logged, line => line.Contains("inHead=True"));
    }
}

public sealed class SceneSubrecordValidationTests
{
    [Fact]
    public void ConditionDiagnosticIdentifiesRawConditionAndLocation()
    {
        var condition = new DialogueCondition(0x21, 0x3F800000, 42, 3, -1, 7, 5, 0x1234, 9, "first", null);
        var detail = RadicleSceneSource.DescribeCondition("phase 2 completion", 1, condition);
        Assert.Contains("phase 2 completion CTDA[1]", detail);
        Assert.Contains("function=42 flags=0x21 comparison=0x3F800000", detail);
        Assert.Contains("param1=-1 param2=7 runOn=5 reference=0x00001234", detail);
        Assert.Contains("param1String=first param2String=-", detail);
    }

    [Fact]
    public void ASceneFragmentScriptKeepsItsObjectAndAliasPropertiesFromTheTypedRead()
    {
        static global::Radicle.Interop.VmadPropertyValue ObjectValue(uint form, short alias) => new(global::Radicle.Interop.Native.VmadValueKind.Object, form, alias, null, 0, 0, false);
        var elements = new[]
        {
            new global::Radicle.Interop.VmadElementInfo(global::Radicle.Interop.Native.VmadValueKind.Object, null, 0, 0, 1, 0, ObjectValue(0, 3)),
            new global::Radicle.Interop.VmadElementInfo(global::Radicle.Interop.Native.VmadValueKind.Object, null, 0, 1, 1, 0, ObjectValue(0, 4)),
        };
        var script = new global::Radicle.Interop.VmadScriptInfo("SF_Test", 0, new[]
        {
            new global::Radicle.Interop.VmadPropertyInfo("Single", 1, 0, ObjectValue(0, 2), 0),
            new global::Radicle.Interop.VmadPropertyInfo("Many", 11, 0, ObjectValue(0, -1), 2) { Elements = elements },
            new global::Radicle.Interop.VmadPropertyInfo("Absent", 0, 0, default, 0),
        });
        var result = new global::Radicle.Interop.SceneFragmentsResult(global::Radicle.Interop.Native.SceneFragmentState.Present, null, 6, 0, "SF_Test", null, null,
            Array.Empty<global::Radicle.Interop.ScenePhaseFragment>(), script);

        var parsed = RadicleSceneSource.FragmentsOf(result, _ => null)!;

        Assert.Equal(2, parsed.Properties.Count);
        Assert.Equal((short)2, parsed.Properties[0].Alias);
        Assert.Equal(new (string?, short)[] { (null, 3), (null, 4) }, parsed.Properties[1].AliasElements!.ToArray());
    }

    [Fact]
    public void ASceneActionPercentConditionGatesItsPhase()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var action = new SceneAction((ushort)SceneActionType.Dialogue, null, 1, 7, 0, 0, 0, Array.Empty<ScenePayload>());
            var condition = new DialogueCondition(0x60, 0x42480000, Radicle.Interop.ConditionFunctions.Id("GetSceneActionPercent")!.Value, 0, unchecked((int)key.LocalId), 7, 0, 0, 0, null, null);

            var gate = Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), env.Winner(key)!.Value, key, [action], [condition])!);

            Assert.True(gate.Percent);
            Assert.EndsWith("#7", gate.Action);
        });
    }

    [Fact]
    public void ADistanceConditionOnAQuestAliasGatesItsPhase()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var record = env.Winner(key)!.Value;
            var condition = new DialogueCondition(0xA2, 0x43AF0000, Radicle.Interop.ConditionFunctions.Id("GetDistance")!.Value, 0, 43, 0, 2, key.LocalId, 0, null, null);

            var gate = Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [condition])!);

            Assert.Equal((byte)0xA0, gate.Rule.FlagsByte);
            Assert.NotNull(gate.Distance!.Value.From.Key);
            Assert.Equal(((string?)null, 43), gate.Distance.Value.To);
            var fromAlias = Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [condition with { RunOn = 5, Unknown3 = 7 }])!);
            Assert.Equal(((string?)null, 7), fromAlias.Distance!.Value.From);
            Assert.True(Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [condition with { RunOn = 0 }])!).Live);
        });
    }

    [Fact]
    public void AStartDistanceAskedOfThePlayerIsMeasuredFromThePlayer()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var record = env.Winner(key)!.Value;
            var distance = new DialogueCondition(0xA2, 0x43AF0000, Radicle.Interop.ConditionFunctions.Id("GetDistance")!.Value, 0, 43, 0, 0, 0, 0, null, null);
            var other = distance with { Function = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue")!.Value, FlagsByte = 0 };

            var rules = RadicleSceneSource.StartRules(RecordEnvironmentAdapter.Of(env), record, key, [], [distance, other])!;

            Assert.Equal(((string?)SceneRuntime.PlayerRefKey, 0), rules[0].Distance!.Value.From);
            Assert.True(rules[1].Live);
            Assert.Null(RadicleSceneSource.StartRules(RecordEnvironmentAdapter.Of(env), record, key, [], [other]));
        });
    }

    [Fact]
    public void ALoadedModelConditionGatesAPhaseForAReferenceOrAQuestAlias()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var loaded = Radicle.Interop.ConditionFunctions.Id("HasLoaded3D")!.Value;
            IReadOnlyList<SceneCompletionCondition>? Gate(byte flags, uint runOn, int alias) =>
                RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), env.Winner(key)!.Value, key, [], [new DialogueCondition(flags, 0x3F800000, loaded, 0, 0, 0, runOn, key.LocalId, alias, null, null)]);

            Assert.Equal(key.ToString(), Assert.Single(Gate(0, 2, -1)!).Reference);
            var byAlias = Assert.Single(Gate(0, 5, 2)!);
            Assert.True(byAlias.Loaded);
            Assert.Null(byAlias.Reference);
            Assert.True(Assert.Single(Gate(0, 5, -1)!).Live);
            Assert.True(Assert.Single(Gate(0, 0, -1)!).Live);
            Assert.True(Assert.Single(Gate(0x02, 5, 2)!).Live);
        });
    }

    [Fact]
    public void MalformedSceneVmadBecomesContextualRefusal()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var scene = RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(env), key.ToString());
            Assert.NotNull(scene);
            Assert.Contains(key.ToString(), scene.Refusal);
            Assert.Contains("truncated", scene.Refusal);
        });
    }

    [Theory]
    [InlineData("RCSR", 1)]
    [InlineData("RCSR", 5)]
    [InlineData("ACSR", 3)]
    [InlineData("ACSR", 17)]
    [InlineData("LCSR", 3)]
    [InlineData("LCSR", 17)]
    public void MalformedLocationArraysReturnNoTargetOnRepeatedReads(string signature, int length)
    {
        WithRecord("LCTN", signature, length, (env, key) =>
        {
            for (var i = 0; i < 2; i++)
            {
                Assert.Null(RadicleSceneSource.FindLocationRefTypeTarget(RecordEnvironmentAdapter.Of(env), key, key));
            }
        });
    }

    [Theory]
    [InlineData("RCSR", false)]
    [InlineData("RCSR", true)]
    [InlineData("ACSR", false)]
    [InlineData("ACSR", true)]
    [InlineData("LCSR", false)]
    [InlineData("LCSR", true)]
    public void LocationArraysUseCompleteTypedEntries(string signature, bool malformed)
    {
        const string plugin = "Validation.esp";
        var directory = Path.Combine(Path.GetTempPath(), "scene-validation-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var file = PluginFile.Create(plugin);
            file.SetNextFormId(0x800);
            var location = file.CreateRawRecord("LCTN", 131);
            var type = file.CreateRawRecord("LCRT", 131);
            const uint targetId = 0x900;
            var entry = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(entry, type.LocalId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), targetId);
            if (signature == "RCSR")
            {
                file.SetSubrecordBytes(location, "ACSR", entry);
                file.SetSubrecordBytes(location, signature, new byte[malformed ? 5 : 4]);
            }
            else
            {
                if (malformed) Array.Resize(ref entry, 17);
                file.SetSubrecordBytes(location, signature, entry);
            }
            var path = Path.Combine(directory, plugin);
            File.WriteAllBytes(path, file.ToBytes());
            using var env = RadicleEnvironment.Load(new[] { path });
            var locationKey = new FormKey(plugin, location.LocalId);
            var typeKey = new FormKey(plugin, type.LocalId);
            var expected = new FormKey(plugin, targetId);
            Assert.Equal(expected, RadicleSceneSource.FindLocationRefTypeTarget(RecordEnvironmentAdapter.Of(env), locationKey, typeKey));
            Assert.Equal(expected, RadicleSceneSource.FindLocationRefTypeTarget(RecordEnvironmentAdapter.Of(env), locationKey, typeKey));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("ALST", 3)]
    [InlineData("ALST", 5)]
    [InlineData("ALDN", 3)]
    [InlineData("ALDN", 5)]
    public void MalformedQuestAliasFieldsReturnNoNamesOnRepeatedReads(string signature, int length)
    {
        WithRecord("QUST", signature, length, (env, key) =>
        {
            for (var i = 0; i < 2; i++)
            {
                Assert.Empty(RadicleSceneSource.ReadAliasDisplayNames(RecordEnvironmentAdapter.Of(env), key.ToString()));
            }
        });
    }

    [Theory]
    [InlineData(false, "446F6700", Radicle.Interop.Native.NameKind.Inline, 0u)]
    [InlineData(true, "2A000000", Radicle.Interop.Native.NameKind.StringId, 42u)]
    [InlineData(true, "00000000", Radicle.Interop.Native.NameKind.StringId, 0u)]
    [InlineData(true, "414243", Radicle.Interop.Native.NameKind.Malformed, 0u)]
    public void ShortNameReaderDistinguishesInlineLocalizedAndMalformed(bool localized, string hex,
        Radicle.Interop.Native.NameKind expected, uint stringId)
    {
        const string plugin = "ShortName.esp";
        var directory = Path.Combine(Path.GetTempPath(), "short-name-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var file = PluginFile.Create(plugin);
            file.SetLocalizedFlag(localized);
            file.SetNextFormId(0x800);
            var npc = file.CreateRawRecord("NPC_", 131);
            file.SetSubrecordBytes(npc, "SHRT", Convert.FromHexString(hex));
            var path = Path.Combine(directory, plugin);
            File.WriteAllBytes(path, file.ToBytes());
            using var env = RadicleEnvironment.Load(new[] { path });
            var text = env.ShortName(env.Winner(new FormKey(plugin, npc.LocalId))!.Value);
            Assert.Equal(expected, text.Kind);
            if (expected == Radicle.Interop.Native.NameKind.Inline) Assert.Equal("Dog", text.Text);
            if (expected == Radicle.Interop.Native.NameKind.StringId) Assert.Equal(stringId, text.StringId);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void OnlyACompletionConditionThatNamesAFormResolvesItsFirstParameter()
    {
        WithRecord("SCEN", "VMAD", 3, (env, key) =>
        {
            var record = env.Winner(key)!.Value;
            var variable = new DialogueCondition(0, 0x3F800000, 660, 0, unchecked((int)0xE3945100), 0, 0, 0, 0, null, null);
            var stageDone = new DialogueCondition(0, 0x3F800000, Radicle.Interop.ConditionFunctions.Id("GetStageDone")!.Value, 0, (int)key.LocalId, 10, 0, 0, 0, null, null);

            Assert.True(Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [variable])!).Live);
            Assert.False(Assert.Single(RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [stageDone])!).Live);
            Assert.Equal(new[] { false, true }, RadicleSceneSource.CompletionGate(RecordEnvironmentAdapter.Of(env), record, key, [], [stageDone, variable])!.Select(row => row.Live));
        });
    }

    private static void WithRecord(string kind, string signature, int length, Action<RadicleEnvironment, FormKey> check)
    {
        const string plugin = "Validation.esp";
        var directory = Path.Combine(Path.GetTempPath(), "scene-validation-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            using var file = PluginFile.Create(plugin);
            file.SetNextFormId(0x800);
            var record = kind == "SCEN"
                ? file.CreateScene(file.CreateRawRecord("QUST", 131), new SceneDraft("ValidationScene"))
                : file.CreateRawRecord(kind, 131);
            file.SetSubrecordBytes(record, signature, new byte[length]);
            var path = Path.Combine(directory, plugin);
            File.WriteAllBytes(path, file.ToBytes());
            using var env = RadicleEnvironment.Load(new[] { path });
            check(env, new FormKey(plugin, record.LocalId));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public sealed class SpawnAndBatchDSceneTests : HostFixture
{
    private const string Lever = "000A00";
    private const string Hazard = "000B00:Base.esm";
    private const string Chair = "000B01:Base.esm";
    private const string Quest = "027411:Test.esm";
    private const string ParentScene = "03467E:Test.esm";
    private const string ChildScene = "03467F:Test.esm";

    private sealed class Placer : IFormPlacer
    {
        public List<string> Placed { get; } = new();

        public bool Supports(string baseFormKey) => baseFormKey == Hazard;

        public string? Place(string receiverRefKey, string baseFormKey)
        {
            Placed.Add($"{receiverRefKey} {baseFormKey}");
            return $"t{Placed.Count}";
        }
    }

    private sealed class Mutation : IWorldMutationService
    {
        public List<string> Placed { get; } = new();

        public bool Answers { get; set; } = true;

        public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled)
        {
            Placed.Add($"{anchorRefKey} {formKey} {count} {forcePersist} {initiallyDisabled}");
            return Answers ? $"w{Placed.Count}" : null;
        }

        public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn) => true;
        public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation) => true;
        public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform) => true;
        public bool DeleteReference(string refKey) => true;
        public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation) => true;
        public bool SetLockLevel(string doorRefKey, int lockLevel) => true;
        public bool SetOpenState(string refKey, bool open, bool immediate) => true;
        public bool SetActivateTextOverride(string refKey, string? text) => true;
        public bool SetGlobalValue(string globalKey, double value) => true;
        public void PreloadTargetArea(string refKey) { }
        public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) => true;
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string form, string call, List<string> made)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "ObjectReference Function PlaceAtMe(Form akFormToPlace, int aiCount = 1, bool abForcePersist = false, bool abInitiallyDisabled = false, bool abDeleteWhenAble = true) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Form Function Thing() global native",
                "Function Made(ObjectReference value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  Form thing = Probe.Thing()\n  Probe.Made({call})\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Base.esm", Lever))));
        host.RegisterNative(new NativeId("Probe", "Thing"), _ => PapyrusValue.FromObject(new EngineObjectReference(form)));
        host.RegisterNative(new NativeId("Probe", "Made"), arguments =>
        {
            made.Add(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "none");
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate() => TestHosts.Gate((PlaceAtMeNativeAdapters.SystemKey, "APPROXIMATED"));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlaceAtMeOfAGeneralFormGoesThroughTheWorldMutationServiceWithEveryArgument(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Chair, "target.PlaceAtMe(thing, 2, true, true)", made);
        var world = new Mutation();
        var report = new PlaceAtMeNativeAdapters(host, gate, world).Bind();

        var result = Run(host);

        Assert.Equal(1, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"{Lever} {Chair} 2 True True" }, world.Placed.ToArray());
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Chair, "w1").Key }, made.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlaceAtMeDefaultsLeaveTheFlagsOffAndAZeroCountOrAnUnplacedFormAnswerNone(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Chair, "target.PlaceAtMe(thing)", made);
        var world = new Mutation { Answers = false };
        new PlaceAtMeNativeAdapters(host, gate, world).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"{Lever} {Chair} 1 False False" }, world.Placed.ToArray());
        Assert.Equal(new[] { "none" }, made.ToArray());

        var zeroMade = new List<string>();
        var zeroWorld = new Mutation();
        var zeroGate = Gate();
        var zeroHost = Host(kind, zeroGate, Chair, "target.PlaceAtMe(thing, 0)", zeroMade);
        new PlaceAtMeNativeAdapters(zeroHost, zeroGate, zeroWorld).Bind();

        Assert.True(Run(zeroHost).Completed);
        Assert.Empty(zeroWorld.Placed);
        Assert.Equal(new[] { "none" }, zeroMade.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ATokenWithNoPluginRefusesWithoutPlacingAnythingAndASupportedFormIsPlacedThroughTheWorldService(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, "NoPlugin", "target.PlaceAtMe(thing)", made);
        var world = new Mutation();
        var adapters = new PlaceAtMeNativeAdapters(host, gate, new Placer(), world);
        adapters.Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(world.Placed);
        Assert.Equal(1, adapters.Refused);

        var hazardMade = new List<string>();
        var hazardGate = Gate();
        var hazardHost = Host(kind, hazardGate, Hazard, "target.PlaceAtMe(thing, 3)", hazardMade);
        var hazardWorld = new Mutation();
        var placer = new Placer();
        new PlaceAtMeNativeAdapters(hazardHost, hazardGate, placer, hazardWorld).Bind();

        Assert.True(Run(hazardHost).Completed);
        Assert.Empty(placer.Placed);
        Assert.Equal(new[] { $"{Lever} {Hazard} 3 False False" }, hazardWorld.Placed.ToArray());
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Hazard, "w1").Key }, hazardMade.ToArray());

        var persistMade = new List<string>();
        var persistGate = Gate();
        var persistHost = Host(kind, persistGate, Hazard, "target.PlaceAtMe(thing, 1, true)", persistMade);
        var persistWorld = new Mutation();
        var persistPlacer = new Placer();
        new PlaceAtMeNativeAdapters(persistHost, persistGate, persistPlacer, persistWorld).Bind();

        Assert.True(Run(persistHost).Completed);
        Assert.Empty(persistPlacer.Placed);
        Assert.Equal(new[] { $"{Lever} {Hazard} 1 True False" }, persistWorld.Placed.ToArray());
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Hazard, "w1").Key }, persistMade.ToArray());

        var hiddenMade = new List<string>();
        var hiddenGate = Gate();
        var hiddenHost = Host(kind, hiddenGate, Hazard, "target.PlaceAtMe(thing, 1, false, true)", hiddenMade);
        var hiddenWorld = new Mutation();
        new PlaceAtMeNativeAdapters(hiddenHost, hiddenGate, new Placer(), hiddenWorld).Bind();

        Assert.True(Run(hiddenHost).Completed);
        Assert.Equal(new[] { $"{Lever} {Hazard} 1 False True" }, hiddenWorld.Placed.ToArray());
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Hazard, "w1").Key }, hiddenMade.ToArray());

        var noWorldGate = Gate();
        var noWorldHost = Host(kind, noWorldGate, Hazard, "target.PlaceAtMe(thing, 1, false, true)", new List<string>());
        var noWorldPlacer = new Placer();
        new PlaceAtMeNativeAdapters(noWorldHost, noWorldGate, noWorldPlacer).Bind();

        Assert.False(Run(noWorldHost).Completed);
        Assert.Empty(noWorldPlacer.Placed);
    }

    private sealed class SceneWorldFake : ISceneWorld
    {
        public List<string> Calls { get; } = new();

        public SpeechCompletion? SoundCompletion { get; set; }

        public bool ConditionsHold { get; set; }

        public Queue<bool> ConditionResults { get; } = new();

        public string? Actor { get; set; }

        public string? ResolveActor(string quest, int alias) => Actor;

        public SpeechResult? SpeakResult { get; set; }

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak {topic}");
            return SpeakResult ?? new SpeechResult(SpeechStatus.Spoken, 1, "");
        }

        public SpeechResult PlaySound(string context, string sound)
        {
            Calls.Add($"sound {sound}");
            return new SpeechResult(SpeechStatus.Spoken, SoundCompletion is null ? 1 : 0, "", SoundCompletion);
        }

        public OpenCommonwealth.Services.Audio.RadioBroadcaster? Broadcaster { get; set; }

        public double? RadioDistanceFo4Units { get; set; }

        public List<string> RadioSoundChecks { get; } = new();

        public SpeechResult PlayRadioSound(string context, string sound, string? radioQuest)
        {
            RadioSoundChecks.Add($"radio-sound {sound} {radioQuest}");
            if (Broadcaster is { } b)
            {
                var route = RadioDistanceFo4Units is { } distance
                    ? b.RouteAt(radioQuest, distance)
                    : b.Route(radioQuest);
                if (route != OpenCommonwealth.Services.Audio.RadioRoute.Broadcast)
                    return new SpeechResult(SpeechStatus.NoLine, 0, "untuned");
            }
            return PlaySound(context, sound);
        }

        public bool IsUntunedRadioQuest(string? quest) => Broadcaster is { } b && b.IsUntuned(quest);

        public bool IsRadioQuestTuned(string? quest) =>
            Broadcaster is { } b && b.Route(quest) == OpenCommonwealth.Services.Audio.RadioRoute.Broadcast;

        public List<(string Quest, int Stage)> StagesSet { get; } = new();

        public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions)
        {
            Calls.Add($"conditions {scene} {conditions.Count}");
            return ConditionResults.Count > 0 ? ConditionResults.Dequeue() : ConditionsHold;
        }

        public void StopSpeech(string context, string actor) { Calls.Add($"stop {context} {actor}"); SoundCompletion?.Complete(); }

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation) { }

        public bool SetStage(string quest, int stage)
        {
            StagesSet.Add((quest, stage));
            return true;
        }
    }

    [Fact]
    public void SoundOnlyRadioWaitsForCompletionAndStopsWithoutAnActor()
    {
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, null, SoundKey, null, null), 0), new List<string>())!;
        var completion = new SpeechCompletion();
        var world = new SceneWorldFake { SoundCompletion = completion };
        var runtime = Runtime(action, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(100);
        Assert.True(runtime.IsPlaying(ParentScene));
        completion.Complete();
        runtime.Tick(0);
        Assert.False(runtime.IsPlaying(ParentScene));

        world = new SceneWorldFake { SoundCompletion = new SpeechCompletion() };
        runtime = Runtime(action, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.True(runtime.Stop(ParentScene));
        Assert.True(world.SoundCompletion.Completed);
        Assert.Contains(world.Calls, call => call.StartsWith("stop "));
    }

    [Fact]
    public void SoundOnlyRadioSkipsPlaybackWhenStationIsNotTuned()
    {
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, null, SoundKey, null, null), 0), new List<string>())!;
        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Shroud", Quest, 98.5));
        var world = new SceneWorldFake { Broadcaster = broadcaster };
        var runtime = Runtime(action, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Contains($"radio-sound {SoundKey} {Quest}", world.RadioSoundChecks);
        Assert.DoesNotContain($"sound {SoundKey}", world.Calls);
        Assert.True(runtime.IsPlaying(ParentScene));
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));

        broadcaster.Tune("TX_Shroud");
        Assert.Equal(OpenCommonwealth.Services.Audio.RadioRoute.Broadcast, broadcaster.Route(Quest));
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Contains($"sound {SoundKey}", world.Calls);
    }

    [Fact]
    public void AnOffAirRadioLineHoldsItsPhaseForOneSecondButOtherMissingLinesDoNot()
    {
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, TopicKey, null, null, null), 0), new List<string>())!;
        var noLine = new SpeechResult(SpeechStatus.NoLine, 0, "radio station is not tuned");
        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Eyebot", Quest, 117.0));
        var world = new SceneWorldFake { Broadcaster = broadcaster, SpeakResult = noLine };
        var runtime = Runtime(action, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Contains($"speak {TopicKey}", world.Calls);
        runtime.Tick(0.9);
        Assert.True(runtime.IsPlaying(ParentScene));
        runtime.Tick(0.2);
        Assert.False(runtime.IsPlaying(ParentScene));

        var notRadio = new SceneWorldFake { SpeakResult = noLine };
        runtime = Runtime(action, notRadio);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.False(runtime.IsPlaying(ParentScene));
    }

    [Fact]
    public void ARepeatingNotRadioSceneHoldsInsteadOfLoopingEveryTick()
    {
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, TopicKey, null, null, null), 0), new List<string>())!;
        var world = new SceneWorldFake { SpeakResult = new SpeechResult(SpeechStatus.NoLine, 0, "quest has no radio station") };
        var def = new SceneDef(ParentScene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, new[] { action }, null, null, Flags: 0x8);
        var runtime = new SceneRuntime(key => key == ParentScene ? def : null, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.True(runtime.IsPlaying(ParentScene));
        Assert.Equal(1, world.Calls.Count(call => call == $"speak {TopicKey}"));
        runtime.Tick(0.1);
        runtime.Tick(0.5);
        Assert.Equal(1, world.Calls.Count(call => call == $"speak {TopicKey}"));
        runtime.Tick(0.5);
        Assert.Equal(2, world.Calls.Count(call => call == $"speak {TopicKey}"));
    }

    [Fact]
    public void ANamedPhaseJumpIsAppliedDuringARepeatHold()
    {
        var first = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, TopicKey, null, null, null), 0), new List<string>())!;
        var last = new SceneActionDef("Last#1", SceneActionKind.Radio, -1, 1, 1, false, "00001235:Fallout4.esm", 0);
        var world = new SceneWorldFake { SpeakResult = new SpeechResult(SpeechStatus.NoLine, 0, "quest has no radio station") };
        var def = new SceneDef(
            ParentScene,
            Quest,
            new[] { new ScenePhaseDef(0, "First", null, null), new ScenePhaseDef(1, "Last", null, null) },
            new[] { first, last },
            null,
            null,
            Flags: 0x8);
        var runtime = new SceneRuntime(key => key == ParentScene ? def : null, world);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Equal(1, world.Calls.Count(call => call == $"speak {TopicKey}"));
        Assert.Equal(1, world.Calls.Count(call => call == "speak 00001235:Fallout4.esm"));
        runtime.LineStartsScene(ParentScene, "Last");
        runtime.Tick(0.1);
        Assert.Equal(1, world.Calls.Count(call => call == $"speak {TopicKey}"));
        Assert.Equal(2, world.Calls.Count(call => call == "speak 00001235:Fallout4.esm"));
    }

    [Fact]
    public void ARepeatingTimedSceneDoesNotAddAnExtraHoldAfterItsRepeatedTimer()
    {
        var timer = new SceneActionDef("Timer#0", SceneActionKind.Timer, -1, 0, 0, false, null, 1);
        var world = new SceneWorldFake();
        var log = new List<string>();
        var def = new SceneDef(ParentScene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, new[] { timer }, null, null, Flags: 0x8);
        var runtime = new SceneRuntime(key => key == ParentScene ? def : null, world, log.Add);
        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(1);
        Assert.Equal(1, log.Count(entry => entry.Contains(" repeat", StringComparison.Ordinal)));
        runtime.Tick(1);
        Assert.Equal(2, log.Count(entry => entry.Contains(" repeat", StringComparison.Ordinal)));
        Assert.DoesNotContain(log, entry => entry.Contains("repeat-hold", StringComparison.Ordinal));
    }

    [Fact]
    public void ALoopingDialogueLineRepeatsAfterItsLoopWaitUntilThePhaseEnds()
    {
        static DialogueActionTarget Line(float? min, float? max) =>
            new(false, TopicKey, max, min, null, null, null, Array.Empty<int>(), null, null, null);
        var once = RadicleSceneSource.ReadAction(Action(SceneActionType.Dialogue, Line(3, 3), 0), new List<string>())!;
        Assert.Null(once.Loop);
        Assert.Equal((1.0, 10.0), RadicleSceneSource.ReadAction(Action(SceneActionType.Dialogue, Line(null, null), 1u << 16), new List<string>())!.Loop);
        var looping = RadicleSceneSource.ReadAction(Action(SceneActionType.Dialogue, Line(3, 3), 1u << 16), new List<string>())! with { Alias = 0 };
        Assert.Equal((3.0, 3.0), looping.Loop);
        Assert.True(looping.IgnoreForCompletion);

        var world = new SceneWorldFake { Actor = "000014:Fallout4.esm" };
        var hold = new SceneActionDef("Timer#1", SceneActionKind.Timer, -1, 0, 0, false, null, 10);
        var scene = new SceneDef(ParentScene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, new[] { looping, hold }, null, null);
        var runtime = new SceneRuntime(key => key == ParentScene ? scene : null, world);
        int Lines() => world.Calls.Count(call => call == $"speak {TopicKey}");
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Equal(1, Lines());
        runtime.Tick(1.5);
        runtime.Tick(2.9);
        Assert.Equal(1, Lines());
        runtime.Tick(0.2);
        Assert.Equal(2, Lines());
        runtime.Tick(1.1);
        runtime.Tick(3.1);
        Assert.Equal(3, Lines());
        runtime.Tick(1.3);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.Equal(3, Lines());
    }

    [Fact]
    public void UntunedRadioSceneSkipsPhaseFragmentsUntilStationIsTuned()
    {
        var fragments = new SceneFragmentsDef(
            "SF_RadioTest",
            Array.Empty<SceneFragmentProperty>(),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioTest", "Fragment_Begin"),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioTest", "Fragment_End"),
            new[] { new ScenePhaseFragmentDef(0, false, "SF_RadioTest", "Fragment_Phase_01_Begin") });
        var scene = new SceneDef(
            ParentScene,
            Quest,
            new[] { new ScenePhaseDef(0, "", null, null) },
            Array.Empty<SceneActionDef>(),
            null,
            null,
            Fragments: fragments);

        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Shroud", Quest, 98.5));
        var executed = new List<string>();
        var world = new SceneWorldFake { Broadcaster = broadcaster };
        var runtime = new SceneRuntime(
            key => key == ParentScene ? scene : null,
            world,
            runFragment: (_, _, _, script, function) =>
            {
                executed.Add($"{script}.{function}");
                return (true, "completed");
            });

        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Empty(executed);
        Assert.Contains(runtime.Trace, e => e.Kind == "fragment-skipped");

        broadcaster.Tune("TX_Shroud");
        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.Equal(
            new[] { "SF_RadioTest.Fragment_Begin", "SF_RadioTest.Fragment_Phase_01_Begin", "SF_RadioTest.Fragment_End" },
            executed);
    }

    [Fact]
    public void MultiPhaseRadioSceneReevaluatesTuningMidSceneWithoutUntunedStartupChatter()
    {
        var fragments = new SceneFragmentsDef(
            "SF_RadioMid",
            Array.Empty<SceneFragmentProperty>(),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioMid", "Fragment_Begin"),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioMid", "Fragment_End"),
            new[]
            {
                new ScenePhaseFragmentDef(0, false, "SF_RadioMid", "Fragment_Phase_01_Begin"),
                new ScenePhaseFragmentDef(0, true, "SF_RadioMid", "Fragment_Phase_01_End"),
                new ScenePhaseFragmentDef(1, false, "SF_RadioMid", "Fragment_Phase_02_Begin"),
            });
        var timer = new SceneActionDef("wait", SceneActionKind.Timer, -1, 0, 0, false, null, Seconds: 5.0);
        var radio = new SceneActionDef("broadcast", SceneActionKind.Radio, -1, 1, 1, false, null, 0, Sound: SoundKey.ToString());
        var scene = new SceneDef(
            ParentScene,
            Quest,
            new[]
            {
                new ScenePhaseDef(0, "Wait", null, null),
                new ScenePhaseDef(1, "Air", null, null),
            },
            new[] { timer, radio },
            null,
            null,
            Fragments: fragments);

        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Shroud", Quest, 98.5));
        var executed = new List<string>();
        var world = new SceneWorldFake { Broadcaster = broadcaster };
        var runtime = new SceneRuntime(
            key => key == ParentScene ? scene : null,
            world,
            runFragment: (_, _, _, script, function) =>
            {
                executed.Add($"{script}.{function}");
                return (true, "completed");
            });

        runtime.Start(ParentScene);
        runtime.Tick(0);
        Assert.True(runtime.IsPlaying(ParentScene));
        Assert.Empty(executed);
        Assert.DoesNotContain($"sound {SoundKey}", world.Calls);

        broadcaster.Tune("TX_Shroud");
        runtime.Tick(5.0);
        Assert.True(runtime.IsPlaying(ParentScene));
        Assert.Contains($"sound {SoundKey}", world.Calls);
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.Equal(
            new[] { "SF_RadioMid.Fragment_Phase_01_End", "SF_RadioMid.Fragment_Phase_02_Begin", "SF_RadioMid.Fragment_End" },
            executed);
    }

    [Fact]
    public void OffAirAndUnregisteredRadioScenesSkipFragmentsAndBeginEndStages()
    {
        var fragments = new SceneFragmentsDef(
            "SF_RadioCourser",
            Array.Empty<SceneFragmentProperty>(),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioCourser", "Fragment_Begin"),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioCourser", "Fragment_End"),
            Array.Empty<ScenePhaseFragmentDef>());
        var radio = new SceneActionDef("broadcast", SceneActionKind.Radio, -1, 0, 0, false, null, 0, Sound: SoundKey.ToString());
        var scene = new SceneDef(
            ParentScene,
            Quest,
            new[] { new ScenePhaseDef(0, "Air", StartStage: 12, CompletionStage: 15) },
            new[] { radio },
            BeginStage: 10,
            EndStage: 20,
            Fragments: fragments);

        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        var executed = new List<string>();
        var world = new SceneWorldFake { Broadcaster = broadcaster };
        var runtime = new SceneRuntime(
            key => key == ParentScene ? scene : null,
            world,
            runFragment: (_, _, _, script, function) =>
            {
                executed.Add($"{script}.{function}");
                return (true, "completed");
            });

        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.Empty(executed);
        Assert.Empty(world.StagesSet);
        Assert.Contains(runtime.Trace, e => e.Kind == "fragment-skipped");
        Assert.Contains(runtime.Trace, e => e.Kind == "stage-skipped" && e.Detail.Contains("phase completion stage"));

        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Courser", Quest, 95.0));
        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.Empty(executed);
        Assert.Empty(world.StagesSet);

        broadcaster.Tune("TX_Courser");
        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.Equal(new[] { "SF_RadioCourser.Fragment_Begin", "SF_RadioCourser.Fragment_End" }, executed);
        Assert.Equal(new[] { (Quest, 10), (Quest, 12), (Quest, 15), (Quest, 20) }, world.StagesSet);
    }

    [Fact]
    public void TunedRadioSceneOutOfSignalRangeStillRunsFragmentsAndStagesWhileMutingAudio()
    {
        var fragments = new SceneFragmentsDef(
            "SF_RadioRange",
            Array.Empty<SceneFragmentProperty>(),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioRange", "Fragment_Begin"),
            new OpenCommonwealth.Services.Papyrus.Scenes.SceneFragmentCall("SF_RadioRange", "Fragment_End"),
            Array.Empty<ScenePhaseFragmentDef>());
        var radio = new SceneActionDef("broadcast", SceneActionKind.Radio, -1, 0, 0, false, null, 0, Sound: SoundKey.ToString());
        var scene = new SceneDef(
            ParentScene,
            Quest,
            new[] { new ScenePhaseDef(0, "Air", StartStage: 12, CompletionStage: 15) },
            new[] { radio },
            BeginStage: 10,
            EndStage: 20,
            Fragments: fragments);

        var broadcaster = new OpenCommonwealth.Services.Audio.RadioBroadcaster();
        broadcaster.Register(new OpenCommonwealth.Services.Audio.RadioStationFacts("TX_Local", Quest, 95.0, MinWeakDistance: 100.0, MaxWeakDistance: 500.0));
        broadcaster.Tune("TX_Local");
        Assert.Equal(OpenCommonwealth.Services.Audio.RadioRoute.Broadcast, broadcaster.Route(Quest));
        Assert.NotEqual(OpenCommonwealth.Services.Audio.RadioRoute.Broadcast, broadcaster.RouteAt(Quest, 1000.0));

        var executed = new List<string>();
        var world = new SceneWorldFake { Broadcaster = broadcaster, RadioDistanceFo4Units = 1000.0 };
        var runtime = new SceneRuntime(
            key => key == ParentScene ? scene : null,
            world,
            runFragment: (_, _, _, script, function) =>
            {
                executed.Add($"{script}.{function}");
                return (true, "completed");
            });

        runtime.Start(ParentScene);
        runtime.Tick(0);
        runtime.Tick(1.0);
        Assert.False(runtime.IsPlaying(ParentScene));
        Assert.DoesNotContain($"sound {SoundKey}", world.Calls);
        Assert.Equal(new[] { "SF_RadioRange.Fragment_Begin", "SF_RadioRange.Fragment_End" }, executed);
        Assert.Equal(new[] { (Quest, 10), (Quest, 12), (Quest, 15), (Quest, 20) }, world.StagesSet);
    }

    private static readonly FormKey SoundKey = new("Test.esm", 0x200);
    private static readonly FormKey TopicKey = new("Test.esm", 0x201);
    private static readonly FormKey ChildKey = new("Test.esm", 0x202);
    private static readonly FormKey OtherKey = new("Test.esm", 0x203);

    private static SceneAction Action(SceneActionType type, SceneActionTarget target, uint flags = 1u << 19) =>
        new((ushort)type, null, -1, 7, flags, 0, 0, Array.Empty<ScenePayload>()) { Target = target };

    private static DialogueCondition Condition() => new(0, 0, 1, 0, 0, 0, 0, 0, 0, null, null);

    private static SceneRuntime Runtime(SceneActionDef action, SceneWorldFake world)
    {
        var parent = new SceneDef(ParentScene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, new[] { action }, null, null);
        var child = new SceneDef(ChildScene, Quest, new[] { new ScenePhaseDef(0, "", null, null) }, Array.Empty<SceneActionDef>(), null, null);
        return new SceneRuntime(key => key == ParentScene ? parent : child, world);
    }

    [Fact]
    public void ARadioActionWithOnlyASoundPlaysItDirectlyAndATopicStillSpeaks()
    {
        var refusals = new List<string>();
        var notes = new List<string>();
        var soundOnly = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, null, SoundKey, null, null)), refusals, notes: notes);

        Assert.Empty(refusals);
        Assert.Empty(notes);
        Assert.Null(soundOnly!.Target);
        Assert.Equal(SoundKey.ToString(), soundOnly.Sound);

        var world = new SceneWorldFake();
        var runtime = Runtime(soundOnly, world);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(ParentScene).Outcome);
        runtime.Tick(0);
        Assert.Equal(new[] { $"sound {SoundKey}", $"stop scene {ParentScene} action radio#7 " }, world.Calls.ToArray());
        Assert.Equal(1, runtime.ReportOf(ParentScene)!.Spoken);

        var withTopic = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, TopicKey, SoundKey, null, null)), refusals);
        Assert.Null(withTopic!.Sound);
        var topicWorld = new SceneWorldFake();
        var topicRuntime = Runtime(withTopic, topicWorld);
        topicRuntime.Start(ParentScene);
        topicRuntime.Tick(0);
        Assert.Equal(new[] { $"speak {TopicKey}", $"stop scene {ParentScene} action radio#7 " }, topicWorld.Calls.ToArray());
    }

    [Fact]
    public void ARadioActionWithNeitherTopicNorSoundIsStillRefused()
    {
        var refusals = new List<string>();
        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.Radio, new RadioActionTarget(false, null, null, null, null)), refusals);

        Assert.Null(def);
        Assert.Contains("no resolvable target", Assert.Single(refusals));
    }

    private static SceneActionDef ConditionalStart(List<string> refusals)
    {
        var entries = new[]
        {
            new SceneStartSceneEntry(ChildKey, 0, null, new[] { Condition() }),
            new SceneStartSceneEntry(OtherKey, 0, null, Array.Empty<DialogueCondition>()),
        };
        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null, entries, false)), refusals);
        return def!;
    }

    [Fact]
    public void AConditionalStartSceneEntryStartsTheSceneWhenItsConditionsHold()
    {
        var refusals = new List<string>();
        var action = ConditionalStart(refusals);
        var world = new SceneWorldFake { ConditionsHold = true };
        var runtime = Runtime(action, world);

        runtime.Start(ParentScene);
        runtime.Tick(0);

        Assert.Empty(refusals);
        Assert.Equal(new[] { $"conditions {ParentScene} 1" }, world.Calls.ToArray());
        var started = Assert.Single(runtime.Trace, entry => entry.Kind == "start-scene");
        Assert.Contains($"target={ChildKey}", started.Detail);
        Assert.Contains("Started", started.Detail);
    }

    [Fact]
    public void AConditionalStartSceneEntryFallsThroughToTheUnconditionalEntryWhenItsConditionsFail()
    {
        var refusals = new List<string>();
        var action = ConditionalStart(refusals);
        var world = new SceneWorldFake { ConditionsHold = false };
        var runtime = Runtime(action, world);

        runtime.Start(ParentScene);
        runtime.Tick(0);

        Assert.Equal(new[] { $"conditions {ParentScene} 1" }, world.Calls.ToArray());
        var started = Assert.Single(runtime.Trace, entry => entry.Kind == "start-scene");
        Assert.Contains($"target={OtherKey}", started.Detail);
        Assert.Contains("Started", started.Detail);
        Assert.DoesNotContain(ChildKey.ToString(), started.Detail);
    }

    [Fact]
    public void ConditionalEntriesAreEvaluatedInOrderUntilOneHolds()
    {
        var entries = new[]
        {
            new SceneStartSceneEntry(ChildKey, 0, null, new[] { Condition() }),
            new SceneStartSceneEntry(OtherKey, 0, null, new[] { Condition(), Condition() }),
            new SceneStartSceneEntry(ChildKey, 0, null, Array.Empty<DialogueCondition>()),
        };
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null, entries, false)), new List<string>())!;
        var world = new SceneWorldFake();
        world.ConditionResults.Enqueue(false);
        world.ConditionResults.Enqueue(true);
        var runtime = Runtime(action, world);

        runtime.Start(ParentScene);
        runtime.Tick(0);

        Assert.Equal(new[] { $"conditions {ParentScene} 1", $"conditions {ParentScene} 2" }, world.Calls);
        Assert.Contains($"target={OtherKey}", Assert.Single(runtime.Trace, entry => entry.Kind == "start-scene").Detail);
    }

    [Fact]
    public void AStartSceneWhoseOnlyEntryFailsItsConditionsStartsNothing()
    {
        var refusals = new List<string>();
        var entries = new[] { new SceneStartSceneEntry(ChildKey, 0, null, new[] { Condition() }) };
        var action = RadicleSceneSource.ReadAction(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null, entries, false)), refusals)!;
        var world = new SceneWorldFake { ConditionsHold = false };
        var runtime = Runtime(action, world);

        runtime.Start(ParentScene);
        runtime.Tick(0);

        Assert.Empty(refusals);
        Assert.Contains("no scene entry's conditions hold", Assert.Single(runtime.Trace, entry => entry.Kind == "start-scene").Detail);
    }

    [Theory]
    [InlineData(true, new[] { 0, 2 })]
    [InlineData(false, new[] { 0, 1, 2 })]
    public void AStartSceneEntryAimedAtALaterPhaseOfItsOwnSceneSkipsThereWhenItsConditionsHold(bool holds, int[] completed)
    {
        var refusals = new List<string>();
        var entries = new[] { new SceneStartSceneEntry(ChildKey, 2, null, new[] { Condition() }) };
        var skip = RadicleSceneSource.ReadAction(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null, entries, false)), refusals, self: ChildKey.ToString())!;
        var phases = Enumerable.Range(0, 3).Select(index => new ScenePhaseDef(index, "", null, null)).ToArray();
        var scene = new SceneDef(ParentScene, Quest, phases, new[] { skip }, null, null);
        var runtime = new SceneRuntime(_ => scene, new SceneWorldFake { ConditionsHold = holds });

        runtime.Start(ParentScene);
        runtime.Tick(0);

        Assert.Empty(refusals);
        Assert.Equal(completed, runtime.Trace.Where(entry => entry.Kind == "phase-complete").Select(entry => entry.Phase));
        Assert.False(runtime.IsPlaying(ParentScene));
    }

    [Fact]
    public void AStartSceneEntryAtANonzeroPhaseIsStillRefused()
    {
        var refusals = new List<string>();
        var entries = new[] { new SceneStartSceneEntry(ChildKey, 2, null, Array.Empty<DialogueCondition>()) };

        var def = RadicleSceneSource.ReadAction(Action(SceneActionType.StartScene, new StartSceneActionTarget(false, null, entries, false)), refusals);

        Assert.Null(def);
        Assert.NotEmpty(refusals);
    }
}

public sealed class DialogueSelectionRulesTests
{
    private const byte Equal = 0x00;
    private const byte NotEqual = 0x20;
    private const byte Greater = 0x40;
    private const byte GreaterOrEqual = 0x60;
    private const byte Or = 0x01;

    private static FormKey Key(uint id) => new("Fallout4.esm", id);

    private static InfoCondition Row(ushort function, FormKey? param, float comparison, byte flags = Equal, int raw = 0) =>
        new(new ConditionRule(flags, BitConverter.SingleToUInt32Bits(comparison), function, 0, 0), param, null, RawParam1: raw);

    [Theory]
    [InlineData(Equal, 0f, true)]
    [InlineData(NotEqual, 1f, true)]
    [InlineData(GreaterOrEqual, 0f, true)]
    [InlineData(Equal, 1f, false)]
    [InlineData(NotEqual, 0f, false)]
    [InlineData(Greater, 0f, false)]
    [InlineData(GreaterOrEqual, 1f, false)]
    public void ARowExcludesWhenItHoldsForANonMatch(byte flags, float comparison, bool excludes) =>
        Assert.Equal(excludes, DialogueRules.Excludes(Row(ConditionFunctions.GetIsID, Key(1), comparison, flags)));

    [Theory]
    [InlineData(ConditionFunctions.FlagUseGlobal)]
    [InlineData((byte)0x02)]
    [InlineData((byte)0x08)]
    [InlineData((byte)0x10)]
    public void ARowThatNeedsMoreContextIsNotCalledAnExclusion(byte flags) =>
        Assert.False(DialogueRules.Excludes(Row(ConditionFunctions.GetIsID, Key(1), 0f, flags)));

    private static InfoCondition IsId(FormKey who, ConditionRunOn runOn, float comparison = 1f) =>
        new(new ConditionRule(Equal, BitConverter.SingleToUInt32Bits(comparison), ConditionFunctions.GetIsID, (uint)runOn, 0), who, null);

    [Fact]
    public void OnlyAGreetingWhoseSubjectMustBeThePlayerIsSpokenByThePlayer()
    {
        var pc = Key(0x7);
        var npc = Key(0x19FD9);
        Assert.True(DialogueRules.IsPlayerSpoken(false, false, false, "GREE", [IsId(npc, ConditionRunOn.Target), IsId(pc, ConditionRunOn.Subject)], pc));
        Assert.False(DialogueRules.IsPlayerSpoken(false, false, false, "HELO", [IsId(pc, ConditionRunOn.Subject)], pc));
        Assert.False(DialogueRules.IsPlayerSpoken(false, false, false, "GREE", [IsId(pc, ConditionRunOn.Target)], pc));
        Assert.False(DialogueRules.IsPlayerSpoken(false, false, false, "GREE", [IsId(npc, ConditionRunOn.Subject)], pc));
        Assert.False(DialogueRules.IsPlayerSpoken(false, false, false, "GREE", [IsId(pc, ConditionRunOn.Subject, 0f)], pc));
        Assert.False(DialogueRules.IsPlayerSpoken(false, false, false, "GREE", [IsId(pc, ConditionRunOn.Subject)], null));
        Assert.False(DialogueRules.IsPlayerSpoken(true, false, false, "GREE", [], pc));
        Assert.True(DialogueRules.IsPlayerSpoken(true, true, false, "CUST", [], null));
        Assert.True(DialogueRules.IsPlayerSpoken(true, false, true, "CUST", [], null));
        Assert.False(DialogueRules.IsPlayerSpoken(false, true, true, "CUST", [], null));
    }

    [Fact]
    public void ANegatedAddressDoesNotMakeTheExcludedFormAnOwner()
    {
        var excluded = Row(ConditionFunctions.GetIsID, Key(1), 0f);
        var excludedList = Row(ConditionFunctions.GetIsVoiceType, Key(2), 1f, NotEqual) with { Members = [Key(3), Key(4)] };
        var wanted = Row(ConditionFunctions.GetIsRace, Key(5), 1f);

        Assert.Equal([Key(5)], DialogueRules.OwnersOf(null, [excluded, excludedList, wanted]));
        Assert.Empty(DialogueRules.OwnersOf(null, [excluded, excludedList]));
        Assert.Equal([Key(9)], DialogueRules.OwnersOf(Key(9), [excluded]));
    }

    [Fact]
    public void AReferenceRunAddressDoesNotMakeTheNamedFormAnOwner()
    {
        var pc = Key(0x7);
        var npc = Key(0x19FD9);

        Assert.Empty(DialogueRules.OwnersOf(null, [IsId(pc, ConditionRunOn.Reference)]));
        Assert.Equal([npc], DialogueRules.OwnersOf(null, [IsId(pc, ConditionRunOn.Reference), IsId(npc, ConditionRunOn.Subject)]));
    }

    [Fact]
    public void AnExcludingAddressLeavesAnAliasInfoOwnerless()
    {
        var excluded = Row(ConditionFunctions.GetIsID, Key(1), 0f);
        var alias = Row(ConditionFunctions.GetIsAliasRef, null, 1f, raw: 3);

        Assert.True(DialogueRules.KeepsOwnerless(null, [excluded, alias], true));
    }

    [Fact]
    public void AnAliasExclusionAloneDoesNotAddressAnyNpc()
    {
        var notAlias = Row(ConditionFunctions.GetIsAliasRef, null, 0f, raw: 3);
        var alias = Row(ConditionFunctions.GetIsAliasRef, null, 1f, raw: 4);

        Assert.False(DialogueRules.KeepsOwnerless(null, [notAlias], true));
        Assert.True(DialogueRules.KeepsOwnerless(null, [notAlias, alias], true));
    }

    [Fact]
    public void TheAliasPrefilterComparesThroughTheConditionRule()
    {
        var notZero = Row(ConditionFunctions.GetIsAliasRef, null, 0f, NotEqual, raw: 1);
        var either = Row(ConditionFunctions.GetIsAliasRef, null, 1f, Or, raw: 1);
        var other = Row(ConditionFunctions.GetIsAliasRef, null, 1f, raw: 2);

        Assert.True(DialogueRules.CanPassAliasConditions([notZero], _ => true));
        Assert.False(DialogueRules.CanPassAliasConditions([notZero], _ => false));
        Assert.True(DialogueRules.CanPassAliasConditions([either, other], c => c.RawParam1 == 1));
        Assert.False(DialogueRules.CanPassAliasConditions([either, other], _ => false));
    }

    [Fact]
    public void EntriesGatheredUnderSeveralOwnersReturnInRecordOrderWithoutRepeats()
    {
        var byNpc = new[] { (Order: 2, Name: "npc"), (Order: 5, Name: "shared") };
        var byVoice = new[] { (Order: 0, Name: "voice"), (Order: 5, Name: "shared") };
        var ownerless = new[] { (Order: 1, Name: "ownerless") };

        var merged = DialogueRules.InRecordOrder(byNpc.Concat(byVoice).Concat(ownerless), e => e.Order);

        Assert.Equal(["voice", "ownerless", "npc", "shared"], merged.Select(e => e.Name));
    }

    private static DialogueResponse Response(byte number) =>
        new(null, null, number, 0, 0, -1, -1, new DialogueText(Radicle.Interop.Native.NameKind.Inline, $"line {number}", 0), null, null);

    private static DialogueInfo Info(FormKey? shared, params DialogueResponse[] responses) =>
        new(null, null, null, null, null, shared, null, Key(0x10), null,
            new DialogueText(Radicle.Interop.Native.NameKind.Absent, null, 0), responses, []);

    [Fact]
    public void AnInfoWithoutResponsesSpeaksItsSharedInfoResponsesAndKeepsItsOwnFields()
    {
        var own = Info(Key(0x20));
        var stored = Info(null, Response(2), Response(5)) with { Speaker = Key(0x99) };

        var (source, spoken) = DialogueRules.WithSharedResponses("own", own, key => key == Key(0x20) ? ("shared", stored) : null);

        Assert.Equal("shared", source);
        Assert.Equal(new byte[] { 2, 5 }, spoken.Responses.Select(r => r.Number));
        Assert.Equal(Key(0x10), spoken.Speaker);
        Assert.Equal(Key(0x20), spoken.SharedInfo);
    }

    [Fact]
    public void ASharedLinesTextIsReadFromTheRecordThatStoresIt()
    {
        var stored = Info(null, Response(1));

        var (spoken, texts) = DialogueRules.ResponsesOf("own", Info(Key(0x20)), _ => ("shared", stored), (record, _) => record);

        Assert.Equal(new[] { "shared" }, texts);
        Assert.Equal(Key(0x20), spoken.SharedInfo);
        Assert.Equal(Key(0x10), spoken.Speaker);
    }

    [Fact]
    public void AnInfoWithItsOwnResponsesNeverReadsTheSharedInfo()
    {
        var own = Info(Key(0x20), Response(1));

        var (source, spoken) = DialogueRules.WithSharedResponses<string>("own", own, _ => throw new InvalidOperationException("read"));

        Assert.Equal("own", source);
        Assert.Same(own, spoken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInfoWithNothingToBorrowStaysSilent(bool linked)
    {
        var own = Info(linked ? Key(0x20) : null);

        var (source, spoken) = DialogueRules.WithSharedResponses<string>("own", own, _ => null);

        Assert.Equal("own", source);
        Assert.Empty(spoken.Responses);
    }
}

public sealed class DoorBlockActivationTests : HostFixture
{
    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TwoDoorsKeepIndependentBlocksAcrossSaveAndUnlock(HostKind kind)
    {
        const string front = "000101:House.esm";
        const string back = "000102:House.esm";
        var blocks = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        foreach (var key in new[] { front, back })
        {
            var host = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference(key)), "target.BlockActivation(True, True)");
            new ActivationNativeAdapters(host, gate, blocks.Set, blocks.IsBlocked).Bind();
            var result = Run(host);
            Assert.True(result.Completed, TestHosts.Describe(host, result));
        }

        var restored = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        restored.Apply(blocks.Sections());
        Assert.True(restored.IsBlocked(front));
        Assert.True(restored.IsBlocked(back));
        Assert.True(restored.HidesText(front));
        Assert.True(restored.HidesText(back));

        var unlock = Host(kind, gate, PapyrusValue.FromObject(new EngineObjectReference(front)), "target.BlockActivation(False)");
        new ActivationNativeAdapters(unlock, gate, restored.Set, restored.IsBlocked).Bind();
        var unlocked = Run(unlock);
        Assert.True(unlocked.Completed, TestHosts.Describe(unlock, unlocked));
        Assert.False(restored.IsBlocked(front));
        Assert.False(restored.HidesText(front));
        Assert.True(restored.IsBlocked(back));
        Assert.True(restored.HidesText(back));
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, PapyrusValue receiver, string body)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function BlockActivation(bool abBlocked = true, bool abHideActivateText = false) native\n" +
                "bool Function IsActivationBlocked() native"),
            TestHosts.Stub("ReceiverSource", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("Caller",
                "Scriptname Caller\nBool Function Run()\n  ObjectReference target = ReceiverSource.Target()\n" +
                $"  {body}\n  Return target.IsActivationBlocked()\nEndFunction\n")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => receiver);
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void QuestPropertyCanBlockAndUnblockAPlacedDoor(HostKind kind)
    {
        const string doorKey = "0478D5:Fallout4.esm";
        var bound = VmadValueBinder.Bind(PapyrusOwnerId.ForForm("0001ED:Fallout4.esm"),
            new[] { new VmadValueShape("Door", "Object", Object: doorKey) });
        var receiver = Assert.Single(bound.Properties).Value;
        var blocks = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        var dispatcher = new OpenCommonwealth.Services.Interaction.ActivationDispatcher(_ => false, blocks.IsBlocked);
        dispatcher.Register(new OpenCommonwealth.Services.Interaction.DelegateActivationHandler(_ => true,
            _ => new OpenCommonwealth.Services.Interaction.ActivationResult(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled)));
        var target = new OpenCommonwealth.Services.Interaction.ActivationTarget(doorKey, "DoorBase:Fallout4.esm", "Door", new HashSet<string>());
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Host(kind, gate, receiver, "target.BlockActivation(True, True)");
        new ActivationNativeAdapters(host, gate, blocks.Set, blocks.IsBlocked).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.True(blocks.IsBlocked(doorKey));
        Assert.True(blocks.HidesText(doorKey));
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Blocked, dispatcher.Dispatch(target).Status);

        var unblockHost = Host(kind, gate, receiver, "target.BlockActivation(False)");
        new ActivationNativeAdapters(unblockHost, gate, blocks.Set, blocks.IsBlocked).Bind();
        var unblocked = Run(unblockHost);
        Assert.True(unblocked.Completed, TestHosts.Describe(unblockHost, unblocked));
        Assert.False(unblocked.Value.Flag);
        Assert.False(blocks.IsBlocked(doorKey));
        Assert.False(blocks.HidesText(doorKey));
        Assert.Equal(OpenCommonwealth.Services.Interaction.ActivationStatus.Handled, dispatcher.Dispatch(target).Status);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void QuestAliasReceiverCanBlockAndUnblockAPlacedDoor(HostKind kind)
    {
        const string questKey = "01ED86:Fallout4.esm";
        const string doorKey = "0478D5:Fallout4.esm";
        var receiver = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(questKey, 12)));
        var blocks = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        string? ResolveAlias(string quest, int alias) => quest == questKey && alias == 12 ? doorKey : null;

        var host = Host(kind, gate, receiver, "target.BlockActivation(True, True)");
        new ActivationNativeAdapters(host, gate, blocks.Set, blocks.IsBlocked, ResolveAlias).Bind();
        var blocked = Run(host);

        Assert.True(blocked.Completed, TestHosts.Describe(host, blocked));
        Assert.True(blocked.Value.Flag);
        Assert.True(blocks.IsBlocked("000478D5:fallout4.esm"));
        Assert.True(blocks.HidesText("000478D5:fallout4.esm"));

        var unblockHost = Host(kind, gate, receiver, "target.BlockActivation(False)");
        new ActivationNativeAdapters(unblockHost, gate, blocks.Set, blocks.IsBlocked, ResolveAlias).Bind();
        var unblocked = Run(unblockHost);

        Assert.True(unblocked.Completed, TestHosts.Describe(unblockHost, unblocked));
        Assert.False(unblocked.Value.Flag);
        Assert.False(blocks.IsBlocked(doorKey));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AttachedDoorScriptCanBlockItsOwnActivationViaSelf(HostKind kind)
    {
        const string doorKey = "0478D5:Fallout4.esm";
        var blocks = new OpenCommonwealth.Services.Interaction.ActivationBlocks();
        var gate = TestHosts.Gate((ActivationNativeAdapters.SystemKey, "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function BlockActivation(bool abBlocked = true, bool abHideActivateText = false) native\n" +
                "bool Function IsActivationBlocked() native"),
            new ScriptSpec("DoorScript",
                "Scriptname DoorScript extends ObjectReference\n" +
                "Bool Function LockDoor()\n  Self.BlockActivation(True, True)\n  Return Self.IsActivationBlocked()\nEndFunction\n")));
        new ActivationNativeAdapters(host, gate, blocks.Set, blocks.IsBlocked).Bind();

        var instance = host.Attach("DoorScript", null, PapyrusOwnerId.ForPlacedReference("000478D0:Fallout4.esm", doorKey));
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "LockDoor");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.True(blocks.IsBlocked("000478D5:Fallout4.esm"));
        Assert.True(blocks.HidesText("000478D5:Fallout4.esm"));
    }
}

public sealed class FurnitureDefinitionTests
{
    private static FurnitureRecord Record(
        uint? markerFlags = null,
        IReadOnlyList<FurnitureMarkerParam>? markerParams = null,
        IReadOnlyList<FurnitureMarkerSlot>? markers = null,
        IReadOnlyList<FurnitureEntry>? entryPoints = null,
        FurnitureRecordFlag recordFlags = FurnitureRecordFlag.None) =>
        new FurnitureRecord(
            new FormKey("Fallout4.esm", 0x9A0), default, default, null,
            markerFlags, null, null, null, Array.Empty<ItemAmount>(),
            markers ?? Array.Empty<FurnitureMarkerSlot>(),
            entryPoints ?? Array.Empty<FurnitureEntry>(),
            markerParams ?? Array.Empty<FurnitureMarkerParam>(), null)
        { RecordFlagSet = recordFlags };

    private static FurnitureMarkerParam Param(FurnitureMarkerSides sides, FormKey? keyword = null) =>
        new((1f, 2f, 3f), 90f, keyword, (byte)sides);

    [Fact]
    public void OnlyTheEnabledInteractionPointsBecomeSeatsAndEachKeepsItsAnimationSidesAndKeyword()
    {
        var keyword = new FormKey("Fallout4.esm", 0x1234);
        var typed = Record(
            markerFlags: 0b101,
            markerParams: new[] { Param(FurnitureMarkerSides.Front), Param(FurnitureMarkerSides.Rear), Param(FurnitureMarkerSides.Left, keyword) },
            entryPoints: new[]
            {
                new FurnitureEntry((ushort)FurnitureAnimType.Sit, (ushort)FurnitureEntryTypes.Front),
                new FurnitureEntry((ushort)FurnitureAnimType.Lay, (ushort)FurnitureEntryTypes.Behind),
                new FurnitureEntry((ushort)FurnitureAnimType.Lean, (ushort)FurnitureEntryTypes.Left),
            });

        var definition = FurnitureDefinition.From("0009A0:Fallout4.esm", typed);

        Assert.Equal("0009A0:Fallout4.esm", definition.FormKey);
        Assert.Equal(new[] { 0, 2 }, definition.Seats.Select(seat => seat.Slot).ToArray());
        Assert.Equal(FurnitureAnimType.Sit, definition.Seats[0].Animation);
        Assert.Equal(FurnitureMarkerSides.Front, definition.Seats[0].Sides);
        Assert.Null(definition.Seats[0].Keyword);
        Assert.Equal(FurnitureAnimType.Lean, definition.Seats[1].Animation);
        Assert.Equal(FurnitureMarkerSides.Left, definition.Seats[1].Sides);
        Assert.Equal(keyword, definition.Seats[1].Keyword);
        Assert.Null(definition.Seat(1));
        Assert.Equal(2, definition.Seat(2)!.Value.Slot);
    }

    [Fact]
    public void ADisabledEntryPointRemovesThatSideFromTheSeat()
    {
        var typed = Record(
            markerFlags: 1,
            markerParams: new[] { Param(FurnitureMarkerSides.Front | FurnitureMarkerSides.Right) },
            markers: new[] { new FurnitureMarkerSlot(0, (ushort)FurnitureEntryTypes.Front) },
            entryPoints: new[] { new FurnitureEntry((ushort)FurnitureAnimType.Sit, (ushort)FurnitureEntryTypes.Front) });

        var definition = FurnitureDefinition.From("0009A0:Fallout4.esm", typed);

        Assert.Equal(FurnitureMarkerSides.Right, Assert.Single(definition.Seats).Sides);
    }

    [Fact]
    public void SleepAndPowerArmorAreReadFromTheTypedMarkersAndHeaderFlagsInsteadOfTheBytes()
    {
        var sleep = Record(markerFlags: (uint)FurnitureMarkerFlag.IsSleepFurniture | 1, markerParams: new[] { Param(FurnitureMarkerSides.Front) });
        var armor = Record(markerParams: new[] { Param(FurnitureMarkerSides.Front) }, recordFlags: FurnitureRecordFlag.PowerArmor);
        var keyword = Record(markerParams: new[] { Param(FurnitureMarkerSides.Front) });

        Assert.True(FurnitureDefinition.From("A", sleep).Sleep);
        Assert.True(FurnitureDefinition.From("A", armor).PowerArmor);
        Assert.False(FurnitureDefinition.From("A", keyword).PowerArmor);
        Assert.True(FurnitureDefinition.From("A", keyword, powerArmorKeyword: true).PowerArmor);
    }

    [Fact]
    public void ASeatThatWasNeverEnabledCannotBePlacedInto()
    {
        var definition = FurnitureDefinition.From("A", Record(markerFlags: 1, markerParams: new[] { Param(FurnitureMarkerSides.Front) }));

        Assert.Throws<ArgumentOutOfRangeException>(() => FurniturePlacement.From(definition, 3, FurnitureClipSet.None));
    }
}

public sealed class ActorFurnitureStatesTests
{
    private const string Actor = "0001D162:Fallout4.esm";
    private const string Furniture = "0009A0:Fallout4.esm";

    private static FurnitureClipSet Full() => new("EnterFromStand.hkx", "PoseA_Idle1.hkx", "ExitToStand.hkx", "QuickExitToStand.hkx");

    private static FurniturePlacement Placement(int slot = 0, FurnitureClipSet? clips = null) =>
        new(Furniture, slot, FurnitureAnimType.Sit, clips ?? Full());

    [Fact]
    public void AnActorGoesThroughEnteringInFurnitureAndExitingAndTheSlotIsFreedAtTheEnd()
    {
        var states = new ActorFurnitureStates();
        var seen = new List<FurnitureTransition>();
        states.Transitioned += seen.Add;

        Assert.True(states.TryEnter(Actor, Placement()));
        Assert.Equal(FurnitureActorState.Entering, states.StateOf(Actor));
        Assert.Equal(1, states.OccupiedSlots);
        Assert.Equal(Actor, states.OccupantOf(Furniture, 0));

        Assert.True(states.ClipFinished(Actor));
        Assert.Equal(FurnitureActorState.InFurniture, states.StateOf(Actor));
        Assert.False(states.ClipFinished(Actor));

        Assert.True(states.TryExit(Actor));
        Assert.Equal(FurnitureActorState.Exiting, states.StateOf(Actor));

        Assert.True(states.ClipFinished(Actor));
        Assert.Equal(FurnitureActorState.None, states.StateOf(Actor));
        Assert.Equal(0, states.OccupiedSlots);
        Assert.True(states.IsSlotFree(Furniture, 0));
        Assert.Equal(
            new[] { (FurnitureActorState.None, FurnitureActorState.Entering), (FurnitureActorState.Entering, FurnitureActorState.InFurniture), (FurnitureActorState.InFurniture, FurnitureActorState.Exiting), (FurnitureActorState.Exiting, FurnitureActorState.None) },
            seen.Select(transition => (transition.From, transition.To)).ToArray());
    }

    [Fact]
    public void WithoutAnEnterClipTheActorIsInFurnitureAtOnceAndWithoutAnExitClipItLeavesAtOnce()
    {
        var states = new ActorFurnitureStates();

        Assert.True(states.TryEnter(Actor, Placement(clips: new FurnitureClipSet(null, "PoseA_Idle1.hkx", null, null))));
        Assert.Equal(FurnitureActorState.InFurniture, states.StateOf(Actor));

        Assert.True(states.TryExit(Actor));
        Assert.Equal(FurnitureActorState.None, states.StateOf(Actor));
        Assert.Equal(0, states.OccupiedSlots);
    }

    [Fact]
    public void AnOccupiedSlotRefusesAnotherActorWhileTheSameActorMayNotEnterTwice()
    {
        var states = new ActorFurnitureStates();

        Assert.True(states.TryEnter(Actor, Placement()));
        Assert.False(states.TryEnter("0001D163:Fallout4.esm", Placement()));
        Assert.False(states.TryEnter(Actor, Placement(1)));
        Assert.Equal(Actor, states.OccupantOf(Furniture.ToUpperInvariant(), 0));
        Assert.True(states.TryEnter("0001D163:Fallout4.esm", Placement(1)));
        Assert.Equal(2, states.OccupiedSlots);
        Assert.Equal(2, states.Count);
    }

    [Fact]
    public void AForcedLeaveReleasesTheSlotAndClearDropsEveryActor()
    {
        var states = new ActorFurnitureStates();
        states.TryEnter(Actor, Placement());
        states.TryEnter("0001D163:Fallout4.esm", Placement(1));

        Assert.True(states.TryLeave(Actor));
        Assert.False(states.TryLeave(Actor));
        Assert.Equal(1, states.OccupiedSlots);

        states.Clear();
        Assert.Equal(0, states.Count);
        Assert.Equal(0, states.OccupiedSlots);
        Assert.Equal(FurnitureActorState.None, states.StateOf("0001D163:Fallout4.esm"));
    }

    [Fact]
    public void AnEmptyOrNegativePlacementIsRefused()
    {
        var states = new ActorFurnitureStates();

        Assert.False(states.TryEnter("", Placement()));
        Assert.False(states.TryEnter(Actor, new FurniturePlacement("", 0, FurnitureAnimType.None, Full())));
        Assert.False(states.TryEnter(Actor, Placement(-1)));
        Assert.True(states.TryEnter(Actor, Placement()));
        Assert.False(states.ClipFinished("missing"));
    }
}

public sealed class IdleMarkerRuntimeTests
{
    private const string Marker = "0001D170:Fallout4.esm";
    private const string Actor = "0001D162:Fallout4.esm";

    [Fact]
    public void AMarkerIsAvailableUntilAnActorClaimsItAndThenOccupied()
    {
        var runtime = new IdleMarkerRuntime();
        Assert.True(runtime.Register(Marker, "0001D171:Fallout4.esm", 2));

        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(Marker, 0));
        Assert.True(runtime.TryClaim(Marker, 0, Actor));
        Assert.Equal(IdleMarkerState.Occupied, runtime.StateOf(Marker, 0));
        Assert.Equal(Actor, runtime.OccupantOf(Marker, 0));
        Assert.True(runtime.TryClaim(Marker, 0, Actor));
        Assert.False(runtime.TryClaim(Marker, 0, "0001D163:Fallout4.esm"));
        Assert.Equal(1, runtime.Occupied);
    }

    [Fact]
    public void ReleaseAndReleaseActorBothReturnSlotsToAvailable()
    {
        var runtime = new IdleMarkerRuntime();
        runtime.Register(Marker, "0001D171:Fallout4.esm", 3);
        runtime.TryClaim(Marker, 0, Actor);
        runtime.TryClaim(Marker, 2, Actor);

        Assert.True(runtime.Release(Marker, 0));
        Assert.False(runtime.Release(Marker, 0));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(Marker, 0));
        Assert.Equal(1, runtime.ReleaseActor(Actor));
        Assert.Equal(0, runtime.Occupied);
    }

    [Fact]
    public void ADisabledMarkerCannotBeClaimedUntilItIsEnabledAgain()
    {
        var runtime = new IdleMarkerRuntime();
        runtime.Register(Marker, "0001D171:Fallout4.esm", 1, enabled: false);

        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(Marker, 0));
        Assert.False(runtime.TryClaim(Marker, 0, Actor));
        Assert.True(runtime.SetEnabled(Marker, 0, true));
        Assert.True(runtime.TryClaim(Marker, 0, Actor));
    }

    [Fact]
    public void AnUnknownMarkerSlotIsDisabledAndBadArgumentsAreRefused()
    {
        var runtime = new IdleMarkerRuntime();

        Assert.False(runtime.Register("", "A", 1));
        Assert.False(runtime.Register(Marker, "A", 0));
        Assert.True(runtime.Register(Marker, "A", IdleMarkerRuntime.MaxSlots + 5));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(Marker, IdleMarkerRuntime.MaxSlots));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf("missing", 0));
        Assert.False(runtime.TryClaim("missing", 0, Actor));
        Assert.False(runtime.TryClaim(Marker, -1, Actor));
        Assert.False(runtime.SetEnabled(Marker, -1, true));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(null, 0));
    }

    [Fact]
    public void RegisterFromTypedIdleMarkerRecordUsesAnimationCountOrIdleList()
    {
        var runtime = new IdleMarkerRuntime();
        var record = new IdleMarkerRecord(
            new FormKey("Fallout4.esm", 0x1D171),
            null,
            null,
            null,
            2,
            5f,
            [new FormKey("Fallout4.esm", 0x9A0)],
            []);

        Assert.True(runtime.Register(Marker, record));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(Marker, 0));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(Marker, 1));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(Marker, 2));

        var idleListRecord = new IdleMarkerRecord(
            new FormKey("Fallout4.esm", 0x1D172),
            null,
            null,
            null,
            null,
            null,
            [new FormKey("Fallout4.esm", 0x9A0), new FormKey("Fallout4.esm", 0x9A1), new FormKey("Fallout4.esm", 0x9A2)],
            []);
        const string idleListMarker = "0001D172:Fallout4.esm";
        Assert.True(runtime.Register(idleListMarker, idleListRecord));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(idleListMarker, 0));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(idleListMarker, 2));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(idleListMarker, 3));

        var emptyRecord = new IdleMarkerRecord(
            new FormKey("Fallout4.esm", 0x1D173),
            null,
            null,
            null,
            null,
            null,
            [],
            []);
        const string emptyMarker = "0001D173:Fallout4.esm";
        Assert.True(runtime.Register(emptyMarker, emptyRecord));
        Assert.Equal(IdleMarkerState.Available, runtime.StateOf(emptyMarker, 0));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf(emptyMarker, 1));
    }
}

public sealed class PlayIdleWithTargetTests : HostFixture
{
    private const string Companion = "0001D162:Fallout4.esm";
    private const string Idle = "0A7D40:Fallout4.esm";
    private const string Target = "0009A0:Fallout4.esm";

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string body, List<string> done)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Actor", null, "bool Function PlayIdleWithTarget(Form akIdle, ObjectReference akTarget) native"),
            TestHosts.Stub("Probe", null,
                "Actor Function Companion() global native",
                "Form Function IdleForm() global native",
                "ObjectReference Function Target() global native",
                "Function Done(string asWhat) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Companion"), _ => PapyrusValue.FromObject(new EngineObjectReference(Companion) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "IdleForm"), _ => PapyrusValue.FromObject(new EngineObjectReference(Idle) { ScriptType = "Form" }));
        host.RegisterNative(new NativeId("Probe", "Target"), _ => PapyrusValue.FromObject(new EngineObjectReference(Target) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Done"), arguments => { done.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });
        return host;
    }

    private static EvidenceGate Gate() => TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private List<string> RunWithTarget(HostKind kind, Func<string, string, string, bool>? playIdleWithTarget, out List<string> logged, string idle = "Probe.IdleForm()", string target = "Probe.Target()")
    {
        var done = new List<string>();
        var lines = logged = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate,
            $"  if Probe.Companion().PlayIdleWithTarget({idle}, {target})\n    Probe.Done(\"played\")\n  else\n    Probe.Done(\"not played\")\n  endif",
            done);
        new ChargenNativeAdapters(host, gate, (_, _, _) => false, lines.Add, playIdleWithTarget: playIdleWithTarget).Bind();

        Assert.True(Run(host).Completed);
        return done;
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void TheActorIdleAndTargetReachTheAnimationHostAndItsAnswerIsReturned(HostKind kind)
    {
        var calls = new List<(string Actor, string Idle, string Target)>();
        var done = RunWithTarget(kind, (actor, idle, target) => { calls.Add((actor, idle, target)); return true; }, out _);

        Assert.Equal(new[] { "played" }, done);
        Assert.Equal(new[] { (Companion, Idle, Target) }, calls.ToArray());
        Assert.Equal(new[] { "not played" }, RunWithTarget(kind, (_, _, _) => false, out _));
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void WithoutAHostOrATargetTheNativeAnswersFalseAndSaysWhy(HostKind kind)
    {
        Assert.Equal(new[] { "not played" }, RunWithTarget(kind, null, out var silent));
        Assert.Contains(silent, line => line.Contains("no animation host configured") && line.Contains(Idle) && line.Contains(Target));

        var calls = 0;
        Assert.Equal(new[] { "not played" }, RunWithTarget(kind, (_, _, _) => { calls++; return true; }, out var noTarget, target: "None"));
        Assert.Equal(0, calls);
        Assert.Contains(noTarget, line => line.Contains("no target was given"));

        Assert.Equal(new[] { "not played" }, RunWithTarget(kind, (_, _, _) => { calls++; return true; }, out var noIdle, idle: "None"));
        Assert.Equal(0, calls);
        Assert.Contains(noIdle, line => line.Contains("no idle was given"));
    }
}

public sealed class AnimationEventRoutingTests : HostFixture
{
    private const string Actor = "0001D162:Fallout4.esm";

    [Fact]
    public void ARouterEventReachesTheScriptThatRegisteredForThatSenderAndEvent()
    {
        var gate = TestHosts.Gate(
            (ReferenceAnimationNativeAdapters.SystemKey, "APPROXIMATED"),
            (ReferenceAnimationEventNativeAdapters.RegisterFamily.Key, "APPROXIMATED"),
            (ReferenceAnimationEventNativeAdapters.UnregisterFamily.Key, "APPROXIMATED"));
        var heard = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "bool Function RegisterForAnimationEvent(ObjectReference akSender, string asEventName) native",
                "Function UnregisterForAnimationEvent(ObjectReference akSender, string asEventName) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Self() global native", "Function Heard(string value) global native"),
            new ScriptSpec("SelfListener",
                "Scriptname SelfListener extends ObjectReference\n" +
                "Function Listen()\n  RegisterForAnimationEvent(Self, \"Latch\")\nEndFunction\n" +
                "Event OnAnimationEvent(ObjectReference akSource, string asEventName)\n  Probe.Heard(asEventName)\nEndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Heard"), arguments => { heard.Add(arguments[0].Text ?? ""); return PapyrusValue.None; });

        var animations = new ReferenceAnimations(new NoClips());
        new ReferenceAnimationEventNativeAdapters(host, gate, animations).Bind();
        var router = new AnimationEventRouter();
        router.Add(new PapyrusAnimationConsumer(animations));
        var listener = host.Attach("SelfListener", owner: PapyrusOwnerId.ForPlacedReference("0001D162:Fallout4.esm", Actor));
        Assert.True(host.Initialize(listener).Completed);
        Assert.True(host.RunEvent(listener, "Listen").Completed);

        Assert.True(router.Dispatch(Actor, "Latch"));
        Assert.Empty(heard);
        Assert.Equal(1, animations.Deliver(host, 0.0));
        Assert.Equal(new[] { "Latch" }, heard.ToArray());

        Assert.False(router.Dispatch("", "Latch"));
        Assert.False(router.Dispatch(Actor, ""));
    }

    private sealed class NoClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;
    }
}

public sealed class InteractionRecordAdapterTests
{
    [Fact]
    public void DefaultRolesPreserveCaseAndNullEntries()
    {
        var key = new Radicle.Interop.FormKey("Base.esm", 0x123);
        var manager = new Radicle.Interop.DefaultObjectManagerRecord(key,
        [new Radicle.Interop.DefaultObjectEntry("PLYT", key), new Radicle.Interop.DefaultObjectEntry("NULL", null)]);
        var roles = new DefaultObjectRoles(() => manager);
        Assert.Equal(key, roles.Find("PLYT"));
        Assert.Null(roles.Find("plyt"));
        Assert.Null(roles.Find("NULL"));
        Assert.Null(new DefaultObjectRoles(() => null).Find("PLYT"));
    }

    [Fact]
    public void IdleRecordAdapterRegistersOnlyResolvedMarkers()
    {
        var runtime = new IdleMarkerRuntime();
        var record = new Radicle.Interop.IdleMarkerRecord(new Radicle.Interop.FormKey("Base.esm", 0x123),
            null, null, null, 2, null, [], []);
        var adapter = new IdleMarkerRecords(runtime, key => key == "ref" ? record : null);
        Assert.False(adapter.Register("missing"));
        Assert.True(adapter.Register("ref", false));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf("ref", 0));
        Assert.True(runtime.SetEnabled("ref", 1, true));
        Assert.True(runtime.TryClaim("ref", 1, "actor"));
        Assert.True(adapter.Register("ref"));
        Assert.Equal(IdleMarkerState.Occupied, runtime.StateOf("ref", 1));
        Assert.Equal(IdleMarkerState.Disabled, runtime.StateOf("ref", 2));
    }
}

public sealed class PackageOverrideTests
{
    private const string Walker = "A2:Test.esm";

    [Fact]
    public void TheNewestOverrideWinsAndEndingItBringsBackTheOneUnderIt()
    {
        var book = new PackageOverrideBook<string>();
        book.Begin("a", "P1", "one");
        book.Begin("a", "P2", "two");

        Assert.Equal("two", book.Of("a"));
        Assert.True(book.End("a", "P2"));
        Assert.Equal("one", book.Of("a"));
        Assert.True(book.End("a", "P1"));
        Assert.Null(book.Of("a"));
        Assert.False(book.End("a", "P1"));
        Assert.Equal(0, book.Count);
    }

    [Fact]
    public void BeginningTheSamePackageAgainKeepsDistinctEntriesAndEveryChangeMovesTheRevision()
    {
        var book = new PackageOverrideBook<string>();
        var start = book.Revision;
        book.Begin("a", "P1", "one");
        book.Begin("a", "P1", "one");
        Assert.Equal(2, book.Count);
        Assert.Equal(start + 2, book.Revision);
        book.End("a", "missing");
        Assert.Equal(start + 2, book.Revision);
        book.Clear();
        Assert.Equal(start + 3, book.Revision);
        book.Clear();
        Assert.Equal(start + 3, book.Revision);
        Assert.Null(book.Of("a"));
    }

    [Fact]
    public void EndingOneInvocationDoesNotReleaseAnotherOfTheSamePackage()
    {
        var book = new PackageOverrideBook<string>();
        var first = book.Begin("a", "P1", "first");
        var second = book.Begin("a", "P1", "second");

        Assert.True(book.End(first));
        Assert.Same(second, book.InvocationOf("a"));
        Assert.Equal("second", book.Of("a"));
        Assert.False(book.End(first));
        Assert.True(book.End(second));
        Assert.Null(book.Of("a"));
    }

    [Fact]
    public void RereadingAnOverrideTakesTheFreshBranchAndKeepsTheLastOneWhenUnreadable()
    {
        var book = new PackageOverrideBook<string>();
        var invocation = book.Begin("a", "P1", "sit");
        var revision = book.Revision;

        Assert.Equal("travel", book.Reread("a", token => token.Package == "P1" ? "travel" : null));
        Assert.Equal("travel", invocation.Value);
        Assert.Equal("travel", book.Reread("a", _ => null));
        Assert.Null(book.Reread("b", _ => "never"));
        Assert.Equal(revision, book.Revision);
    }

    [Fact]
    public void AnActorWithoutAnOverrideHasNone()
    {
        var book = new PackageOverrideBook<string>();
        book.Begin("a", "P1", "one");

        Assert.Null(book.Of("b"));
    }

    [Fact]
    public void ASceneForcesItsPackageOnTheActorWhileTheActionRunsAndReleasesItWhenTheSceneEnds()
    {
        var game = new SceneSaveLoadTests.Game();
        game.Machine.Apply(SceneSaveLoadTests.Quest, OpenCommonwealth.Services.Papyrus.Quest.QuestNative.SetStage, 5);
        game.Scenes.Start(SceneSaveLoadTests.SceneKey);
        game.Run(0.5);

        Assert.Equal("Pkg", game.World.Overrides.Of(Walker));
        Assert.Null(game.World.Overrides.Of("A1:Test.esm"));

        game.Run(10);

        Assert.False(game.Scenes.IsPlaying(SceneSaveLoadTests.SceneKey));
        Assert.Null(game.World.Overrides.Of(Walker));
    }

    [Fact]
    public void CancellingTheSceneReleasesTheForcedPackage()
    {
        var game = new SceneSaveLoadTests.Game();
        game.Scenes.Start(SceneSaveLoadTests.SceneKey);
        game.Run(0.5);
        Assert.Equal("Pkg", game.World.Overrides.Of(Walker));

        game.Scenes.StopAll();

        Assert.Null(game.World.Overrides.Of(Walker));
    }

    [Fact]
    public void ALoadDropsTheForcedPackageAndAResumedSceneForcesItAgainOnce()
    {
        var before = new SceneSaveLoadTests.Game();
        before.Machine.Apply(SceneSaveLoadTests.Quest, OpenCommonwealth.Services.Papyrus.Quest.QuestNative.SetStage, 5);
        before.Scenes.Start(SceneSaveLoadTests.SceneKey);
        before.Run(1.5);
        var save = before.Save();

        var after = new SceneSaveLoadTests.Game();
        after.World.Overrides.Begin(Walker, "Stale", "Stale");
        after.Load(save);

        Assert.Null(after.World.Overrides.Of(Walker));
        after.Run(0.5);
        Assert.Equal("Pkg", after.World.Overrides.Of(Walker));
        Assert.Equal(1, after.World.Overrides.Count);

        after.Load(save);
        Assert.Null(after.World.Overrides.Of(Walker));
        after.Run(0.5);
        Assert.Equal(1, after.World.Overrides.Count);
    }

    [Fact]
    public void ASceneParkedByALeftCellReleasesTheForcedPackage()
    {
        var game = new SceneSaveLoadTests.Game();
        game.Scenes.Start(SceneSaveLoadTests.SceneKey);
        game.Run(0.5);
        var state = game.Scenes.Capture().Single();

        Assert.True(game.Scenes.Stop(state.Scene));

        Assert.Null(game.World.Overrides.Of(Walker));
        game.Resumes.Enqueue(new[] { state });
        game.Run(0.5);
        Assert.Equal("Pkg", game.World.Overrides.Of(Walker));
    }
}

public sealed class PackageTreeTravelTests
{
    private static PackageProcedureNode Leaf(byte[] bindings, BehaviorCondition[]? conditions = null) =>
        new(true, "Travel", (uint)(conditions?.Length ?? 0), 0, null, 0, 0, Array.Empty<nuint>(),
            PackageBranchType.Procedure, null, null, bindings, conditions ?? Array.Empty<BehaviorCondition>());

    private static PackageProcedureInput Input(byte id, PackageLocation location) =>
        new("Location", 0, 0, id, "PLDT", 0, PackageInputValueKind.Location, false, 0, 0, 0,
            null, null, null, location, null, null, false);

    private static PackageProcedureTree Tree(PackageProcedureNode node, params PackageProcedureInput[] inputs) =>
        new(true, 0, 0, null, inputs, new[] { node }, 3, null, false);

    [Fact]
    public void TemplateResolutionUsesRecordsWithoutLoadedCells()
    {
        var key = new FormKey("Test.esm", 0x800);
        var template = new FormKey("Test.esm", 0x801);
        var defaultLocation = new PackageLocation(8, 0, 0, 32, null, new FormKey("Test.esm", 0x810));
        var overrideLocation = new PackageLocation(9, 0, 0, 64, null, new FormKey("Test.esm", 0x811));
        var baseTree = Tree(Leaf(new byte[] { 7 }), Input(7, defaultLocation) with { DisplayName = "Destination", InputFlags = 2 });
        var instance = Tree(Leaf(new byte[] { 1 }), Input(7, overrideLocation)) with { TemplatePackage = template };
        var resolved = PackageTemplateRouting.Resolve(key, instance, requested => requested == template ? (true, baseTree) : null);
        Assert.True(resolved.ResolvedFromTemplate);
        Assert.Equal(overrideLocation, PackageTreeTravel.Destination(resolved));
        Assert.Equal("Destination", resolved.Inputs[0].DisplayName);
        Assert.Equal(2u, resolved.Inputs[0].InputFlags);
        Assert.False(resolved.Inputs[0].FromTemplate);
        var inherited = PackageTemplateRouting.Resolve(key, instance with { Inputs = Array.Empty<PackageProcedureInput>() }, _ => (true, baseTree));
        Assert.True(inherited.Inputs[0].FromTemplate);
        Assert.Equal((nuint)0, inherited.Inputs[0].Location!.SubrecordIndex);
    }

    [Fact]
    public void InvalidTemplatesStayUnresolved()
    {
        var key = new FormKey("Test.esm", 0x800);
        var template = new FormKey("Test.esm", 0x801);
        var instance = Tree(Leaf(new byte[] { 1 })) with { TemplatePackage = template };
        Assert.Same(instance, PackageTemplateRouting.Resolve(key, instance, _ => null));
        Assert.Same(instance, PackageTemplateRouting.Resolve(key, instance, _ => (false, instance)));
        Assert.Same(instance, PackageTemplateRouting.Resolve(key, instance, _ => (true, instance with { Version = 4 })));
        var self = instance with { TemplatePackage = key };
        Assert.Same(self, PackageTemplateRouting.Resolve(key, self, _ => throw new Exception()));
    }

    [Fact]
    public void DestinationUsesBindingIdRatherThanInputPosition()
    {
        var first = new PackageLocation(0, 0, 0, 32, null, new FormKey("Test.esm", 0x810));
        var chosen = new PackageLocation(0, 0, 0, 64, null, new FormKey("Test.esm", 0x811));
        Assert.Equal(chosen, PackageTreeTravel.Destination(Tree(Leaf(new byte[] { 7 }), Input(1, first), Input(7, chosen))));
    }

    [Fact]
    public void MissingUnboundOrDuplicateInputsDoNotResolve()
    {
        var location = new PackageLocation(0, 0, 0, 32, null, null);
        Assert.Null(PackageTreeTravel.Destination(Tree(Leaf(new byte[] { 0xff }), Input(1, location))));
        Assert.Null(PackageTreeTravel.Destination(Tree(Leaf(new byte[] { 7 }), Input(1, location))));
        Assert.Null(PackageTreeTravel.Destination(Tree(Leaf(new byte[] { 7 }), Input(7, location), Input(7, location))));
    }

    [Fact]
    public void ConditionalAndUnresolvedTemplateTreesAreNotEligibleForBoundDestination()
    {
        var location = new PackageLocation(0, 0, 0, 32, null, null);
        var condition = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var tree = Tree(Leaf(new byte[] { 1 }), Input(1, location));
        Assert.Null(PackageTreeTravel.Destination(Tree(Leaf(new byte[] { 1 }, new[] { condition }), Input(1, location))));
        Assert.Null(PackageTreeTravel.Destination(tree with { TemplatePackage = new FormKey("Test.esm", 0x800) }));
        Assert.Equal(location, PackageTreeTravel.Destination(tree with { TemplatePackage = new FormKey("Test.esm", 0x800), ResolvedFromTemplate = true }));
        Assert.Null(PackageTreeTravel.Destination(tree with { Nodes = new[] { Leaf(new byte[] { 1 }), Leaf(new byte[] { 1 }) } }));
    }
    [Fact]
    public void SingleLeafConditionsMustBeTrueAndComplete()
    {
        var row = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var leaf = Leaf(new byte[] { 1 }, new[] { row });
        var tree = Tree(leaf);
        Assert.Same(leaf, PackageTreeConditions.EligibleSingleLeaf(tree, _ => RuleVerdict.True));
        Assert.Null(PackageTreeConditions.EligibleSingleLeaf(tree, _ => RuleVerdict.False));
        Assert.Null(PackageTreeConditions.EligibleSingleLeaf(tree, _ => RuleVerdict.Unevaluable));
        Assert.Null(PackageTreeConditions.EligibleSingleLeaf(Tree(leaf with { ConditionCount = 2 }), _ => RuleVerdict.True));
        Assert.Null(PackageTreeConditions.EligibleSingleLeaf(tree with { Nodes = new[] { leaf, leaf } }, _ => RuleVerdict.True));
    }

    [Fact]
    public void EligibleConditionalTravelUsesItsBinding()
    {
        var row = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var location = new PackageLocation(0, 0, 0, 32, null, null);
        var leaf = Leaf(new byte[] { 7 }, new[] { row });
        var tree = Tree(leaf, Input(7, location));
        var selected = PackageTreeConditions.EligibleSingleLeaf(tree, _ => RuleVerdict.True);
        Assert.Equal(location, PackageTreeTravel.Destination(tree, selected));
        Assert.Null(PackageTreeTravel.Destination(tree, PackageTreeConditions.EligibleSingleLeaf(tree, _ => RuleVerdict.False)));
    }
    [Fact]
    public void MultiNodeAndForcedTreesUseLegacyFallback()
    {
        var row = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var leaf = Leaf(new byte[] { 1 }, new[] { row });
        Assert.True(PackageTreeConditions.SelectLeaf(Tree(leaf) with { Nodes = new[] { leaf, leaf } }, false, _ => RuleVerdict.False).Legacy);
        Assert.True(PackageTreeConditions.SelectLeaf(Tree(leaf), true, _ => RuleVerdict.False).Legacy);
        Assert.False(PackageTreeConditions.SelectLeaf(Tree(leaf), false, _ => RuleVerdict.False).Legacy);
    }

    [Fact]
    public void ConditionalTravelGuardRejectsMissingBindingButAllowsResolvedBinding()
    {
        var row = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var leaf = Leaf(new byte[] { 7 }, new[] { row });
        var location = new PackageLocation(0, 0, 0, 32, null, new FormKey("Test.esm", 0x811));
        var missing = Tree(leaf);
        var selected = PackageTreeConditions.EligibleSingleLeaf(missing, _ => RuleVerdict.True);
        var missingDestination = PackageTreeTravel.Destination(missing, selected);
        Assert.Null(missingDestination);
        Assert.True(PackageTreeConditions.MissingConditionalTravelDestination(selected, missingDestination is not null));
        var resolved = Tree(leaf, Input(7, location));
        var destination = PackageTreeTravel.Destination(resolved, selected);
        Assert.Equal(location, destination);
        Assert.False(PackageTreeConditions.MissingConditionalTravelDestination(selected, destination is not null));
        Assert.True(PackageTreeConditions.MissingConditionalTravelDestination(selected, false));
        Assert.False(PackageTreeConditions.MissingConditionalTravelDestination(null, false));
    }

    [Fact]
    public void ConditionalTravelRequiresResolvedDestination()
    {
        var row = new BehaviorCondition(0, 0, 14, 0, 0, 0, 0, 0, 0, null, null);
        var leaf = Leaf(new byte[] { 1 }, new[] { row });
        Assert.True(PackageTreeConditions.MissingConditionalTravelDestination(leaf, false));
        Assert.False(PackageTreeConditions.MissingConditionalTravelDestination(leaf, true));
        Assert.False(PackageTreeConditions.MissingConditionalTravelDestination(Leaf(new byte[] { 1 }), false));
    }
}

public sealed class GameCalendarTests
{
    private static readonly Dictionary<string, double> Fallout4Globals = new()
    {
        [GameCalendar.YearId] = 287, [GameCalendar.MonthId] = 10, [GameCalendar.DayId] = 23,
        [GameCalendar.HourId] = 11, [GameCalendar.DaysPassedId] = 1, [GameCalendar.TimeScaleId] = 20,
    };

    private static Dictionary<string, byte[]> ClockSection(double hours, string epoch = "2287-10-23", string extra = "") =>
        new() { [GameClockSave.SectionName] = Encoding.UTF8.GetBytes($"{{\"Version\":1,\"Epoch\":\"{epoch}\",\"Hours\":{hours},\"TimeScale\":20{extra}}}") };

    private static Dictionary<string, byte[]> CalendarSection(string row) =>
        new() { [GameCalendar.SectionName] = Encoding.UTF8.GetBytes($"{{\"version\":1,\"epoch\":\"2287-10-23\",\"timescale\":20,{row}}}") };

    [Fact]
    public void ANewGamePublishesExactlyTheRecordValuesOfItsClockGlobals()
    {
        var start = GameCalendar.ReadStart(id => Fallout4Globals.TryGetValue(id, out var value) ? value : null);
        Assert.Empty(start.Missing);
        var calendar = GameCalendar.Following(new GameClock(start.Epoch, start.Hour!.Value, start.DaysPassed) { TimeScale = start.TimeScale!.Value });

        Assert.Equal(new DateOnly(2287, 10, 23), calendar.Date);
        var published = new Dictionary<string, double>();
        Assert.Equal(6, calendar.Publish((id, value) => published[id] = value));
        foreach (var id in GameCalendar.GlobalIds) Assert.True(Fallout4Globals.TryGetValue(id, out var expected) && expected == published[id], id);
    }

    [Fact]
    public void MissingOrUnusableGlobalsAreNamedAndGetNoStandInValue()
    {
        var start = GameCalendar.ReadStart(id => id switch
        {
            GameCalendar.MonthId => 13,
            GameCalendar.HourId => 30,
            GameCalendar.TimeScaleId => double.NaN,
            GameCalendar.DaysPassedId => 4000000,
            GameCalendar.YearId => null,
            _ => Fallout4Globals[id],
        });

        Assert.Null(start.Epoch);
        Assert.Null(start.Hour);
        Assert.Null(start.TimeScale);
        Assert.Null(start.DaysPassed);
        Assert.Equal(GameCalendar.GlobalIds.OrderBy(id => id), start.Missing.OrderBy(id => id));
        Assert.Null(GameCalendar.EpochOf(287, 2, 30));
        Assert.Equal(new DateOnly(2287, 2, 28), GameCalendar.EpochOf(287, 2, 28));
        foreach (var days in new[] { 730585.0, DateOnly.MaxValue.DayNumber })
        {
            var records = new Dictionary<string, double>(Fallout4Globals) { [GameCalendar.YearId] = 2001, [GameCalendar.MonthId] = 1, [GameCalendar.DayId] = 1, [GameCalendar.DaysPassedId] = days };
            Assert.Equal(days, GameCalendar.ReadStart(id => records[id]).DaysPassed);
        }
    }

    [Theory]
    [InlineData(0.5, 0, 6)]
    [InlineData(1.0, 1, 0)]
    [InlineData(1.9, 1, 0)]
    [InlineData(7.0, 0, 6)]
    [InlineData(7.4, 0, 6)]
    [InlineData(1.9999999999999998, 2, 1)]
    public void TheWeekdayCountsDaysPassedAndIgnoresTheCalendarDate(double daysPassed, int weekday, int previous)
    {
        foreach (var date in new[] { new DateOnly(2287, 10, 23), new DateOnly(2287, 10, 25) })
        {
            var clock = new GameClock(date, 11.0, daysPassed);
            Assert.Equal(weekday, clock.Weekday);
            Assert.Equal(previous, clock.PreviousWeekday);
        }
    }

    [Theory]
    [InlineData(-1.0, 2287, false)]
    [InlineData(3652058.0, 2287, false)]
    [InlineData(3652059.0, 2287, false)]
    [InlineData(3000000000.0, 2287, false)]
    [InlineData(730585.0, 2300, true)]
    public void AClockOnlyAdoptsAStartingDaysPassedThatFitsItsEpoch(double daysPassed, int year, bool adopted)
    {
        var clock = new GameClock(new DateOnly(year, 1, 1), 11.0, daysPassed);

        Assert.Equal(adopted ? daysPassed : 11.0 / 24.0, clock.DaysPassed, 9);
    }

    [Fact]
    public void DaysPassedAdvancesFromTheRecordValueUntilTheCalendarEnds()
    {
        var clock = new GameClock(new DateOnly(2287, 10, 23), 11.0, 1.0);
        clock.PassHours(24);
        Assert.Equal(2.0, clock.DaysPassed, 9);
        Assert.Equal(35.0, clock.TotalHours, 9);

        var last = new GameClock(new DateOnly(9999, 12, 30), 0.0, DateOnly.MaxValue.DayNumber - 1.0);
        last.PassHours(24);
        Assert.Equal(DateOnly.MaxValue.DayNumber, last.DaysPassed, 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => last.PassHours(1));
    }

    [Fact]
    public void ASavedClockKeepsItsDaysPassedAndAnOlderSaveKeepsItsStoredValues()
    {
        var saved = new GameClock(new DateOnly(2287, 10, 23), 11.0, 1.0);
        saved.PassHours(36);
        var loaded = new GameClock(new DateOnly(2287, 10, 20), 11.0, 1.0);
        GameClockSave.Restore(loaded, GameClockSave.Read(GameClockSave.Sections(saved))!.Value);
        Assert.Equal(saved.DaysPassed, loaded.DaysPassed, 9);
        Assert.Equal(saved.Date, loaded.Date);

        GameClockSave.Restore(loaded, GameClockSave.Read(ClockSection(12))!.Value);
        Assert.Equal(0.5, loaded.DaysPassed, 9);
        Assert.Equal(new DateOnly(2287, 10, 23), loaded.Date);
        foreach (var days in new[] { "-1", "4000000" })
            Assert.Throws<FormatException>(() => GameClockSave.Read(ClockSection(12, extra: $",\"DaysPassed\":{days}")));
    }

    [Fact]
    public void ALiveClockAtTheLastDayStaysInsideTheRangeSaveRestores()
    {
        var clock = new GameClock(DateOnly.MaxValue, 11.0, DateOnly.MaxValue.DayNumber);

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.PassHours(1));
        Assert.Equal(LiveTimeSkip.ClockRefusal, LiveTimeSkip.TryPass(() => clock.PassHours(1)));
        clock.Advance(3600.0);
        Assert.False(clock.Scrub(1.0));
        Assert.Equal(11.0, clock.TotalHours, 9);
        Assert.Equal(DateOnly.MaxValue.DayNumber, clock.DaysPassed, 9);
        Assert.Equal(DateOnly.MaxValue.DayNumber, GameClockSave.Read(GameClockSave.Sections(clock))!.Value.DaysPassed, 9);

        Assert.True(clock.Scrub(-1.0));
        Assert.Equal(10.0, clock.TotalHours, 9);
        Assert.Equal(DateOnly.MaxValue.DayNumber - 1.0 / 24.0, clock.DaysPassed, 9);
        Assert.Null(LiveTimeSkip.TryPass(() => clock.PassHours(1)));
        Assert.Equal(11.0, clock.TotalHours, 9);
    }

    [Fact]
    public void ALegacyClockWithoutDaysPassedIsRangeCheckedLikeAStoredValue()
    {
        Assert.Equal(DateOnly.MaxValue.DayNumber - 0.5, GameClockSave.Read(ClockSection(87649380, "0001-01-01"))!.Value.DaysPassed, 9);

        var read = GameClockSave.Read(ClockSection(87649404, "0001-01-01"))!.Value;
        Assert.Equal(DateOnly.MaxValue.DayNumber, read.DaysPassed, 9);
        var loaded = new GameClock(new DateOnly(1, 1, 1), 0.0);
        GameClockSave.Restore(loaded, read);
        Assert.Equal(DateOnly.MaxValue.DayNumber, GameClockSave.Read(GameClockSave.Sections(loaded))!.Value.DaysPassed, 9);

        Assert.Throws<FormatException>(() => GameClockSave.Read(ClockSection(87649428, "0001-01-01")));
    }

    [Fact]
    public void ALiveClockAndItsCalendarRefuseAMoveThatItsSavedStateWouldNotLoad()
    {
        var epoch = new DateOnly(2287, 10, 23);
        var clock = new GameClock(epoch, 11.0);
        clock.RestoreState(11.0, 1.0, epoch.DayNumber + 5.0);
        var calendar = GameCalendar.Following(clock);

        Assert.False(clock.Scrub(1.0));
        Assert.Equal(11.0, clock.TotalHours, 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.PassHours(1));
        Assert.False(calendar.Skip(1.0));
        Assert.Equal(11.0, calendar.TotalHours, 9);
    }

    [Fact]
    public void ACalendarFollowsAClockRestoredBeforeItsEpochLikeTheClock()
    {
        var epoch = new DateOnly(2287, 10, 24);
        var clock = new GameClock(epoch, 10.0);
        GameClockSave.Restore(clock, (new DateOnly(2287, 10, 23), 10.0, 1.0, 1.0));
        Assert.Equal(-14.0, clock.TotalHours, 9);
        var calendar = GameCalendar.Following(clock);

        Assert.True(calendar.Skip(1.0));
        Assert.Equal(-13.0, calendar.TotalHours, 9);
        Assert.Equal(new DateOnly(2287, 10, 23), calendar.Date);
        Assert.Throws<ArgumentOutOfRangeException>(() => calendar.Skip(-1.0));

        var restored = new GameCalendar(epoch, 10.0, 6.0);
        restored.Apply(calendar.Sections());
        Assert.Equal(-13.0, restored.TotalHours, 9);
        Assert.Equal(calendar.DaysPassed, restored.DaysPassed, 9);
    }

    [Fact]
    public void EveryAcceptedLiveMoveAtTheBoundIsSavedAndReadBack()
    {
        var epoch = new DateOnly(2287, 10, 23);
        var clock = new GameClock(epoch, 7.2, epoch.DayNumber + 0.3);
        var accepted = 0;

        for (var step = 0; step < 200; step++)
        {
            if (clock.Scrub(0.37)) accepted++;
            Assert.Equal(clock.TotalHours, GameClockSave.Read(GameClockSave.Sections(clock))!.Value.Hours, 9);
        }

        Assert.Equal(200, accepted);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(3000000000.0)]
    public void ACalendarRejectsAStartingDaysPassedOutsideItsRange(double daysPassed)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameCalendar(new DateOnly(2287, 10, 23), 11.0, 20.0, daysPassed));
    }

    [Fact]
    public void ALiveCalendarAtTheLastDayKeepsItsSnapshotReadable()
    {
        var calendar = new GameCalendar(DateOnly.MaxValue, 11.0, 20.0, DateOnly.MaxValue.DayNumber);

        calendar.Skip(1.0);
        calendar.Follow(12.0);
        calendar.Advance(3600.0);
        Assert.Equal(11.0, calendar.TotalHours, 9);

        var restored = new GameCalendar(DateOnly.MaxValue, 10.0, 6.0);
        restored.Apply(calendar.Sections());
        Assert.Equal(11.0, restored.TotalHours, 9);
        Assert.Equal(DateOnly.MaxValue.DayNumber, restored.DaysPassed, 9);
    }

    [Fact]
    public void RealSecondsAdvanceByTheTimeScaleAndCrossTheYearBoundary()
    {
        var calendar = new GameCalendar(new DateOnly(2287, 12, 31), 23.0, 20.0);
        var moves = new List<GameCalendarMove>();
        calendar.Moved += moves.Add;

        calendar.Advance(180.0);

        Assert.Equal(new DateOnly(2288, 1, 1), calendar.Date);
        Assert.Equal(0.0, calendar.HourOfDay, 9);
        var published = calendar.Globals().ToDictionary(row => row.Id, row => row.Value);
        Assert.Equal(288, published[GameCalendar.YearId]);
        Assert.Equal(1, published[GameCalendar.MonthId]);
        Assert.Equal(1, published[GameCalendar.DayId]);
        Assert.Equal(new GameCalendarMove(23.0, 24.0), Assert.Single(moves));

        calendar.Paused = true;
        calendar.Advance(3600.0);
        Assert.Equal(24.0, calendar.TotalHours, 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => calendar.Skip(-1));
        Assert.Single(moves);
    }

    [Fact]
    public void TheCalendarSectionRoundTripsAndAMalformedSectionChangesNothing()
    {
        var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 11.0, 20.0, 1.0);
        calendar.Skip(49.5);
        var sections = calendar.Sections();

        var restored = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 6.0);
        restored.Apply(sections);
        Assert.Equal(calendar.DaysPassed, restored.DaysPassed, 9);
        Assert.Equal(calendar.TotalHours, restored.TotalHours, 9);
        Assert.Equal(calendar.Date, restored.Date);
        Assert.Equal(calendar.TimeScale, restored.TimeScale);

        restored.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(calendar.TotalHours, restored.TotalHours, 9);
        foreach (var row in new[] { "\"hours\":-1000000000", "\"hours\":3,\"days\":-5", "\"hours\":72000000,\"days\":1" })
            Assert.Throws<FormatException>(() => restored.Apply(CalendarSection(row)));
        Assert.Equal(calendar.TotalHours, restored.TotalHours, 9);
        restored.Apply(CalendarSection("\"hours\":-3"));
        Assert.Equal(-3.0, restored.TotalHours, 9);
        Assert.Equal(0.0, restored.DaysPassed, 9);
    }
}

public sealed class TimeSkipTests : HostFixture
{
    private const string Bed = "0A7D33:Fallout4.esm";

    private static readonly ScriptSpec ObjectSpec = TestHosts.Stub("ScriptObject", null,
        "Function RegisterForPlayerSleep() native",
        "Function RegisterForPlayerWait() native",
        "Function UnregisterForPlayerWait() native",
        "Event OnPlayerSleepStart(float afSleepStartTime, float afDesiredSleepEndTime, ObjectReference akBed)\nEndEvent",
        "Event OnPlayerSleepStop(bool abInterrupted, ObjectReference akBed)\nEndEvent",
        "Event OnPlayerWaitStart(float afWaitStartTime, float afDesiredWaitEndTime)\nEndEvent",
        "Event OnPlayerWaitStop(bool abInterrupted)\nEndEvent");

    private static readonly ScriptSpec ListenerSpec = new("Sleeper",
        "Scriptname Sleeper extends ScriptObject\n" +
        "Event OnInit()\n  RegisterForPlayerWait()\n  RegisterForPlayerSleep()\nEndEvent\n" +
        "Function Quit()\n  UnregisterForPlayerWait()\nEndFunction\n" +
        "Event OnPlayerWaitStart(float afWaitStartTime, float afDesiredWaitEndTime)\n  Probe.Span(\"wait start\", afWaitStartTime, afDesiredWaitEndTime)\nEndEvent\n" +
        "Event OnPlayerWaitStop(bool abInterrupted)\n  Probe.Stop(\"wait stop\", abInterrupted, None)\nEndEvent\n" +
        "Event OnPlayerSleepStart(float afSleepStartTime, float afDesiredSleepEndTime, ObjectReference akBed)\n  Probe.Span(\"sleep start\", afSleepStartTime, afDesiredSleepEndTime)\n  Probe.Stop(\"sleep start bed\", false, akBed)\nEndEvent\n" +
        "Event OnPlayerSleepStop(bool abInterrupted, ObjectReference akBed)\n  Probe.Stop(\"sleep stop\", abInterrupted, akBed)\nEndEvent\n");

    private (IScriptHost Host, ScriptInstance Listener, EventRegistrations Registrations) Build(List<string> seen)
    {
        var gate = TestHosts.Gate((EventRegistrationNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            ObjectSpec,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("Probe", null,
                "Function Span(string asWhat, float afStart, float afEnd) global native",
                "Function Stop(string asWhat, bool abInterrupted, ObjectReference akBed) global native"),
            ListenerSpec));
        host.RegisterNative(new NativeId("Probe", "Span"), arguments =>
        {
            seen.Add(string.Create(CultureInfo.InvariantCulture, $"{arguments[0].Text} {arguments[1].Real * 24:0.##} {arguments[2].Real * 24:0.##}"));
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("Probe", "Stop"), arguments =>
        {
            var bed = arguments[2].Reference is EngineObjectReference reference ? reference.Identity : "none";
            seen.Add($"{arguments[0].Text} {(arguments[1].Flag ? "interrupted" : "done")} {bed}");
            return PapyrusValue.None;
        });
        var registrations = new EventRegistrations();
        Assert.Equal(14, new EventRegistrationNativeAdapters(host, gate, registrations).Bind().Bound);
        var listener = host.Attach("Sleeper");
        Assert.True(host.Initialize(listener).Completed, listener.Failure);
        return (host, listener, registrations);
    }

    [Fact]
    public void AWaitRunsTheStartEventAdvancesTheCalendarAndRunsTheStopEventWhenTheHoursPass()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0);
        var skip = new TimeSkip(calendar, registrations, host);
        var finished = new List<(TimeSkipKind, bool)>();
        skip.Finished += (kind, interrupted) => finished.Add((kind, interrupted));

        Assert.Null(skip.Begin(TimeSkipKind.Wait, 3));
        Assert.Equal(new[] { "wait start 10 13" }, seen);
        Assert.False(skip.Step(0.25));
        Assert.Equal(12.0, calendar.TotalHours, 9);
        Assert.Equal(1.0, skip.RemainingHours, 9);
        Assert.True(skip.Step(1.0));

        Assert.Equal(13.0, calendar.TotalHours, 9);
        Assert.Null(skip.Active);
        Assert.Equal(new[] { "wait start 10 13", "wait stop done none" }, seen);
        Assert.Equal(new[] { (TimeSkipKind.Wait, false) }, finished);
        Assert.Equal(2, skip.Delivered);
        Assert.False(skip.Step(1.0));
    }

    [Fact]
    public void AnInterruptedSleepKeepsThePartialHoursAndHandsTheBedToBothEvents()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 22.0, 20.0);
        var skip = new TimeSkip(calendar, registrations, host) { HoursPerRealSecond = 4.0 };
        var bed = PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" });

        Assert.Null(skip.Begin(TimeSkipKind.Sleep, 8, bed));
        skip.Step(0.5);
        Assert.True(skip.Interrupt());

        Assert.Equal(24.0, calendar.TotalHours, 9);
        Assert.Equal(new[] { "sleep start 22 30", $"sleep start bed done {Bed}", $"sleep stop interrupted {Bed}" }, seen);
        Assert.False(skip.Interrupt());
    }

    [Fact]
    public void AnOutOfRangeRunningOrRefusedSkipChangesNothingAndSaysWhy()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0);
        var refusing = false;
        var skip = new TimeSkip(calendar, registrations, host, kind => refusing && kind == TimeSkipKind.Wait ? "enemies are nearby" : null);

        Assert.Contains("between 1 and 24", skip.Begin(TimeSkipKind.Wait, 0.5));
        Assert.Contains("between 1 and 24", skip.Begin(TimeSkipKind.Wait, 25));
        refusing = true;
        Assert.Equal("enemies are nearby", skip.Begin(TimeSkipKind.Wait, 2));
        Assert.Null(skip.Begin(TimeSkipKind.Sleep, 2));
        Assert.Equal("a sleep is already running", skip.Begin(TimeSkipKind.Sleep, 2));
        skip.Cancel();

        Assert.Equal(10.0, calendar.TotalHours, 9);
        Assert.Equal(new[] { "sleep start 10 12", "sleep start bed done none" }, seen);
    }

    [Fact]
    public void AScriptThatUnregisteredForWaitingHearsNothing()
    {
        var seen = new List<string>();
        var (host, listener, registrations) = Build(seen);
        Assert.True(host.RunEvent(listener, "Quit").Completed);
        var skip = new TimeSkip(new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0), registrations, host);

        Assert.Null(skip.Begin(TimeSkipKind.Wait, 1));
        skip.Step(10);

        Assert.Empty(seen);
        Assert.Equal(0, skip.Delivered);
    }

    [Fact]
    public void ASleepTheCalendarOrClockRefusesEndsInterruptedAndIsNotReportedAsSlept()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var calendar = new GameCalendar(DateOnly.MaxValue, 11.0, 20.0, DateOnly.MaxValue.DayNumber);
        var saves = 0;
        var skip = new TimeSkip(calendar, registrations, host, bedSaveRequested: () => saves++);
        var finished = new List<(TimeSkipKind, bool)>();
        skip.Finished += (kind, interrupted) => finished.Add((kind, interrupted));
        var bed = PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" });

        Assert.Null(skip.Begin(TimeSkipKind.Sleep, 8, bed));
        Assert.True(skip.Step(1.0));
        Assert.Equal(11.0, calendar.TotalHours, 9);
        Assert.Null(skip.Active);
        Assert.Equal(new[] { (TimeSkipKind.Sleep, true) }, finished);

        var completed = new List<double>();
        Assert.Equal(LiveTimeSkip.ClockRefusal, LiveTimeSkip.BeginAndComplete(skip, TimeSkipKind.Sleep, 8, bed, days => completed.Add(days)));
        Assert.Equal(LiveTimeSkip.ClockRefusal, LiveTimeSkip.Pass(registrations, host, TimeSkipKind.Sleep, 10.0, 8.0, bed, () => throw new ArgumentOutOfRangeException("hours")));

        Assert.Empty(completed);
        Assert.Equal(0, saves);
        Assert.Equal(3, seen.Count(line => line == $"sleep stop interrupted {Bed}"));
    }

    [Fact]
    public void ABedSleepOnAClockRestoredBeforeItsEpochPassesTheHoursAndRaisesItsEvents()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var clock = new GameClock(new DateOnly(2287, 10, 24), 10.0);
        GameClockSave.Restore(clock, (new DateOnly(2287, 10, 23), 10.0, 1.0, 1.0));
        var calendar = GameCalendar.Following(clock);
        calendar.Moved += move => clock.PassHours((long)Math.Round(move.ToHours - move.FromHours));
        var skip = new TimeSkip(calendar, registrations, host);
        var bed = PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" });

        Assert.Null(LiveTimeSkip.BeginAndComplete(skip, TimeSkipKind.Sleep, 8, bed, null));

        Assert.Equal(-6.0, calendar.TotalHours, 9);
        Assert.Equal(-6.0, clock.TotalHours, 9);
        Assert.Equal(1.0 + 8 / 24.0, clock.DaysPassed, 9);
        Assert.Equal(new[] { "sleep start 24 32", $"sleep start bed done {Bed}", $"sleep stop done {Bed}" }, seen);
    }

    [Fact]
    public void ABedSleepThatMovesTheCalendarIsReportedAsSlept()
    {
        var seen = new List<string>();
        var (host, _, registrations) = Build(seen);
        var calendar = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0);
        var skip = new TimeSkip(calendar, registrations, host);
        var completed = new List<double>();
        var bed = PapyrusValue.FromObject(new EngineObjectReference(Bed) { ScriptType = "ObjectReference" });

        Assert.Null(LiveTimeSkip.BeginAndComplete(skip, TimeSkipKind.Sleep, 8, bed, days => completed.Add(days)));

        Assert.Equal(18.0, calendar.TotalHours, 9);
        Assert.Single(completed);
        Assert.Contains($"sleep stop done {Bed}", seen);
    }
}

public sealed class FastTravelStateTests
{
    private static FastTravelState Make() => new(key => key.Equals("marker", StringComparison.OrdinalIgnoreCase) ? new MapMarkerState(false, false) : null);

    [Fact]
    public void MarkerOverridesRoundTripAndMissingSectionRestoresAuthoredFlags()
    {
        var state = Make();
        Assert.False(state.AddToMap("unknown", true));
        Assert.True(state.AddToMap("marker", true));
        Assert.Equal(new MapMarkerState(true, true), state.Marker("MARKER"));
        state.Enabled = false;
        var saved = state.Sections();
        var loaded = Make();
        loaded.Apply(saved);
        Assert.False(loaded.Enabled);
        Assert.Equal(new MapMarkerState(true, true), loaded.Marker("marker"));
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.Enabled);
        Assert.Equal(new MapMarkerState(false, false), loaded.Marker("marker"));
    }

    [Fact]
    public void InvalidPayloadDoesNotChangeState()
    {
        var state = Make();
        state.AddToMap("marker", true);
        state.Enabled = false;
        var invalid = new Dictionary<string, byte[]> { [FastTravelState.SectionName] = Encoding.UTF8.GetBytes("{\"version\":1,\"enabled\":true,\"markers\":[{\"key\":\"x\"}]}") };
        Assert.Throws<FormatException>(() => state.Apply(invalid));
        Assert.False(state.Enabled);
        Assert.Equal(new MapMarkerState(true, true), state.Marker("marker"));
    }

    [Fact]
    public void DiscoverPersistsAsDiscoveredAndStoreRoundTripsIt()
    {
        var state = Make();
        Assert.True(state.Discover("marker"));
        Assert.Equal(new MapMarkerState(true, false, true), state.Marker("marker"));
        var saved = state.Sections();
        var loaded = Make();
        loaded.Apply(saved);
        Assert.Equal(new MapMarkerState(true, false, true), loaded.Marker("marker"));
    }
}

public sealed class FastTravelNativeAdapterTests : HostFixture
{
    private sealed class TravelHost(List<string> requests) : IFastTravelNativeHost
    {
        public bool RequestTravel(string key) { requests.Add(key); return true; }
        public bool TravelAllowed() => true;
        public bool CanResolveAlias => false;
        public string? ResolveAlias(string quest, int alias) => null;
    }

    [Fact]
    public void NativesDispatchMarkerChangesAndScheduleArbitraryDestination()
    {
        var gate = TestHosts.Gate((FastTravelNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Game", null, "Function EnableFastTravel(bool enabled = true) native global\nBool Function IsFastTravelEnabled() native global\nFunction FastTravel(ObjectReference destination) native global"),
            TestHosts.Stub("ObjectReference", null, "Function AddToMap(bool allow = false) native\nFunction EnableFastTravel(bool enabled = true) native\nBool Function CanFastTravelToMarker() native\nBool Function CanFastTravelToMapMarker() native"),
            TestHosts.Stub("ReceiverSource", null, "ObjectReference Function Target() global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nBool Function Run()\n ObjectReference target = ReceiverSource.Target()\n Game.EnableFastTravel(false)\n if Game.IsFastTravelEnabled()\n  Return false\n endif\n target.AddToMap(true)\n if !target.CanFastTravelToMarker()\n  Return false\n endif\n if !target.CanFastTravelToMapMarker()\n  Return false\n endif\n target.EnableFastTravel(false)\n if target.CanFastTravelToMarker()\n  Return false\n endif\n Game.FastTravel(target)\n Game.EnableFastTravel()\n Return Game.IsFastTravelEnabled()\nEndFunction\n")));
        var reference = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Base.esp", "000A00")));
        host.RegisterNative(new NativeId("ReceiverSource", "Target"), _ => reference);
        var state = new FastTravelState(key => key == "000A00" ? new MapMarkerState(false, false) : null);
        var requests = new List<string>();
        Assert.Equal(7, new FastTravelNativeAdapters(host, gate, state, new TravelHost(requests)).Bind().Bound);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Equal(new MapMarkerState(true, false), state.Marker("000A00"));
        Assert.Equal(new[] { "000A00" }, requests);
    }
}

public sealed class LiveGameClockTests : HostFixture
{
    [Fact]
    public void PassTimeAdvancesLiveClockAndSaveRestoresAbsoluteTime()
    {
        var gate = TestHosts.Gate((GameTimeNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Game", null, "Function PassTime(int hours) native global"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n Game.PassTime(6)\nEndFunction\n")));
        var clock = new GameClock(new DateOnly(2287, 10, 23), 20) { TimeScale = 20 };
        Assert.Equal(1, GameTimeNativeAdapters.BindPassTime(host, gate, hours => clock.PassHours(hours)).Bound);
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Run").Completed);
        Assert.Equal(26, clock.TotalHours);
        var saved = GameClockSave.Read(GameClockSave.Sections(clock))!.Value;
        var loaded = new GameClock(new DateOnly(2287, 10, 24), 0);
        GameClockSave.Restore(loaded, saved);
        Assert.Equal(2, loaded.TotalHours);
        Assert.Equal(20, loaded.TimeScale);
    }

    [Fact]
    public void ExcessivePassTimeLeavesClockAndSaveUsable()
    {
        var clock = new GameClock();
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.PassHours(int.MaxValue));
        Assert.Equal(GameClock.DefaultStartHour, clock.TotalHours);
        Assert.NotNull(GameClockSave.Read(GameClockSave.Sections(clock)));
    }

    [Fact]
    public void MalformedClockSectionIsRejected()
    {
        var sections = new Dictionary<string, byte[]> { [GameClockSave.SectionName] = Encoding.UTF8.GetBytes("{\"Version\":1,\"Epoch\":\"bad\",\"Hours\":4,\"TimeScale\":20}") };
        Assert.Throws<FormatException>(() => GameClockSave.Read(sections));
    }
}

public sealed class PlaceAtMeNativeAdaptersTests : HostFixture
{
    private const string Lever = "000A00";
    private const string Hazard = "000B00:Base.esm";
    private const string Chair = "000B01:Base.esm";
    private const string Npc = "000B02:Base.esm";

    private sealed class Placer : IFormPlacer
    {
        public List<string> Placed { get; } = new();

        public bool Supports(string baseFormKey) => baseFormKey == Hazard;

        public string? Place(string receiverRefKey, string baseFormKey)
        {
            Placed.Add($"{receiverRefKey} {baseFormKey}");
            return $"t{Placed.Count}";
        }
    }

    private sealed class NpcPlacer : IFormPlacer
    {
        public List<string> Tokens { get; } = new();
        public List<string> Receivers { get; } = new();

        public bool Supports(string baseFormKey) => baseFormKey == Npc;

        public string? ScriptType(string baseFormKey) => "Actor";

        public string? Place(string receiverRefKey, string baseFormKey)
        {
            Receivers.Add(receiverRefKey);
            var token = $"Dynamic:{Tokens.Count + 1:X8}";
            Tokens.Add(token);
            return token;
        }
    }

    private IScriptHost Host(HostKind kind, EvidenceGate gate, string form, string call, List<string> made, PapyrusOwnerId? receiver = null)
    {
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "ObjectReference Function PlaceAtMe(Form akFormToPlace, int aiCount = 1, bool abForcePersist = false, bool abInitiallyDisabled = false, bool abDeleteWhenAble = true) native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Form Function Thing() global native",
                "Function Made(ObjectReference value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  Form thing = Probe.Thing()\n  Probe.Made({call})\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(receiver ?? PapyrusOwnerId.ForPlacedReference("000800:Base.esm", Lever))));
        host.RegisterNative(new NativeId("Probe", "Thing"), _ => PapyrusValue.FromObject(new EngineObjectReference(form)));
        host.RegisterNative(new NativeId("Probe", "Made"), arguments =>
        {
            made.Add(arguments[0].Reference is EngineObjectReference reference ? reference.Identity : "none");
            return PapyrusValue.None;
        });
        return host;
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private static EvidenceGate Gate() => TestHosts.Gate((PlaceAtMeNativeAdapters.SystemKey, "APPROXIMATED"));

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlaceAtMeOfAHazardPlacesEachCopyAtTheReceiverAndReturnsTheLastAsADynamicReference(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Hazard, "target.PlaceAtMe(thing, 3)", made);
        var placer = new Placer();
        var report = new PlaceAtMeNativeAdapters(host, gate, placer).Bind();

        var result = Run(host);

        Assert.Equal(1, report.Bound);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Equal(new[] { $"{Lever} {Hazard}", $"{Lever} {Hazard}", $"{Lever} {Hazard}" }, placer.Placed.ToArray());
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Hazard, "t3").Key }, made.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void PlaceAtMeOfAnyOtherFormIsRefusedAsTheUnboundNativeWasAndPlacesNothing(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Chair, "target.PlaceAtMe(thing)", made);
        var placer = new Placer();
        var adapters = new PlaceAtMeNativeAdapters(host, gate, placer);
        adapters.Bind();

        var result = Run(host);

        Assert.False(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(placer.Placed);
        Assert.Empty(made);
        Assert.Equal(1, adapters.Refused);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ACountOfZeroPlacesNothingAndAnswersNone(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Hazard, "target.PlaceAtMe(thing, 0)", made);
        var placer = new Placer();
        new PlaceAtMeNativeAdapters(host, gate, placer).Bind();

        var result = Run(host);

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.Empty(placer.Placed);
        Assert.Equal(new[] { "none" }, made.ToArray());
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void InitiallyDisabledHazardIsRefusedBeforePlacement(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Hazard, "target.PlaceAtMe(thing, 1, false, true)", made);
        var placer = new Placer();
        new PlaceAtMeNativeAdapters(host, gate, placer).Bind();

        Assert.False(Run(host).Completed);
        Assert.Empty(placer.Placed);
        Assert.Empty(made);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void ForcedPersistentNpcWithoutWorldMutationServiceIsRefusedBeforePlacement(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Npc, "target.PlaceAtMe(thing, 1, true)", made);
        var placer = new NpcPlacer();
        new PlaceAtMeNativeAdapters(host, gate, placer).Bind();

        Assert.False(Run(host).Completed);
        Assert.Empty(placer.Tokens);
        Assert.Empty(made);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void MultipleNpcPlacementsReturnDistinctDynamicHandles(HostKind kind)
    {
        var made = new List<string>();
        var gate = Gate();
        var host = Host(kind, gate, Npc, "target.PlaceAtMe(thing, 2) as Actor", made);
        var placer = new NpcPlacer();
        new PlaceAtMeNativeAdapters(host, gate, placer).Bind();

        Assert.True(Run(host).Completed);
        Assert.True(Run(host).Completed);
        Assert.Equal(4, placer.Tokens.Distinct().Count());
        Assert.All(placer.Tokens, token => Assert.StartsWith("Dynamic:", token));
        Assert.Equal(new[] { PapyrusOwnerId.ForDynamicReference(Npc, placer.Tokens[1]).Key,
            PapyrusOwnerId.ForDynamicReference(Npc, placer.Tokens[3]).Key }, made);

        var nextGate = Gate();
        var nextHost = Host(kind, nextGate, Npc, "target.PlaceAtMe(thing)", new List<string>(),
            PapyrusOwnerId.ForDynamicReference(Npc, placer.Tokens[1]));
        new PlaceAtMeNativeAdapters(nextHost, nextGate, placer).Bind();
        Assert.True(Run(nextHost).Completed);
        Assert.Equal(placer.Tokens[1], placer.Receivers[4]);
    }
}

public sealed class PlaceAtMeServiceAdoptionTests : HostFixture
{
    private const string Anchor = "000A00";
    private const string Npc = "000B00:Base.esm";
    private const string Chair = "000B01:Base.esm";

    private sealed class Placer : IFormPlacer
    {
        public List<string> Spawned { get; } = new();

        public int ViaService { get; set; }

        public bool Supports(string baseFormKey) => baseFormKey == Npc;

        public string? Place(string receiverRefKey, string baseFormKey)
        {
            Spawned.Add($"{receiverRefKey} {baseFormKey}");
            return $"live{Spawned.Count}";
        }

        public string? ScriptType(string baseFormKey) => "Actor";
    }

    private (RadicleScriptHost Host, PlaceAtMeNativeAdapters Adapters, Placer Placer, WorldQueryService World, WorldMutationService Mutation, List<(string Key, string? Type)> Made) Rig(string form, string call, bool live = true)
    {
        var gate = TestHosts.Gate((PlaceAtMeNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "ObjectReference Function PlaceAtMe(Form akFormToPlace, int aiCount = 1, bool abForcePersist = false, bool abInitiallyDisabled = false, bool abDeleteWhenAble = true) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Self() global native",
                "Form Function Thing() global native",
                "Function Made(ObjectReference value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Self()\n  Form thing = Probe.Thing()\n  Probe.Made({call})\nEndFunction\n")));
        var made = new List<(string Key, string? Type)>();
        host.RegisterNative(new NativeId("Probe", "Self"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Base.esm", Anchor))));
        host.RegisterNative(new NativeId("Probe", "Thing"), _ => PapyrusValue.FromObject(new EngineObjectReference(form)));
        host.RegisterNative(new NativeId("Probe", "Made"), arguments =>
        {
            made.Add(arguments[0].Reference is EngineObjectReference reference ? (reference.Identity, reference.ScriptType) : ("none", null));
            return PapyrusValue.None;
        });
        var placer = new Placer();
        var world = new WorldQueryService();
        var mutation = live
            ? new WorldMutationService(world, (receiver, form) => { placer.ViaService++; return placer.Place(receiver, form); })
            : new WorldMutationService(world);
        var adapters = new PlaceAtMeNativeAdapters(host, gate, placer, mutation);
        adapters.Bind();
        return (host, adapters, placer, world, mutation, made);
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    [Fact]
    public void PlaceAtMeReachesTheLiveSpawnerThroughTheServiceWithTheBaseCountAndAnchorAndKeepsTheLegacyReference()
    {
        var rig = Rig(Npc, "target.PlaceAtMe(thing, 3)");

        var result = Run(rig.Host);

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Equal([$"{Anchor} {Npc}", $"{Anchor} {Npc}", $"{Anchor} {Npc}"], rig.Placer.Spawned);
        Assert.Equal(3, rig.Placer.ViaService);
        var made = Assert.Single(rig.Made);
        Assert.Equal(PapyrusOwnerId.ForDynamicReference(Npc, "live3").Key, made.Key);
        Assert.Equal("Actor", made.Type);
    }

    [Fact]
    public void AFormTheLivePlacerDoesNotSupportStillRefusesInsteadOfAnsweringNone()
    {
        var rig = Rig(Chair, "target.PlaceAtMe(thing)");

        var result = Run(rig.Host);

        Assert.False(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Empty(rig.Placer.Spawned);
        Assert.Equal(0, rig.Placer.ViaService);
        Assert.Empty(rig.Made);
        Assert.Equal(1, rig.Adapters.Refused);
    }

    [Fact]
    public void PersistentPlacementSpawnsAndRegistersPersistentToken()
    {
        var rig = Rig(Npc, "target.PlaceAtMe(thing, 1, true)");

        Assert.True(Run(rig.Host).Completed);
        Assert.Single(rig.Placer.Spawned);
        Assert.True(rig.Mutation.IsPersistentSpawn("live1"));
        Assert.Equal(PapyrusOwnerId.ForDynamicReference(Npc, "live1").Key, Assert.Single(rig.Made).Key);
    }

    [Fact]
    public void InitiallyDisabledPlacementWithNoLiveWorldToDisableItSpawnsNothingAndAnswersNone()
    {
        var rig = Rig(Npc, "target.PlaceAtMe(thing, 1, false, true)");

        Assert.True(Run(rig.Host).Completed);
        Assert.Empty(rig.Placer.Spawned);
        Assert.Equal(("none", null), Assert.Single(rig.Made));
    }

    [Fact]
    public void AZeroCountSpawnsNothingAndAnswersNone()
    {
        var rig = Rig(Npc, "target.PlaceAtMe(thing, 0)");

        Assert.True(Run(rig.Host).Completed);
        Assert.Empty(rig.Placer.Spawned);
        Assert.Equal(("none", null), Assert.Single(rig.Made));
    }

    [Fact]
    public void AnUnplacedItemKeepsTheLastLiveTokenAndNothingPlacedAnswersNone()
    {
        var calls = 0;
        var service = new WorldMutationService(new WorldQueryService(), (_, _) => ++calls == 2 ? null : $"t{calls}");

        Assert.Equal("t3", service.PlaceAtReference(Anchor, Npc, 3, false, false));
        Assert.Null(new WorldMutationService(new WorldQueryService(), (_, _) => null).PlaceAtReference(Anchor, Npc, 2, false, false));
    }

    [Fact]
    public void TheLiveServiceRefusesWhatASpawnCannotHonourWithoutCallingTheSpawner()
    {
        var spawned = 0;
        var service = new WorldMutationService(new WorldQueryService(), (_, _) => { spawned++; return "t"; });

        Assert.Null(service.PlaceAtReference(Anchor, Npc, 1, false, true));
        Assert.Null(service.PlaceAtReference(Anchor, Npc, 0, false, false));
        Assert.Null(service.PlaceAtReference(Anchor, Npc, 33, false, false));
        Assert.Null(service.PlaceAtReference(Anchor, " ", 1, false, false));
        Assert.Null(service.PlaceAtReference(" ", Npc, 1, false, false));
        Assert.Equal(0, spawned);
        Assert.Equal("t", service.PlaceAtReference(Anchor, Npc, 1, true, false));
        Assert.True(service.IsPersistentSpawn("t"));
        Assert.Equal(1, spawned);
        Assert.Equal("t", service.PlaceAtReference(Anchor, Npc, 32, false, false));
        Assert.Equal(33, spawned);
    }

    [Fact]
    public void APlacerPairedWithAServiceThatHasNoLiveSpawnerSpawnsNothingAndAnswersNone()
    {
        var rig = Rig(Npc, "target.PlaceAtMe(thing)", live: false);

        var result = Run(rig.Host);

        Assert.True(result.Completed, TestHosts.Describe(rig.Host, result));
        Assert.Empty(rig.Placer.Spawned);
        Assert.Equal(("none", null), Assert.Single(rig.Made));
    }
}

public sealed class WorldAndActorServicesPhase2Tests
{
    private const string First = "First";
    private const string Second = "Second";
    private const string Door = "Door";
    private const string Anchor = "Anchor";
    private const string Form = "000123:Test.esm";
    private static readonly EngineTransform Rotated = new(
        new EngineVector3(3, 4, 0), new EngineVector3(0, 1, 0),
        new EngineVector3(-1, 0, 0), new EngineVector3(0, 0, 1));

    private readonly WorldQueryService _world = new();
    private readonly IWorldMutationService _mutation;

    public WorldAndActorServicesPhase2Tests()
    {
        _mutation = new WorldMutationService(_world);
        Assert.True(_world.RegisterCell(First, "Exterior"));
        Assert.True(_world.RegisterCell(Second));
        Assert.True(_world.RegisterReference(Door, new(First, Form, EngineTransform.Identity)));
        Assert.True(_world.RegisterReference(Anchor, new(Second, "AnchorBase", Rotated, IsLoaded: false)));
    }

    [Fact]
    public void MovesUpdateMembershipPositionAndRequestedRotation()
    {
        Assert.Equal(5.0, _world.GetDistance(Door, Anchor));
        Assert.True(_mutation.MoveReferenceTo("door", Anchor, new(0, 0, 2), matchRotation: false));
        Assert.True(_world.TryGetReferenceTransform(Door, out var moved));
        Assert.Equal(EngineTransform.Identity with { Origin = new(3, 4, 2) }, moved);
        Assert.Empty(_world.FindReferencesInCell(First));
        Assert.Equal(Door, Assert.Single(_world.FindReferencesInCell("second", Form.ToLowerInvariant())));

        Assert.True(_mutation.MoveReferenceTo(Door, Anchor, EngineVector3.Zero, matchRotation: true));
        Assert.True(_world.TryGetReferenceTransform(Door, out moved));
        Assert.Equal(Rotated, moved);
        Assert.False(_mutation.MoveReferenceTo(Door, "missing", EngineVector3.Zero, matchRotation: true));
        Assert.False(_mutation.MoveReferenceToPosition(Door, "missing", EngineTransform.Identity));
        Assert.False(_mutation.MoveReferenceToPosition(Door, First, Rotated with { BasisX = new(double.NaN, 0, 0) }));
        Assert.Equal(0.0, _world.GetDistance(Door, Anchor));
        Assert.True(_mutation.MoveReferenceToPosition(Door, First, EngineTransform.Identity));
        Assert.Equal(Door, Assert.Single(_world.FindReferencesInCell(First)));
    }

    [Fact]
    public void PreloadAndVisibilityRespectReferenceLifecycle()
    {
        Assert.True(_world.RegisterReference("Unloaded", new(First, Form, Rotated, IsLoaded: false)));
        Assert.True(_world.SetDirectLineOfSight(Door, Anchor, true));
        Assert.False(_world.HasDirectLineOfSight(Door, Anchor));
        Assert.False(_mutation.ActivateReference(Anchor, Door, defaultProcessingOnly: false));

        _mutation.PreloadTargetArea("anchor");
        Assert.True(_world.IsReferenceLoaded(Anchor));
        Assert.False(_world.IsReferenceLoaded("Unloaded"));
        Assert.True(_world.HasDirectLineOfSight("door", "anchor"));
        Assert.False(_world.HasDirectLineOfSight(Anchor, Door));
        Assert.True(_mutation.SetReferenceEnabled(Anchor, false, fadeIn: false));
        Assert.False(_world.HasDirectLineOfSight(Door, Anchor));
        Assert.False(_mutation.ActivateReference(Anchor, Door, defaultProcessingOnly: false));
        Assert.True(_mutation.SetReferenceEnabled(Anchor, true, fadeIn: true));
        Assert.True(_world.HasDirectLineOfSight(Door, Anchor));
        Assert.True(_world.SetDirectLineOfSight(Door, Anchor, false));
        Assert.False(_world.HasDirectLineOfSight(Door, Anchor));

        Assert.True(_world.SetDirectLineOfSight(Door, Anchor, true));
        Assert.True(_mutation.DeleteReference("anchor"));
        Assert.False(_world.TryGetReferencePosition(Anchor, out _));
        Assert.Equal(double.PositiveInfinity, _world.GetDistance(Door, Anchor));
        Assert.True(_world.RegisterReference(Anchor, new(Second, Form, Rotated)));
        Assert.False(_world.HasDirectLineOfSight(Door, Anchor));
    }

    [Fact]
    public void PlacementCreatesDistinctReferencesAndCarriesAnchorState()
    {
        Assert.Null(_mutation.PlaceAtReference(Anchor, Form, 0, false, false));
        Assert.Null(_mutation.PlaceAtReference(Anchor, Form, int.MaxValue, false, false));
        Assert.Null(_mutation.PlaceAtReference("missing", Form, 1, false, false));
        Assert.Empty(_world.FindReferencesInCell(Second, Form));

        var last = Assert.IsType<string>(_mutation.PlaceAtReference(Anchor, Form, 2, true, true));
        var placed = _world.FindReferencesInCell(Second, Form);
        Assert.Equal(2, placed.Count);
        Assert.Contains(last, placed);
        foreach (var key in placed)
        {
            var state = Assert.IsType<WorldQueryService.ReferenceState>(_world.GetReferenceState(key));
            Assert.True(state.IsPersistent);
            Assert.False(state.IsEnabled);
            Assert.False(state.IsLoaded);
            Assert.Equal(Rotated, state.Transform);
        }

        Assert.True(_mutation.DeleteReference(last));
        Assert.False(_mutation.DeleteReference(last));
        Assert.Single(_world.FindReferencesInCell(Second, Form));
        Assert.Equal(2, placed.Count);

        _world.Clear();
        Assert.True(_world.RegisterCell(Second));
        Assert.True(_world.RegisterReference(Anchor, new(Second, Form, Rotated)));
        var next = Assert.IsType<string>(_mutation.PlaceAtReference(Anchor, Form, 1, false, false));
        Assert.DoesNotContain(next, placed);
    }

    [Fact]
    public void DoorStateAndActivationTextChangeIndependently()
    {
        Assert.True(_mutation.SetLockLevel(Door, 50));
        Assert.True(_mutation.SetDoorLocked(Door, true, isLockOperation: true));
        Assert.True(_mutation.SetOpenState(Door, true, immediate: true));
        Assert.True(_world.IsDoorLocked("door"));
        Assert.False(_mutation.SetLockLevel(Door, -1));
        Assert.True(_mutation.SetDoorLocked(Door, false, isLockOperation: true));
        Assert.False(_world.IsDoorLocked(Door));
        Assert.Equal(50, _world.GetLockLevel(Door));
        Assert.True(_world.GetReferenceState(Door)!.IsOpen);

        Assert.True(_mutation.SetActivateTextOverride(Door, "Enter"));
        Assert.Equal("Enter", _world.GetReferenceState(Door)!.ActivateTextOverride);
        Assert.True(_mutation.SetActivateTextOverride(Door, ""));
        Assert.Null(_world.GetReferenceState(Door)!.ActivateTextOverride);
        Assert.True(_mutation.ActivateReference(Door, Anchor, defaultProcessingOnly: true));
        Assert.Equal((Anchor, true), _world.GetReferenceState(Door)!.LastActivation);
        Assert.False(_mutation.ActivateReference(Door, "missing", defaultProcessingOnly: false));
        Assert.Equal((Anchor, true), _world.GetReferenceState(Door)!.LastActivation);
        Assert.True(_mutation.ActivateReference(Door, null, defaultProcessingOnly: false));
        Assert.Equal(((string?)null, false), _world.GetReferenceState(Door)!.LastActivation);
    }

    [Fact]
    public void WorldClearDropsRegistrationsLocationAndGlobals()
    {
        Assert.True(_world.SetCurrentCell(First));
        Assert.Equal("Exterior", _world.GetCurrentWorldspaceKey());
        Assert.False(_world.SetCurrentCell("missing"));
        Assert.Equal(First, _world.GetCurrentCellKey());
        Assert.True(_world.SetCurrentCell(Second));
        Assert.Null(_world.GetCurrentWorldspaceKey());
        Assert.True(_world.SetPluginInstalled("Test.esm", true));
        Assert.True(_world.IsPluginInstalled("test.ESM"));
        Assert.True(_mutation.SetGlobalValue(Form, 2.5));
        Assert.False(_mutation.SetGlobalValue(Form, double.PositiveInfinity));
        Assert.Equal(2.5, _world.GetGlobalValue(Form.ToLowerInvariant()));

        _world.Clear();
        Assert.Null(_world.GetCurrentCellKey());
        Assert.Null(_world.GetCurrentWorldspaceKey());
        Assert.False(_world.CellExists(First));
        Assert.False(_world.IsReferenceEnabled(Door));
        Assert.False(_world.IsPluginInstalled("Test.esm"));
        Assert.Equal(0.0, _world.GetGlobalValue(Form));
        Assert.False(_mutation.SetOpenState(Door, true, immediate: false));
    }

    [Fact]
    public void FactionQueriesDistinguishUnknownFromKnownAbsence()
    {
        IFactionService factions = new FactionService();
        Assert.False(factions.TryGetFactionRank(First, "Faction", out _));
        Assert.True(factions.RemoveFromFaction(First, "Faction"));
        Assert.True(factions.TryGetFactionRank("first", "faction", out var rank));
        Assert.Equal(-1, rank);
        Assert.False(factions.TryGetCrimeFaction(First, out _));
        Assert.True(factions.SetCrimeFaction(First, null));
        Assert.True(factions.TryGetCrimeFaction("first", out var faction));
        Assert.Null(faction);
        Assert.True(factions.SetCrimeFaction(First, "Faction"));
        Assert.False(factions.SetCrimeFaction(First, " "));
        Assert.True(factions.TryGetCrimeFaction(First, out faction));
        Assert.Equal("Faction", faction);
    }

    [Fact]
    public void ActorLifeAndValueModifiersPreserveUnknownAndOverlayState()
    {
        IActorStateService actors = new ActorStateService();
        Assert.False(actors.TryGetActorDead(First, out _));
        Assert.False(actors.ModifyActorValue(First, "Health", ActorValueModifierKind.Permanent, 5));
        Assert.True(((ActorStateService)actors).SetState(First, new()));
        Assert.True(actors.TryGetActorDead(First, out var dead));
        Assert.False(dead);
        Assert.True(actors.SetActorValue(First, "Health", 100));
        Assert.True(actors.ModifyActorValue(First, "Health", ActorValueModifierKind.Permanent, 20));
        Assert.True(actors.ModifyActorValue(First, "Health", ActorValueModifierKind.Temporary, -10));
        Assert.True(actors.DamageActorValue(First, "Health", 30));
        Assert.True(actors.TryGetActorValue(First, "Health", out var value));
        Assert.Equal(new ActorValueEntry("Health", 100, 80, -30, -10, 20), value);
        Assert.True(actors.RestoreActorValue(First, "Health", 100));
        Assert.True(actors.TryGetActorValue(First, "Health", out value));
        Assert.Equal(110, value.CurrentValue);
        Assert.False(actors.ModifyActorValue(First, "Health", (ActorValueModifierKind)99, 1));
        Assert.False(actors.ModifyActorValue(First, "Health", ActorValueModifierKind.Permanent, double.PositiveInfinity));
        Assert.True(actors.KillActor(First));
        Assert.True(actors.TryGetActorDead(First, out dead));
        Assert.True(dead);
    }

    [Fact]
    public void ActorValuesSeparateBaseAndDamageAndRejectInvalidUpdates()
    {
        var actors = new ActorStateService();
        Assert.False(actors.SetActorValue(First, "Health", 100));
        Assert.True(actors.SetState(First, new()));
        Assert.False(actors.TryGetActorValue(First, "Health", out _));
        Assert.True(actors.SetActorValue(First, "Health", 100));
        Assert.True(actors.DamageActorValue("first", "health", 30));
        Assert.True(actors.TryGetActorValue(First, "HEALTH", out var value));
        Assert.Equal(new ActorValueEntry("Health", 100, 70, -30, 0, 0), value);

        Assert.True(actors.RestoreActorValue(First, "Health", 5));
        Assert.False(actors.DamageActorValue(First, "Health", -10));
        Assert.False(actors.RestoreActorValue(First, "Health", double.NaN));
        Assert.False(actors.SetActorValue(First, "Health", double.NegativeInfinity));
        Assert.True(actors.TryGetActorValue(First, "Health", out value));
        Assert.Equal(75.0, value.CurrentValue);
        Assert.True(actors.RestoreActorValue(First, "Health", 500));
        Assert.True(actors.TryGetActorValue(First, "Health", out value));
        Assert.Equal(100.0, value.CurrentValue);
        Assert.Equal(0.0, value.DamageDelta);

        Assert.True(actors.DamageActorValue(First, "Health", 20));
        Assert.True(actors.SetActorValue(First, "Health", 80));
        Assert.True(actors.TryGetActorValue(First, "Health", out value));
        Assert.Equal(new ActorValueEntry("Health", 80, 60, -20, 0, 0), value);
        Assert.True(actors.SetActorValue(First, "Edge", -double.MaxValue));
        Assert.False(actors.DamageActorValue(First, "Edge", double.MaxValue));
        Assert.True(actors.TryGetActorValue(First, "Edge", out value));
        Assert.Equal(-double.MaxValue, value.CurrentValue);
    }

    [Fact]
    public void KillingAndResurrectingClearTransientFlagsAndPackageRequests()
    {
        var actors = new ActorStateService();
        Assert.False(actors.IsActorAlive(First));
        Assert.False(actors.IsActorDead(First));
        Assert.True(actors.SetState(First, new()
        {
            IsUnconscious = true, IsBleedingOut = true, IsInCombat = true, IsSneaking = true, IsTalking = true,
        }));
        Assert.True(actors.IsActorAlive("first"));
        Assert.True(actors.IsActorUnconscious(First));
        Assert.True(actors.IsActorBleedingOut(First));
        Assert.True(actors.IsActorInCombat(First));
        Assert.True(actors.IsActorSneaking(First));
        Assert.True(actors.IsActorTalking(First));
        Assert.True(actors.SetActorValue(First, "Health", 100));
        Assert.True(actors.EvaluatePackages("first"));
        Assert.True(actors.TakePackageEvaluationRequest(First));
        Assert.False(actors.TakePackageEvaluationRequest(First));
        Assert.True(actors.EvaluatePackages(First));

        Assert.True(actors.KillActor(First, Second));
        Assert.False(actors.KillActor(First));
        Assert.False(actors.IsActorAlive(First));
        Assert.True(actors.IsActorDead(First));
        Assert.Equal(new ActorStateService.State { IsDead = true, KillerRefKey = Second }, actors.GetState(First));
        Assert.False(actors.TakePackageEvaluationRequest(First));
        Assert.False(actors.EvaluatePackages(First));

        Assert.True(actors.ResurrectActor("first"));
        Assert.False(actors.ResurrectActor(First));
        Assert.True(actors.IsActorAlive(First));
        Assert.Equal(new ActorStateService.State(), actors.GetState(First));
        Assert.True(actors.TryGetActorValue(First, "Health", out _));
    }

    [Fact]
    public void ActorClearResetsValuesRequestsAndPlayerSettings()
    {
        var actors = new ActorStateService { Difficulty = 3 };
        Assert.True(actors.SetPlayerAiDriven(true));
        Assert.True(actors.IsPlayerAiDriven);
        Assert.Equal(3, actors.GetDifficulty());
        Assert.True(actors.SetState(First, new()));
        Assert.True(actors.SetActorValue(First, "Health", 100));
        Assert.True(actors.EvaluatePackages(First));

        actors.Clear();
        Assert.False(actors.IsPlayerAiDriven);
        Assert.Equal(0, actors.GetDifficulty());
        Assert.Null(actors.GetState(First));
        Assert.True(actors.SetState(First, new()));
        Assert.False(actors.TakePackageEvaluationRequest(First));
        Assert.False(actors.TryGetActorValue(First, "Health", out _));
    }
}

public sealed class WorldNativeAdoptionTests : HostFixture
{
    private const string Quest = "000900:Base.esm";

    private sealed class Owner : IWorldValueOwner
    {
        public Dictionary<string, bool> Enabled { get; } = new();
        public Dictionary<string, bool> Loaded { get; } = new();
        public HashSet<string> Plugins { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool NoLoadOrder { get; set; }
        public bool DeclineEnable { get; set; }
        public bool Silent { get; set; }

        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => false;
        public bool? IsReferenceEnabled(string key) => Silent ? null : Enabled.GetValueOrDefault(key, true);
        public bool? IsReferenceLoaded(string key) => Silent ? null : Loaded.GetValueOrDefault(key);
        public bool? IsPluginInstalled(string name) => Silent ? null
            : NoLoadOrder ? throw new InvalidOperationException("no load order is loaded") : Plugins.Contains(name);

        public bool? SetReferenceEnabled(string key, bool enabled)
        {
            if (Silent) return null;
            if (DeclineEnable) return false;
            Enabled[key] = enabled;
            return true;
        }
    }

    private sealed class LegacyHost(Dictionary<string, bool> state, bool alias = false) : IEnableNativeHost
    {
        public void SetEnabled(string reference, bool enabled) => state[reference] = enabled;
        public bool CanDelete => true;
        public void DeleteReference(string reference) => state[reference] = false;
        public bool CanQueryEnabled => true;
        public bool IsEnabled(string reference) => state.GetValueOrDefault(reference, true);
        public bool CanResolveAlias => alias;
        public string? ResolveAlias(string quest, int aliasId) => alias ? "000A00:Base.esm" : null;
    }

    private static EngineServicesContainer Services(Owner owner)
    {
        var world = new WorldQueryService(liveValues: owner);
        return new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
    }

    private OpenCommonwealth.Services.Papyrus.Session.GameSession Session(IEngineServices? services)
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate));
        return new OpenCommonwealth.Services.Papyrus.Session.GameSession(host, gate) { Services = services };
    }

    private (RadicleScriptHost Host, List<bool> Seen) Rig(HostKind kind, PapyrusValue receiver, IEnableNativeHost enable, string body)
    {
        var gate = TestHosts.Gate((EnableNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function Enable(bool abFadeIn = false) native\n" +
                "Function Disable(bool abFadeOut = false) native\n" +
                "Function EnableNoWait(bool abFadeIn = false) native\n" +
                "Function DisableNoWait(bool abFadeOut = false) native\n" +
                "bool Function IsEnabled() native\n" +
                "bool Function IsDisabled() native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Target() global native", "Function Seen(bool value) global native"),
            new ScriptSpec("Caller", $"Scriptname Caller\nFunction Run()\n  ObjectReference target = Probe.Target()\n  {body}\nEndFunction\n")));
        var seen = new List<bool>();
        host.RegisterNative(new NativeId("Probe", "Target"), _ => receiver);
        host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
        {
            seen.Add(arguments[0].Flag);
            return PapyrusValue.None;
        });
        Assert.Equal(7, new EnableNativeAdapters(host, gate, enable).Bind().Bound);
        return (host, seen);
    }

    private static VmResult Run(IScriptHost host)
    {
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        return host.RunEvent(instance, "Run");
    }

    private const string Sequence =
        "Probe.Seen(target.IsEnabled())\n  Probe.Seen(target.IsDisabled())\n  target.Disable()\n  Probe.Seen(target.IsEnabled())\n  Probe.Seen(target.IsDisabled())\n" +
        "  target.EnableNoWait(True)\n  Probe.Seen(target.IsEnabled())\n  target.DisableNoWait()\n  Probe.Seen(target.IsDisabled())\n  target.Enable()\n  Probe.Seen(target.IsEnabled())";

    public static IEnumerable<object[]> Receivers()
    {
        foreach (var kind in TestHosts.HostKinds.Select(row => (HostKind)row[0]))
        {
            yield return [kind, "placed", PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference("000800:Base.esm", "000A00")))];
            yield return [kind, "bare", PapyrusValue.FromObject(new EngineObjectReference("000A00:Base.esm"))];
            yield return [kind, "dynamic", PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference("000B00:Base.esm", "live1")))];
        }
    }

    [Theory]
    [MemberData(nameof(Receivers))]
    public void EnableNativesThroughTheWorldServicesMatchTheLegacyHost(HostKind kind, string label, PapyrusValue receiver)
    {
        Assert.NotEmpty(label);
        var legacyState = new Dictionary<string, bool>();
        var legacy = Rig(kind, receiver, new LegacyHost(legacyState), Sequence);
        var legacyResult = Run(legacy.Host);

        var owner = new Owner();
        var services = Services(owner);
        var routed = Rig(kind, receiver, new ServiceEnableHost(new LegacyHost(new Dictionary<string, bool>()), Session(services)), Sequence);
        var routedResult = Run(routed.Host);

        Assert.True(legacyResult.Completed, TestHosts.Describe(legacy.Host, legacyResult));
        Assert.True(routedResult.Completed, TestHosts.Describe(routed.Host, routedResult));
        Assert.Equal(legacy.Seen, routed.Seen);
        Assert.Equal([true, false, false, true, true, true, true], routed.Seen);
        Assert.Equal(legacyState, owner.Enabled);
    }

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void AnAliasReceiverStillResolvesThroughTheLegacyAliasResolver(HostKind kind)
    {
        var receiver = PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1)));
        var legacyState = new Dictionary<string, bool>();
        var legacy = Rig(kind, receiver, new LegacyHost(legacyState, alias: true), Sequence);
        var legacyResult = Run(legacy.Host);

        var owner = new Owner();
        var services = Services(owner);
        var routed = Rig(kind, receiver, new ServiceEnableHost(new LegacyHost(new Dictionary<string, bool>(), alias: true), Session(services)), Sequence);
        var routedResult = Run(routed.Host);

        Assert.True(legacyResult.Completed, TestHosts.Describe(legacy.Host, legacyResult));
        Assert.True(routedResult.Completed, TestHosts.Describe(routed.Host, routedResult));
        Assert.Equal(legacy.Seen, routed.Seen);
        Assert.Equal(legacyState, owner.Enabled);
        Assert.Equal(["000A00:Base.esm"], owner.Enabled.Keys);
    }

    [Fact]
    public void WithoutAContainerEnableStateRefusesAndADeclinedStateChangeRefuses()
    {
        var state = new Dictionary<string, bool> { ["000A00"] = false };
        var host = new ServiceEnableHost(new LegacyHost(state), Session(null));
        var missingQuery = Assert.Throws<UnimplementedNativeException>(() => host.IsEnabled("000A00"));
        Assert.Equal(RefusalReason.MissingService, missingQuery.Reason);
        var missingChange = Assert.Throws<UnimplementedNativeException>(() => host.SetEnabled("000A00", true));
        Assert.Equal(RefusalReason.MissingService, missingChange.Reason);
        Assert.False(state["000A00"]);

        var owner = new Owner { DeclineEnable = true };
        var declined = new ServiceEnableHost(new LegacyHost(state), Session(Services(owner)));
        var refusal = Assert.Throws<UnimplementedNativeException>(() => declined.SetEnabled("000A00", false));
        Assert.Contains("ObjectReference.Disable", refusal.Message);
        Assert.False(state["000A00"]);
    }

    [Fact]
    public void ALiveOwnerAnswersEnabledLoadedAndPluginAndNullFallsBackToTheRegistry()
    {
        var owner = new Owner { Silent = false };
        owner.Enabled["off"] = false;
        owner.Loaded["near"] = true;
        owner.Plugins.Add("Base.esm");
        var query = new WorldQueryService(liveValues: owner);
        var mutation = new WorldMutationService(query);

        Assert.False(query.IsReferenceEnabled("off"));
        Assert.True(query.IsReferenceEnabled("unknown"));
        Assert.True(query.IsReferenceLoaded("near"));
        Assert.False(query.IsReferenceLoaded("far"));
        Assert.True(query.IsPluginInstalled("base.ESM"));
        Assert.False(query.IsPluginInstalled("Other.esp"));
        Assert.True(mutation.SetReferenceEnabled("off", true, true));
        Assert.True(owner.Enabled["off"]);

        owner.Silent = true;
        Assert.False(query.IsReferenceEnabled("off"));
        Assert.False(query.IsReferenceLoaded("near"));
        Assert.False(query.IsPluginInstalled("Base.esm"));
        Assert.False(mutation.SetReferenceEnabled("off", false, false));
        Assert.True(query.RegisterCell("cell"));
        Assert.True(query.RegisterReference("reg", new("cell", "base", EngineTransform.Identity, IsEnabled: false, IsLoaded: true)));
        Assert.False(query.IsReferenceEnabled("reg"));
        Assert.True(query.IsReferenceLoaded("reg"));
        Assert.True(mutation.SetReferenceEnabled("reg", true, false));
        Assert.True(query.IsReferenceEnabled("reg"));
    }

    [Fact]
    public void ThePluginQueryKeepsTheNoLoadOrderFailure()
    {
        var query = new WorldQueryService(liveValues: new Owner { NoLoadOrder = true });

        Assert.Throws<InvalidOperationException>(() => query.IsPluginInstalled("Base.esm"));
    }

    [Fact]
    public void AnUnknownGlobalReadsZeroThroughTheCtdaServicePathButIsUnevaluableInProduction()
    {
        var function = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue");
        Assert.NotNull(function);
        var rule = new CtdaRule(0, BitConverter.SingleToUInt32Bits(0f), function!.Value, 0, 0);
        var services = Services(new Owner { Silent = true });

        var viaService = CtdaEvaluator.Input(rule, id => id == function.Value ? "GetGlobalValue" : null, services, [EngineValue.FromString("Missing")], () => null);
        var production = CtdaEvaluator.Input(rule, (double?)null, () => null);

        Assert.True(viaService.Known);
        Assert.Equal(CtdaVerdict.True, CtdaEvaluator.Evaluate([rule], [viaService]).Verdict);
        Assert.False(production.Known);
        Assert.Equal(CtdaVerdict.Unevaluable, CtdaEvaluator.Evaluate([rule], [production]).Verdict);
    }
}

public sealed class WorldQueryLiveBoundaryTests
{
    [Fact]
    public void ALiveServiceAnswersPositionFromTheLiveSourceAndDeclinesRegistryOnlyQueries()
    {
        var live = new Dictionary<string, EngineVector3> { ["a"] = new(1, 2, 3), ["b"] = new(4, 6, 3) };
        var query = new WorldQueryService(key => live.TryGetValue(key, out var at) ? at : null, new Owner());
        var mutation = new WorldMutationService(query);

        Assert.True(query.TryGetReferencePosition("a", out var position));
        Assert.Equal(new EngineVector3(1, 2, 3), position);
        Assert.Equal(5, query.GetDistance("a", "b"));
        Assert.Equal(double.PositiveInfinity, query.GetDistance("a", "missing"));
        Assert.False(query.TryGetReferencePosition("missing", out _));

        Assert.False(query.TryGetReferenceTransform("a", out _));
        Assert.False(query.IsReferenceEnabled("a"));
        Assert.False(query.IsReferenceLoaded("a"));
        Assert.False(query.HasDirectLineOfSight("a", "b"));
        Assert.False(query.CellExists("cell"));
        Assert.False(query.IsPluginInstalled("Fallout4.esm"));
        Assert.Null(query.GetCurrentCellKey());
        Assert.Null(query.GetCurrentWorldspaceKey());
        Assert.Empty(query.FindReferencesInCell("cell"));

        Assert.False(mutation.SetReferenceEnabled("a", false, false));
        Assert.False(mutation.MoveReferenceTo("a", "b", default, false));
        Assert.False(mutation.MoveReferenceToPosition("a", "cell", EngineTransform.Identity));
        Assert.False(mutation.DeleteReference("a"));
        Assert.False(mutation.SetOpenState("a", true, false));
        Assert.False(mutation.SetActivateTextOverride("a", "text"));
        Assert.False(mutation.ActivateReference("a", null, false));
        Assert.Null(mutation.PlaceAtReference("a", "form", 1, false, false));
        mutation.PreloadTargetArea("a");
        Assert.Empty(query.FindReferencesInCell("cell"));
    }

    private sealed class Owner : IWorldValueOwner
    {
        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => false;
    }
}

public sealed class WorldValueOwnerTests
{
    [Fact]
    public void QueriesAndMutationsShareOwnerState()
    {
        var owner = new Owner();
        var query = new WorldQueryService(liveValues: owner);
        var mutation = new WorldMutationService(query);

        Assert.True(query.RegisterCell("cell"));
        Assert.True(query.RegisterReference("door", new("cell", "base", EngineTransform.Identity)));
        Assert.False(mutation.SetLockLevel("door", 50));
        Assert.Equal(42, query.GetLockLevel("door"));
        Assert.Equal(0, query.GetReferenceState("door")!.LockLevel);

        owner.Value = 12;
        owner.Locked = true;
        Assert.Equal(12, query.GetGlobalValue("global"));
        Assert.True(query.IsDoorLocked("door"));
        Assert.Equal(42, query.GetLockLevel("door"));
        Assert.True(mutation.SetGlobalValue("global", 27));
        Assert.True(mutation.SetDoorLocked("door", false, true));
        Assert.Equal(27, owner.Value);
        Assert.False(owner.Locked);
        Assert.False(query.IsDoorLocked("door"));
        Assert.False(mutation.SetGlobalValue("global", double.NaN));
        Assert.False(mutation.SetDoorLocked("missing", true, false));
    }

    private sealed class Owner : IWorldValueOwner
    {
        public double Value;
        public bool Locked;
        public bool IsDoorLocked(string key) => key == "door" && Locked;
        public int GetLockLevel(string key) => key == "door" ? 42 : 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation)
        {
            if (key != "door") return false;
            Locked = locked;
            return true;
        }
        public double GetGlobalValue(string key) => Value;
        public bool SetGlobalValue(string key, double value)
        {
            Value = value;
            return true;
        }
        public List<(string Key, bool Enabled)> Enabled { get; } = [];
        public bool RefuseDisable;
        public List<string> Deleted { get; } = [];
        public bool? SetReferenceEnabled(string key, bool enabled)
        {
            Enabled.Add((key, enabled));
            return enabled || !RefuseDisable;
        }
        public bool? DeleteReference(string key)
        {
            Deleted.Add(key);
            return true;
        }
    }

    [Fact]
    public void LivePlacementDeletesAndDoesNotReturnAReferenceItCannotDisable()
    {
        var owner = new Owner { RefuseDisable = true };
        var spawned = 0;
        var mutation = new WorldMutationService(new WorldQueryService(liveValues: owner), (_, _) => $"00000{++spawned}:Placed.esm");

        Assert.Null(mutation.PlaceAtReference("000010:Test.esm", "000020:Test.esm", 2, false, true));
        Assert.Equal(["000001:Placed.esm", "000002:Placed.esm"], owner.Deleted);
        Assert.Equal("000003:Placed.esm", mutation.PlaceAtReference("000010:Test.esm", "000020:Test.esm", 1, false, false));
        Assert.Equal(2, owner.Deleted.Count);
    }

    [Fact]
    public void LivePlacementSpawnsInitiallyDisabledReferencesAndDisablesThem()
    {
        var owner = new Owner();
        var spawned = 0;
        var mutation = new WorldMutationService(new WorldQueryService(liveValues: owner), (_, _) => $"00000{++spawned}:Placed.esm");

        Assert.Equal("000001:Placed.esm", mutation.PlaceAtReference("000010:Test.esm", "000020:Test.esm", 1, false, false));
        Assert.Equal("000003:Placed.esm", mutation.PlaceAtReference("000010:Test.esm", "000020:Test.esm", 2, false, true));
        Assert.Equal("000004:Placed.esm", mutation.PlaceAtReference("000010:Test.esm", "000020:Test.esm", 1, true, false));
        Assert.True(mutation.IsPersistentSpawn("000004:Placed.esm"));

        Assert.Equal([("000002:Placed.esm", false), ("000003:Placed.esm", false)], owner.Enabled);
    }
}

public sealed class FormListAndLeveledListTests : HostFixture
{
    private const string Junk = "000800:Test.esm";
    private const string BaseOne = "000801:Test.esm";
    private const string BaseTwo = "000802:Test.esm";
    private const string Extra = "000810:Test.esm";
    private const string Other = "000811:Test.esm";
    private const string Loot = "000900:Test.esm";
    private const string Nested = "000901:Test.esm";
    private const string Raiders = "000950:Test.esm";
    private const string OtherActors = "000951:Test.esm";
    private const string Zone = "000A00:Test.esm";
    private const string FrozenZone = "000A01:Test.esm";
    private const string Cell = "000B00:Test.esm";

    private sealed class FakeLists : IFormListSource
    {
        public Dictionary<string, string[]> Lists { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            [Junk] = new[] { BaseOne, BaseTwo },
        };

        public IReadOnlyList<string>? BaseForms(string listKey) => Lists.TryGetValue(listKey, out var forms) ? forms : null;
    }

    private sealed class FakeLeveled : ILeveledListSource
    {
        public Dictionary<string, LeveledListInfo> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Func<uint, ulong, LeveledPickCountOutcome>> Picks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EncounterZoneInfo> Zones { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string List, uint Level)> PickCalls { get; } = new();
        public int? HoursToRespawnCell { get; set; } = 480;
        public int? HoursToRespawnCellCleared { get; set; } = 960;

        public LeveledListInfo? List(string listKey) => Lists.TryGetValue(listKey, out var info) ? info : null;

        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags)
        {
            PickCalls.Add((listKey, level));
            return Picks.TryGetValue(listKey, out var pick) ? pick(level, seed) : Outcome(LeveledPickReason.ListMissing);
        }

        public EncounterZoneInfo? Zone(string zoneKey) => Zones.TryGetValue(zoneKey, out var zone) ? zone : null;
    }

    private static LeveledPickCountOutcome Outcome(LeveledPickReason reason, params (uint Id, ushort Count)[] entries) =>
        new(reason, 1, 1, 1, entries.Select(entry => new FormKey("Test.esm", entry.Id)).ToArray(), entries.Select(entry => entry.Count).ToArray());

    private static (FakeLeveled Source, EncounterZoneRuntime Zones, LeveledListRuntime Runtime) Leveled(LeveledListFlags flags = LeveledListFlags.None,
        int chanceNone = 0, params int[] levels)
    {
        var source = new FakeLeveled();
        source.Lists[Loot] = new LeveledListInfo(LeveledListKind.Item, flags, chanceNone, levels.Length == 0 ? new[] { 1, 10 } : levels);
        source.Picks[Loot] = (_, _) => Outcome(LeveledPickReason.Picked, (0x700, 2));
        source.Lists[Raiders] = new LeveledListInfo(LeveledListKind.Actor, LeveledListFlags.None, 0, new[] { 1 });
        source.Picks[Raiders] = (_, _) => Outcome(LeveledPickReason.Picked, (0x701, 1));
        source.Zones[Zone] = new EncounterZoneInfo(Zone, 10, 20, EncounterZoneFlags.None);
        source.Zones[FrozenZone] = new EncounterZoneInfo(FrozenZone, 0, 0, EncounterZoneFlags.NeverResets);
        var zones = new EncounterZoneRuntime(source);
        return (source, zones, new LeveledListRuntime(source, zones));
    }

    [Fact]
    public void ScriptAddedFormsFollowTheImmutableBaseListAndRevertLeavesTheBaseUntouched()
    {
        var source = new FakeLists();
        var lists = new FormListRuntime(source);

        Assert.True(lists.AddForm(Junk, Extra));
        Assert.True(lists.AddForm(Junk, "811:test.esm"));
        Assert.Equal(new[] { BaseOne, BaseTwo, Extra, "000811:test.esm" }, lists.Members(Junk));
        Assert.Equal(4, lists.Size(Junk));
        Assert.Equal(Extra, lists.At(Junk, 2));
        Assert.Null(lists.At(Junk, 4));
        Assert.Null(lists.At(Junk, -1));
        Assert.Equal(0, lists.Find(Junk, BaseOne));
        Assert.Equal(3, lists.Find(Junk, "000811:TEST.ESM"));
        Assert.Equal(-1, lists.Find(Junk, "000999:Test.esm"));
        Assert.True(lists.HasForm(Junk, Extra));

        Assert.False(lists.AddForm(Junk, Extra));
        Assert.False(lists.AddForm(Junk, BaseOne));
        Assert.False(lists.RemoveAddedForm(Junk, BaseOne));
        Assert.True(lists.HasForm(Junk, BaseOne));
        Assert.True(lists.RemoveAddedForm(Junk, Extra));
        Assert.Equal(new[] { BaseOne, BaseTwo, "000811:test.esm" }, lists.Members(Junk));

        Assert.Equal(1, lists.Revert(Junk));
        Assert.Equal(new[] { BaseOne, BaseTwo }, lists.Members(Junk));
        Assert.Equal(new[] { BaseOne, BaseTwo }, source.Lists[Junk]);
        Assert.Equal(0, lists.ListsWithAdditions);
    }

    [Fact]
    public void FormsAreRefusedForKeysRadicleDoesNotNameAsFormLists()
    {
        var lists = new FormListRuntime(new FakeLists());

        Assert.False(lists.IsFormList(Loot));
        Assert.False(lists.AddForm(Loot, Extra));
        Assert.False(lists.AddForm(Junk, null));
        Assert.False(lists.AddForm(Junk, "not-a-key"));
        Assert.False(lists.AddForm(Junk, "000810:Test.esm#5"));
        Assert.Equal(0, lists.Size(Loot));
        Assert.Equal(0, lists.ListsWithAdditions);
    }

    [Fact]
    public void FormListAdditionsRoundTripThroughTheirOwnSaveSection()
    {
        var lists = new FormListRuntime(new FakeLists());
        Assert.Empty(lists.Sections());
        lists.AddForm(Junk, Extra);
        lists.AddForm(Junk, Other);

        var sections = lists.Sections();
        Assert.Equal(new[] { FormListRuntime.SectionName }, sections.Keys);
        Assert.DoesNotContain(BaseOne, Encoding.UTF8.GetString(sections[FormListRuntime.SectionName]));

        var loaded = new FormListRuntime(new FakeLists());
        loaded.Apply(sections);
        Assert.Equal(new[] { BaseOne, BaseTwo, Extra, Other }, loaded.Members(Junk));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(new[] { BaseOne, BaseTwo }, loaded.Members(Junk));
    }

    [Fact]
    public void LoadedAdditionsRespectTheCurrentBaseListAndMissingList()
    {
        var original = new FormListRuntime(new FakeLists());
        Assert.True(original.AddForm(Junk, Extra));
        var source = new FakeLists();
        source.Lists[Junk] = new[] { BaseOne, Extra };
        var loaded = new FormListRuntime(source);
        loaded.Apply(original.Sections());

        Assert.Equal(new[] { BaseOne, Extra }, loaded.Members(Junk));
        Assert.Equal(2, loaded.Size(Junk));
        Assert.True(loaded.HasForm(Junk, Extra));
        Assert.True(loaded.RemoveAddedForm(Junk, Extra));
        Assert.True(loaded.HasForm(Junk, Extra));

        loaded.Apply(original.Sections());
        source.Lists.Remove(Junk);
        Assert.Empty(loaded.Members(Junk));
        Assert.False(loaded.HasForm(Junk, Extra));
        Assert.Null(loaded.At(Junk, 0));
        Assert.Single(loaded.AddedForms(Junk));
    }

    [Fact]
    public void SessionSaveCarriesFormListsAndRefusesDroppingThemWithoutASession()
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("ScriptObject", null)));
        var lists = new FormListRuntime(new FakeLists());
        lists.AddForm(Junk, Extra);
        var session = new GameSession(host, gate) { FormLists = lists };
        var sections = OpenCommonwealth.Services.Papyrus.Session.SessionSave.Sections(session);
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(sections));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var carried = OpenCommonwealth.Services.Papyrus.Save.SaveCarry.QuestSections(read.Sections);
        Assert.Equal(sections[FormListRuntime.SectionName], carried[FormListRuntime.SectionName]);
        Assert.NotNull(OpenCommonwealth.Services.Papyrus.Session.SessionSave.LoadRefusal(carried, false));
        Assert.Null(OpenCommonwealth.Services.Papyrus.Session.SessionSave.LoadRefusal(carried, true));

        var loaded = new FormListRuntime(new FakeLists());
        loaded.Apply(carried);
        Assert.Equal(new[] { BaseOne, BaseTwo, Extra }, loaded.Members(Junk));
        Assert.Equal(sections[FormListRuntime.SectionName], loaded.Sections()[FormListRuntime.SectionName]);
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(new[] { BaseOne, BaseTwo }, loaded.Members(Junk));
        Assert.Throws<FormatException>(() => OpenCommonwealth.Services.Papyrus.Save.SaveCarry.QuestSections(
            new Dictionary<string, byte[]> { [FormListRuntime.SectionName] = Encoding.UTF8.GetBytes("not json") }));
    }

    [Fact]
    public void RegisteredFormListsRestoreAndRollBackWhenALaterStageFails()
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("ScriptObject", null)));
        var lists = new FormListRuntime(new FakeLists());
        var session = new GameSession(host, gate) { FormLists = lists };
        var saved = new FormListRuntime(new FakeLists());
        saved.AddForm(Junk, Extra);
        lists.AddForm(Junk, Other);
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(transaction, session, saved.Sections());
        var observed = false;
        transaction.Add(OpenCommonwealth.Services.Papyrus.Save.LoadStage.Scripts, "later failure", () =>
        {
            observed = lists.AddedForms(Junk).SequenceEqual(new[] { Extra });
            throw new InvalidOperationException("later stage failed");
        });
        var result = transaction.Run();
        Assert.False(result.Succeeded);
        Assert.True(observed);
        Assert.Equal(new[] { Other }, lists.AddedForms(Junk));

        var success = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(success, session, saved.Sections());
        Assert.True(success.Run().Succeeded);
        Assert.Equal(new[] { Extra }, lists.AddedForms(Junk));

        var absent = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(absent, session, new Dictionary<string, byte[]>());
        Assert.True(absent.Run().Succeeded);
        Assert.Empty(lists.AddedForms(Junk));
    }

    [Fact]
    public void RegisteringSavedFormListsWithoutARuntimeRefusesBeforeTheTransactionRuns()
    {
        var gate = TestHosts.DefaultGate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("ScriptObject", null)));
        var saved = new FormListRuntime(new FakeLists());
        saved.AddForm(Junk, Extra);
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        var session = new GameSession(host, gate);
        var error = Assert.Throws<FormatException>(() => OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(transaction, session, saved.Sections()));
        Assert.Contains("unavailable", error.Message);
        Assert.Throws<FormatException>(() => OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(transaction, null, saved.Sections()));
        OpenCommonwealth.Services.Papyrus.Session.SessionSave.RegisterFormLists(transaction, session, new Dictionary<string, byte[]>());
        Assert.True(transaction.Run().Succeeded);
    }

    [Fact]
    public void GetAtAfterLoadResolvesTheSavedFormTypeWithoutAnEarlierNativeArgument()
    {
        var before = new FormListRuntime(new FakeLists());
        before.AddForm(Junk, Extra);
        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(before.Sections()));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var loaded = new FormListRuntime(new FakeLists());
        loaded.Apply(read.Sections);
        var gate = TestHosts.Gate((FormListNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"), TestHosts.Stub("Weapon", "Form"),
            TestHosts.Stub("FormList", "Form", "Form Function GetAt(Int aiIndex) native"),
            new ScriptSpec("TypedListCaller", "Scriptname TypedListCaller\nFormList Property Junk Auto\nBool Property IsWeapon Auto\nFunction Run()\n  IsWeapon = (Junk.GetAt(2) as Weapon) != None\nEndFunction\n")));
        var (_, _, leveled) = Leveled();
        new FormListNativeAdapters(host, gate, loaded, leveled, _ => { }, key => key == Extra ? "Weapon" : null).Bind(false);
        var instance = host.Attach("TypedListCaller", new Dictionary<string, PapyrusValue> { ["Junk"] = PapyrusValue.FromObject(new EngineObjectReference(Junk)) });
        Assert.True(host.Initialize(instance).Completed);
        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Equal(true, Read(host, instance, "IsWeapon"));
    }

    [Theory]
    [InlineData("{\"version\":2,\"lists\":[]}")]
    [InlineData("{\"lists\":[]}")]
    [InlineData("{\"version\":1,\"lists\":[{\"list\":\"000800:Test.esm\",\"added\":[\"000810:Test.esm\",\"000810:test.esm\"]}]}")]
    [InlineData("{\"version\":1,\"lists\":[{\"list\":\"000800:Test.esm\",\"added\":[\"junk\"]}]}")]
    [InlineData("{\"version\":1,\"lists\":[{\"list\":\"000800:Test.esm\",\"added\":[]},{\"list\":\"000800:Test.esm\",\"added\":[]}]}")]
    [InlineData("{\"version\":1,\"lists\":[{\"list\":\"000800:Test.esm\"}]}")]
    [InlineData("not json")]
    public void AMalformedFormListSectionIsRefusedAndKeepsTheLiveLedger(string json)
    {
        var lists = new FormListRuntime(new FakeLists());
        lists.AddForm(Junk, Extra);

        Assert.Throws<FormatException>(() => lists.Apply(new Dictionary<string, byte[]> { [FormListRuntime.SectionName] = Encoding.UTF8.GetBytes(json) }));
        Assert.Equal(new[] { Extra }, lists.AddedForms(Junk));
    }

    [Fact]
    public void AListWithoutScriptAddedEntriesIsResolvedByRadicleAlone()
    {
        var (source, _, runtime) = Leveled();

        var result = runtime.Resolve(Loot, 7, 42);

        Assert.Equal(LeveledPickReason.Picked, result.Reason);
        Assert.Equal(new[] { new LeveledResolvedEntry("000700:Test.esm", 2, false) }, result.Entries);
        Assert.Equal(new[] { (Loot, 7u) }, source.PickCalls);
    }

    [Fact]
    public void AnAddedEntryAboveEveryBaseLevelIsTheOnlyCandidateWithoutCalculateFromAllLevels()
    {
        var (source, _, runtime) = Leveled();
        Assert.True(runtime.AddForm(Loot, LeveledListKind.Item, Extra, 12, 3));

        var result = runtime.Resolve(Loot, 15, 1);

        Assert.Equal(LeveledPickReason.Picked, result.Reason);
        Assert.Equal(new[] { new LeveledResolvedEntry(Extra, 3, true) }, result.Entries);
        Assert.Empty(source.PickCalls);
        Assert.Equal(LeveledPickReason.Picked, runtime.Resolve(Loot, 11, 1).Reason);
        Assert.Contains(source.PickCalls, call => call.Level == 11);
    }

    [Fact]
    public void AnAddedEntryBelowTheHighestTierIsSkippedUnlessTheListCalculatesFromAllLevels()
    {
        var (_, _, tiered) = Leveled();
        tiered.AddForm(Loot, LeveledListKind.Item, Extra, 3, 1);
        Assert.All(Enumerable.Range(0, 64), seed => Assert.DoesNotContain(tiered.Resolve(Loot, 12, (ulong)seed).Entries, entry => entry.ScriptAdded));

        var (_, _, all) = Leveled(LeveledListFlags.CalculateFromAllLevels);
        all.AddForm(Loot, LeveledListKind.Item, Extra, 3, 1);
        var picks = Enumerable.Range(0, 300).Select(seed => all.Resolve(Loot, 12, (ulong)seed).Entries.Single()).ToArray();
        Assert.InRange(picks.Count(entry => entry.ScriptAdded), 60, 140);
    }

    [Fact]
    public void AnAddedEntryAtTheSameTierCompetesEvenlyWithTheBaseEntries()
    {
        var (_, _, runtime) = Leveled(LeveledListFlags.None, 0, 1, 10, 10);
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 10, 1);

        var picks = Enumerable.Range(0, 600).Select(seed => runtime.Resolve(Loot, 10, (ulong)seed)).ToArray();

        Assert.All(picks, pick => Assert.Equal(LeveledPickReason.Picked, pick.Reason));
        Assert.InRange(picks.Count(pick => pick.Entries.Single().ScriptAdded), 140, 260);
    }

    [Fact]
    public void ChanceNoneRolledByRadicleEmptiesTheWholeListEvenWithAddedEntries()
    {
        var (source, _, runtime) = Leveled();
        source.Picks[Loot] = (_, _) => Outcome(LeveledPickReason.ChanceNone);
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 1, 1);

        var result = runtime.Resolve(Loot, 10, 3);

        Assert.Equal(LeveledPickReason.ChanceNone, result.Reason);
        Assert.Empty(result.Entries);
    }

    [Fact]
    public void ChanceNoneIsRolledForAddedEntriesWhenNoBaseEntryIsEligible()
    {
        var (_, _, always) = Leveled(LeveledListFlags.None, 100, 20);
        always.AddForm(Loot, LeveledListKind.Item, Extra, 1, 1);
        Assert.All(Enumerable.Range(0, 32), seed => Assert.Equal(LeveledPickReason.ChanceNone, always.Resolve(Loot, 5, (ulong)seed).Reason));

        var (_, _, never) = Leveled(LeveledListFlags.None, 0, 20);
        never.AddForm(Loot, LeveledListKind.Item, Extra, 1, 1);
        Assert.All(Enumerable.Range(0, 32), seed => Assert.Equal(Extra, never.Resolve(Loot, 5, (ulong)seed).Entries.Single().Form));
    }

    [Fact]
    public void UseAllJoinsTheBasePickAndEveryEligibleAddedEntry()
    {
        var (_, _, runtime) = Leveled(LeveledListFlags.UseAll);
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 1, 2);
        runtime.AddForm(Loot, LeveledListKind.Item, Other, 5, 1);
        runtime.AddForm(Loot, LeveledListKind.Item, "000812:Test.esm", 30, 1);

        var result = runtime.Resolve(Loot, 10, 9);

        Assert.Equal(new[] { "000700:Test.esm", Extra, Other }, result.Entries.Select(entry => entry.Form));
        Assert.Equal(new[] { false, true, true }, result.Entries.Select(entry => entry.ScriptAdded));
    }

    [Fact]
    public void AnAddedLeveledListIsResolvedRecursivelyWithItsCountMultiplied()
    {
        var (source, _, runtime) = Leveled();
        source.Lists[Nested] = new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, 0, new[] { 1 });
        source.Picks[Nested] = (_, _) => Outcome(LeveledPickReason.Picked, (0x702, 4));
        runtime.AddForm(Loot, LeveledListKind.Item, Nested, 15, 2);

        var result = runtime.Resolve(Loot, 15, 5);

        Assert.Equal(new[] { new LeveledResolvedEntry("000702:Test.esm", 8, true) }, result.Entries);
        Assert.True(result.DepthUsed >= 2);
    }

    [Fact]
    public void NestedChanceNoneLeavesOtherUseAllEntriesIntact()
    {
        var (source, _, runtime) = Leveled(LeveledListFlags.UseAll);
        source.Lists[Nested] = new LeveledListInfo(LeveledListKind.Item, LeveledListFlags.None, 100, new[] { 1 });
        source.Picks[Nested] = (_, _) => Outcome(LeveledPickReason.ChanceNone);
        runtime.AddForm(Loot, LeveledListKind.Item, Nested, 1, 1);
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 1, 1);

        var result = runtime.Resolve(Loot, 10, 5);

        Assert.Equal(LeveledPickReason.Picked, result.Reason);
        Assert.Equal(new[] { "000700:Test.esm", Extra }, result.Entries.Select(entry => entry.Form));
        Assert.Contains(source.PickCalls, call => call.List == Nested);
    }

    [Fact]
    public void AListThatAddsItselfStopsInsteadOfRecursingForever()
    {
        var (_, _, runtime) = Leveled();
        runtime.AddForm(Loot, LeveledListKind.Item, Loot, 15, 1);

        var result = runtime.Resolve(Loot, 15, 5);

        Assert.Equal(LeveledPickReason.NothingLive, result.Reason);
        Assert.Empty(result.Entries);
    }

    [Fact]
    public void AddFormNeedsTheMatchingLeveledListKindAndRevertDropsOnlyScriptEntries()
    {
        var (_, _, runtime) = Leveled();

        Assert.False(runtime.AddForm(Raiders, LeveledListKind.Item, Extra, 1, 1));
        Assert.False(runtime.AddForm(Junk, LeveledListKind.Item, Extra, 1, 1));
        Assert.True(runtime.AddForm(Raiders, LeveledListKind.Actor, Extra, 0, 9));
        Assert.Equal(new[] { new LeveledAddedEntry(Extra, 1, 1) }, runtime.AddedEntries(Raiders));
        Assert.Equal(1, runtime.Revert(Raiders));
        Assert.Equal(0, runtime.Revert(Raiders));
        Assert.Equal(new[] { new LeveledResolvedEntry("000701:Test.esm", 1, false) }, runtime.Resolve(Raiders, 3, 1).Entries);
    }

    [Theory]
    [InlineData(5, EncounterZoneFlags.None, 10)]
    [InlineData(15, EncounterZoneFlags.None, 15)]
    [InlineData(30, EncounterZoneFlags.None, 20)]
    [InlineData(5, EncounterZoneFlags.MatchPcBelowMinimum, 5)]
    [InlineData(0, EncounterZoneFlags.MatchPcBelowMinimum, 1)]
    public void TheEncounterZoneClampsThePlayerLevel(int player, EncounterZoneFlags flags, int expected) =>
        Assert.Equal(expected, EncounterZoneRuntime.Clamp(new EncounterZoneInfo(Zone, 10, 20, flags), player));

    [Theory]
    [InlineData(10, 30, 20)]
    [InlineData(10, 31, 20)]
    [InlineData(10, 4, 10)]
    [InlineData(0, 1, 0)]
    public void TheEncounterZoneScalesLevelsAboveItsMinimumByTheGameSetting(byte minimum, int player, int expected) =>
        Assert.Equal(expected, EncounterZoneRuntime.Clamp(new EncounterZoneInfo(Zone, minimum, 0, EncounterZoneFlags.None), player, 0.5f));

    [Fact]
    public void AZoneLevelIsStoredOnlyByDeterminationAndReadsStoreNothing()
    {
        var (source, zones, runtime) = Leveled();

        Assert.Equal(10, zones.LevelFor(Zone, 5));
        Assert.Equal(18, zones.LevelFor(Zone, 18));
        runtime.Resolve(Loot, 18, 1, Zone);
        Assert.Equal(18u, source.PickCalls.Last().Level);
        Assert.Null(zones.LockOf(Zone));

        Assert.True(zones.Determine(Zone, 5, 12));
        Assert.False(zones.Determine(Zone, 18, 13));
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(10, 12), zones.LockOf(Zone));
        Assert.Equal(10, zones.LevelFor(Zone, 18));
        runtime.Resolve(Loot, 18, 1, Zone);
        Assert.Equal(10u, source.PickCalls.Last().Level);

        Assert.False(zones.Determine(null, 7));
        Assert.False(zones.Determine(Cell, 7));
        Assert.Equal(7, zones.LevelFor(null, 7));
        Assert.Equal(7, zones.LevelFor(Cell, 7));
    }

    [Fact]
    public void ResettingAZoneClearsItsLevelAtOnceAndTheNextDeterminationStoresANewOne()
    {
        var (_, zones, _) = Leveled();
        zones.Determine(Zone, 12, 0);

        Assert.True(zones.Reset(Zone));
        Assert.Null(zones.LockOf(Zone));
        Assert.True(zones.IsResetPending(Zone));
        Assert.Equal(18, zones.LevelFor(Zone, 18));
        Assert.Null(zones.LockOf(Zone));
        Assert.True(zones.Determine(Zone, 18, 20));
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(18, 20), zones.LockOf(Zone));
        Assert.True(zones.IsResetPending(Zone));
        Assert.False(zones.Reset(Cell));
    }

    [Fact]
    public void ACellRespawnsOnlyAfterTheRespawnHoursAndKeepsItsZoneLevel()
    {
        var (source, zones, _) = Leveled();
        zones.Determine(Zone, 12, 0);
        Assert.True(zones.CellDetached(Cell, 100, Zone));

        Assert.False(zones.CellAttached(Cell, 580));
        Assert.NotNull(zones.VisitOf(Cell));
        Assert.True(zones.CellAttached(Cell, 581));
        Assert.Null(zones.VisitOf(Cell));
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(12, 0), zones.LockOf(Zone));
        Assert.Equal(12, zones.LevelFor(Zone, 18));
        Assert.False(zones.CellAttached(Cell, 5000));

        zones.CellDetached(Cell, 100, Zone, cleared: true);
        Assert.False(zones.CellAttached(Cell, 1000));
        Assert.False(zones.CellAttached(Cell, 1060));
        Assert.True(zones.CellAttached(Cell, 1061));

        source.HoursToRespawnCellCleared = null;
        zones.CellDetached(Cell, 0, Zone, cleared: true);
        Assert.Equal(480, zones.RespawnHours(true));
        Assert.True(zones.CellAttached(Cell, 481));
    }

    [Fact]
    public void ATimedRespawnKeepsAPendingScriptReset()
    {
        var (_, zones, _) = Leveled();
        zones.Determine(Zone, 12, 0);
        Assert.True(zones.Reset(Zone));
        zones.CellDetached(Cell, 100, Zone);

        Assert.True(zones.CellAttached(Cell, 581));
        Assert.True(zones.IsResetPending(Zone));
        Assert.Equal(18, zones.LevelFor(Zone, 18));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1)]
    public void InvalidAttachTimeDoesNotConsumeTheRespawnTimer(double gameHours)
    {
        var (_, zones, _) = Leveled();
        zones.Determine(Zone, 12, 0);
        zones.CellDetached(Cell, 100, Zone);

        Assert.False(zones.CellAttached(Cell, gameHours));
        Assert.NotNull(zones.VisitOf(Cell));
        Assert.NotNull(zones.LockOf(Zone));
        Assert.True(zones.CellAttached(Cell, 581));
    }

    [Fact]
    public void RespawnCountsWholeGameHoursAtTheBoundary()
    {
        var (source, zones, _) = Leveled();
        source.HoursToRespawnCell = 168;

        Assert.True(zones.CellDetached(Cell, 10.9, Zone));
        Assert.False(zones.CellAttached(Cell, 178.95));
        Assert.True(zones.CellAttached(Cell, 179.0));

        Assert.True(zones.CellDetached(Cell, 10.0, Zone));
        Assert.False(zones.CellAttached(Cell, 178.5));
    }

    [Fact]
    public void ANeverResetsZoneKeepsItsLevelAndAMissingRespawnSettingKeepsTheCell()
    {
        var (source, zones, _) = Leveled();
        zones.Determine(FrozenZone, 12, 0);
        zones.CellDetached(Cell, 0, FrozenZone);
        Assert.False(zones.CellAttached(Cell, 100000));
        Assert.NotNull(zones.LockOf(FrozenZone));
        Assert.True(zones.NeverResets(FrozenZone));
        Assert.False(zones.NeverResets(Zone));
        Assert.False(zones.NeverResets(null));

        source.HoursToRespawnCell = null;
        source.HoursToRespawnCellCleared = null;
        zones.CellDetached(Cell, 0, Zone);
        Assert.False(zones.CellAttached(Cell, 100000));
        Assert.False(zones.CellDetached(Cell, double.NaN));
        Assert.False(zones.CellDetached(Cell, -1));
    }

    [Fact]
    public void LeveledAdditionsAndZoneStateRoundTripThroughSeparateSections()
    {
        var (_, zones, runtime) = Leveled();
        Assert.Empty(runtime.Sections());
        Assert.Empty(zones.Sections());
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 4, 6);
        runtime.AddForm(Raiders, LeveledListKind.Actor, Other, 2);
        zones.Determine(Zone, 15, 3.5);
        zones.Reset(FrozenZone);
        zones.CellDetached(Cell, 44.25, Zone, cleared: true);

        var sections = runtime.Sections().Concat(zones.Sections()).ToDictionary(pair => pair.Key, pair => pair.Value);
        Assert.Equal(new[] { EncounterZoneRuntime.SectionName, LeveledListRuntime.SectionName }, sections.Keys.OrderBy(key => key, StringComparer.Ordinal));

        var (_, loadedZones, loaded) = Leveled();
        loaded.Apply(sections);
        loadedZones.Apply(sections);
        Assert.Equal(new[] { new LeveledAddedEntry(Extra, 4, 6) }, loaded.AddedEntries(Loot));
        Assert.Equal(new[] { new LeveledAddedEntry(Other, 2, 1) }, loaded.AddedEntries(Raiders));
        Assert.Equal(new EncounterZoneRuntime.ZoneLock(15, 3.5), loadedZones.LockOf(Zone));
        Assert.True(loadedZones.IsResetPending(FrozenZone));
        Assert.Equal(new EncounterZoneRuntime.CellVisit(44.25, true, Zone), loadedZones.VisitOf(Cell));

        loaded.Apply(new Dictionary<string, byte[]>());
        loadedZones.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(0, loaded.ListsWithAdditions);
        Assert.Equal(0, loadedZones.LockedZones);
        Assert.Equal(0, loadedZones.TrackedCells);
    }

    [Theory]
    [InlineData(LeveledListRuntime.SectionName, "{\"version\":1,\"lists\":[{\"list\":\"000900:Test.esm\",\"entries\":[{\"form\":\"000810:Test.esm\",\"level\":0,\"count\":1}]}]}")]
    [InlineData(LeveledListRuntime.SectionName, "{\"version\":1,\"lists\":[{\"list\":\"000900:Test.esm\",\"entries\":[{\"form\":\"000810:Test.esm\",\"level\":1,\"count\":40000}]}]}")]
    [InlineData(LeveledListRuntime.SectionName, "{\"version\":1,\"lists\":[{\"list\":\"x\",\"entries\":[]}]}")]
    [InlineData(EncounterZoneRuntime.SectionName, "{\"version\":1,\"zones\":[{\"zone\":\"000A00:Test.esm\",\"level\":5,\"lockedAt\":-1}]}")]
    [InlineData(EncounterZoneRuntime.SectionName, "{\"version\":1,\"pendingResets\":[\"000A00:Test.esm\",\"000a00:test.esm\"]}")]
    [InlineData(EncounterZoneRuntime.SectionName, "{\"version\":1,\"cells\":[{\"cell\":\"000B00:Test.esm\",\"detachedAt\":1}]}")]
    [InlineData(EncounterZoneRuntime.SectionName, "{\"version\":3}")]
    public void AMalformedLeveledOrZoneSectionIsRefusedAndKeepsTheLiveState(string section, string json)
    {
        var (_, zones, runtime) = Leveled();
        runtime.AddForm(Loot, LeveledListKind.Item, Extra, 1, 1);
        zones.Determine(Zone, 12);
        var sections = new Dictionary<string, byte[]> { [section] = Encoding.UTF8.GetBytes(json) };

        Assert.Throws<FormatException>(() =>
        {
            if (section == LeveledListRuntime.SectionName) runtime.Apply(sections);
            else zones.Apply(sections);
        });
        Assert.Single(runtime.AddedEntries(Loot));
        Assert.NotNull(zones.LockOf(Zone));
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" -4 ", -4)]
    [InlineData("0x1F", 31)]
    [InlineData("", null)]
    [InlineData("Never Resets", null)]
    public void RadicleScalarTextIsReadAsANumber(string text, int? expected) =>
        Assert.Equal(expected, RadicleLeveledFormSource.Number(text));

    [Theory]
    [InlineData("9", 9)]
    [InlineData("Never Resets, Workshop", 9)]
    [InlineData("Match PC Below Minimum Level|Disable Combat Boundary", 6)]
    [InlineData(null, 0)]
    public void RadicleFlagTextIsReadAsNumberOrNames(string? text, int expected) =>
        Assert.Equal(expected, RadicleLeveledFormSource.Flags(text, new[] { "Never Resets", "Match PC Below Minimum Level", "Disable Combat Boundary", "Workshop" }));

    [Fact]
    public void PapyrusScriptsMutateFormListsAndLeveledListsThroughTheBoundNatives()
    {
        var gate = TestHosts.Gate((FormListNativeAdapters.SystemKey, "APPROXIMATED"));
        var formSpec = TestHosts.Stub("Form");
        var listSpec = TestHosts.Stub("FormList", "Form",
            "Function AddForm(Form apForm) native",
            "Int Function Find(Form apForm) native",
            "Int Function GetSize() native",
            "Form Function GetAt(Int aiIndex) native",
            "Bool Function HasForm(Form akForm) native",
            "Function RemoveAddedForm(Form apForm) native",
            "Function Revert() native");
        var callerSpec = new ScriptSpec("ListCaller",
            "Scriptname ListCaller\n" +
            "FormList Property Junk Auto\n" +
            "Form Property ExtraForm Auto\n" +
            "Form Property BaseForm Auto\n" +
            "Int Property SizeBefore Auto\n" +
            "Int Property SizeAfter Auto\n" +
            "Int Property FoundExtra Auto\n" +
            "Int Property FoundNone Auto\n" +
            "Bool Property HasExtra Auto\n" +
            "Bool Property LastIsExtra Auto\n" +
            "Bool Property FirstIsBase Auto\n" +
            "Bool Property OutOfRangeIsNone Auto\n" +
            "Int Property SizeAfterRevert Auto\n" +
            "Bool Property HasAfterRevert Auto\n" +
            "Function Run()\n" +
            "  SizeBefore = Junk.GetSize()\n" +
            "  Junk.AddForm(ExtraForm)\n" +
            "  Junk.AddForm(ExtraForm)\n" +
            "  Junk.AddForm(None)\n" +
            "  SizeAfter = Junk.GetSize()\n" +
            "  FoundExtra = Junk.Find(ExtraForm)\n" +
            "  FoundNone = Junk.Find(None)\n" +
            "  HasExtra = Junk.HasForm(ExtraForm)\n" +
            "  LastIsExtra = Junk.GetAt(SizeAfter - 1) == ExtraForm\n" +
            "  FirstIsBase = Junk.GetAt(0) == BaseForm\n" +
            "  OutOfRangeIsNone = Junk.GetAt(99) == None\n" +
            "  Junk.RemoveAddedForm(BaseForm)\n" +
            "EndFunction\n" +
            "Function Clear()\n" +
            "  Junk.RemoveAddedForm(ExtraForm)\n" +
            "  Junk.AddForm(ExtraForm)\n" +
            "  Junk.Revert()\n" +
            "  SizeAfterRevert = Junk.GetSize()\n" +
            "  HasAfterRevert = Junk.HasForm(ExtraForm)\n" +
            "EndFunction\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, formSpec, listSpec, callerSpec));
        var lists = new FormListRuntime(new FakeLists());
        var (_, _, leveled) = Leveled();
        var logged = new List<string>();
        var report = new FormListNativeAdapters(host, gate, lists, leveled, logged.Add).Bind();
        Assert.Equal(7, report.Natives.Count);
        Assert.Equal(report.Natives.Count, report.Bound);

        var instance = host.Attach("ListCaller", new Dictionary<string, PapyrusValue>
        {
            ["Junk"] = PapyrusValue.FromObject(new EngineObjectReference(Junk)),
            ["ExtraForm"] = PapyrusValue.FromObject(new EngineObjectReference(Extra)),
            ["BaseForm"] = PapyrusValue.FromObject(new EngineObjectReference(BaseOne)),
        });
        Assert.True(host.Initialize(instance).Completed);

        var run = host.RunEvent(instance, "Run");
        Assert.True(run.Completed, TestHosts.Describe(host, run));
        Assert.Equal(2, Read(host, instance, "SizeBefore"));
        Assert.Equal(3, Read(host, instance, "SizeAfter"));
        Assert.Equal(2, Read(host, instance, "FoundExtra"));
        Assert.Equal(-1, Read(host, instance, "FoundNone"));
        Assert.Equal(true, Read(host, instance, "HasExtra"));
        Assert.Equal(true, Read(host, instance, "LastIsExtra"));
        Assert.Equal(true, Read(host, instance, "FirstIsBase"));
        Assert.Equal(true, Read(host, instance, "OutOfRangeIsNone"));
        Assert.Equal(new[] { Extra }, lists.AddedForms(Junk));
        Assert.Contains(logged, line => line.Contains("FormList.AddForm") && line.Contains("was not added"));
        Assert.Contains(logged, line => line.Contains("RemoveAddedForm") && line.Contains(BaseOne));

        var clear = host.RunEvent(instance, "Clear");
        Assert.True(clear.Completed, TestHosts.Describe(host, clear));
        Assert.Equal(2, Read(host, instance, "SizeAfterRevert"));
        Assert.Equal(false, Read(host, instance, "HasAfterRevert"));
    }

    [RealDataFact]
    [Trait("Category", "RealData")]
    public void TheRadicleSourceReadsFormListsLeveledListsZonesAndRespawnHoursFromTheMaster()
    {
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(RegistryCorpusRealTests.DataDirectory!, "Fallout4.esm") });
        var source = new RadicleLeveledFormSource(RecordEnvironmentAdapter.Of(environment));

        Assert.True(source.HoursToRespawnCell is > 0, $"iHoursToRespawnCell = {source.HoursToRespawnCell}");

        var formLists = environment.WinnersOf("FLST").Select(record => environment.Info(record).FormKey.ToString()).ToArray();
        Assert.NotEmpty(formLists);
        var filled = formLists.First(key => source.BaseForms(key) is { Count: > 0 });
        var before = new FormListRuntime(source).Members(filled).ToArray();
        Assert.All(before, member => Assert.NotNull(RuntimeFormKey.Normalize(member)));

        var zoneKeys = environment.WinnersOf("ECZN").Select(record => environment.Info(record).FormKey.ToString()).ToArray();
        Assert.NotEmpty(zoneKeys);
        Assert.Null(source.BaseForms(zoneKeys[0]));
        var zonesRead = zoneKeys.Select(source.Zone).ToArray();
        Assert.All(zonesRead, zone => Assert.NotNull(zone));
        Assert.Contains(zonesRead, zone => zone!.MinLevel > 0);
        Assert.All(zonesRead, zone => Assert.InRange(zone!.MinLevel, -128, 127));

        var items = environment.WinnersOf("LVLI").Select(record => environment.Info(record).FormKey.ToString()).Take(200).ToArray();
        var item = items.First(key => source.List(key) is { EntryLevels.Count: > 0 });
        Assert.Equal(LeveledListKind.Item, source.List(item)!.Kind);
        var npcs = environment.WinnersOf("LVLN").Select(record => environment.Info(record).FormKey.ToString()).Take(50).ToArray();
        Assert.Contains(npcs, key => source.List(key)?.Kind == LeveledListKind.Actor);

        var leveled = new LeveledListRuntime(source, new EncounterZoneRuntime(source));
        Assert.Equal(source.Pick(item, 30, 7, LeveledFlagsOverride.None).Reason, leveled.Resolve(item, 30, 7).Reason);
        Assert.True(leveled.AddForm(item, LeveledListKind.Item, before[0], 1, 1));
        Assert.NotEqual(LeveledPickReason.ListMissing, leveled.Resolve(item, 30, 7).Reason);
    }

    private static object? Read(RadicleScriptHost host, ScriptInstance instance, string property)
    {
        Assert.True(host.TryReadScalarProperty(instance, property, out var value), property);
        return value;
    }
}

public sealed class EngineServicesCompositionTests
{
    [Fact]
    public void ContainerExposesEveryNonNullableService()
    {
        var world = new WorldQueryService();
        object[] services =
        [
            world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(),
            new InventoryService(), new QuestSceneService(), new AudioVisualService(), new UiMenuService(),
            MissingVolumetricLightingService.Instance,
        ];
        var constructor = Assert.Single(typeof(EngineServicesContainer).GetConstructors());
        var parameters = constructor.GetParameters();
        var allProperties = typeof(IEngineServices).GetProperties().Where(property => property.Name != nameof(IEngineServices.ScriptHostState)).ToArray();
        Assert.Equal(12, allProperties.Length);
        var properties = allProperties.Where(property => property.Name != nameof(IEngineServices.LeveledSpawns)).ToArray();
        Assert.Equal(11, properties.Length);
        Assert.Equal(10, parameters.Length);
        Assert.Equal(services.Length - 1, parameters.Length);

        var container = Assert.IsType<EngineServicesContainer>(constructor.Invoke(services.Take(parameters.Length).ToArray()));
        var nullability = new NullabilityInfoContext();
        foreach (var property in properties)
        {
            Assert.Equal(NullabilityState.NotNull, nullability.Create(property).ReadState);
            var index = Array.FindIndex(parameters, parameter => parameter.ParameterType == property.PropertyType);
            if (property.PropertyType == typeof(IVolumetricLightingService))
            {
                Assert.Same(MissingVolumetricLightingService.Instance, property.GetValue(container));
                continue;
            }
            Assert.True(index >= 0, $"No constructor argument for {property.Name}");
            Assert.Same(services[index], property.GetValue(container));
        }
        var leveledProperty = Assert.Single(allProperties, property => property.Name == nameof(IEngineServices.LeveledSpawns));
        Assert.Equal(NullabilityState.Nullable, nullability.Create(leveledProperty).ReadState);
        Assert.Null(leveledProperty.GetValue(container));

        for (var index = 0; index < parameters.Length; index++)
        {
            var arguments = (object?[])services.Take(parameters.Length).ToArray().Clone();
            arguments[index] = null;
            var failure = Assert.Throws<TargetInvocationException>(() => constructor.Invoke(arguments));
            var nullArgument = Assert.IsType<ArgumentNullException>(failure.InnerException);
            Assert.Equal(parameters[index].Name, nullArgument.ParamName);
        }
    }
}

public sealed class CoreServicesPhase1Tests
{
    private const string Actor = "000014:Fallout4.esm";
    private const string First = "000100:Fallout4.esm";
    private const string Second = "000200:Fallout4.esm";

    [Fact]
    public void FactionsOverlayRecordRanksAndKeepExistingRankOnAdd()
    {
        var source = new TestFactionRanks();
        var factions = new FactionService(source);
        Assert.True(factions.IsInFaction(Actor, First));
        Assert.True(factions.AddToFaction(Actor, First));
        Assert.Equal(3, factions.GetFactionRank(Actor, First));
        Assert.True(factions.RemoveFromFaction(Actor, First));
        Assert.False(factions.IsInFaction(Actor, First));
        Assert.Equal(-1, factions.GetFactionRank(Actor, First));
        Assert.True(factions.AddToFaction(Actor, First));
        Assert.Equal(0, factions.GetFactionRank(Actor, First));
        Assert.True(factions.SetFactionRank(Actor, First, 4));
        Assert.False(factions.SetFactionRank(Actor, First, -2));
        Assert.Equal(4, factions.GetFactionRank(Actor.ToLowerInvariant(), First.ToLowerInvariant()));
        var reads = source.Reads;
        Assert.Equal(4, factions.GetFactionRank(Actor, First));
        Assert.Equal(-1, factions.GetFactionRank("", First));
        Assert.Equal(reads, source.Reads);
        Assert.Equal(-1, factions.GetFactionRank(Second, First));
        Assert.False(factions.AddToFaction("", First));
    }

    private sealed class TestFactionRanks : IFactionRankSource
    {
        public int Reads { get; private set; }

        public int? GetBaseRank(string actorRefKey, string factionKey)
        {
            Reads++;
            return actorRefKey == Actor && factionKey == First ? 3 : null;
        }
    }

    private sealed class LiveOwner : ILiveFactionOwner
    {
        public int? Value;
        public string? CrimeFaction;
        public bool CrimeKnown;
        public int Gold;
        public int? Rank(string actor, string faction) => Value;
        public bool WriteRank(string actor, string faction, int rank) { Value = rank; return true; }
        public bool TryCrimeFaction(string actor, out string? faction) { faction = CrimeFaction; return CrimeKnown; }
        public bool SetCrimeFaction(string actor, string? faction) { CrimeFaction = faction; CrimeKnown = true; return true; }
        public int CrimeGold(string faction, bool violent) => Gold;
        public bool ModifyCrimeGold(string faction, int delta, bool violent) { Gold += delta; return true; }
    }

    [Fact]
    public void LiveFactionServiceUsesOwnerAndPreservesUnknownReads()
    {
        var owner = new LiveOwner();
        var service = new FactionService(live: owner);
        Assert.False(service.TryGetFactionRank(Actor, First, out _));
        Assert.False(service.AddToFaction(Actor, First));
        owner.Value = -1;
        Assert.True(service.TryGetFactionRank(Actor, First, out var rank));
        Assert.Equal(-1, rank);
        Assert.True(service.SetFactionRank(Actor, First, 3));
        Assert.Equal(3, owner.Value);
        owner.Value = 5;
        Assert.Equal(5, service.GetFactionRank(Actor, First));
        Assert.False(service.TryGetCrimeFaction(Actor, out _));
        Assert.True(service.SetCrimeFaction(Actor, null));
        Assert.True(service.TryGetCrimeFaction(Actor, out var faction));
        Assert.Null(faction);
        Assert.True(service.ModifyCrimeGold(First, 12));
        Assert.Equal(12, owner.Gold);
        owner.Gold = 24;
        Assert.Equal(24, service.GetCrimeGold(First));
        Assert.False(service.SetFactionAlly(First, Second));
        Assert.False(service.SetFactionEnemy(First, Second));
    }

    private sealed class RelationLiveOwner : ILiveFactionOwner
    {
        public Dictionary<(string, string), bool> Relations { get; } = new();
        public int? Rank(string actor, string faction) => null;
        public bool WriteRank(string actor, string faction, int rank) => false;
        public bool TryCrimeFaction(string actor, out string? faction) { faction = null; return false; }
        public bool SetCrimeFaction(string actor, string? faction) => false;
        public int CrimeGold(string faction, bool violent) => 0;
        public bool ModifyCrimeGold(string faction, int delta, bool violent) => false;
        public bool? AreAllied(string factionA, string factionB) =>
            Relations.TryGetValue((factionA.ToUpperInvariant(), factionB.ToUpperInvariant()), out var allied) ? allied : false;
        public bool? AreEnemies(string factionA, string factionB) =>
            Relations.TryGetValue((factionA.ToUpperInvariant(), factionB.ToUpperInvariant()), out var allied) ? !allied : false;
        public bool SetRelation(string from, string to, bool allied, bool oneWay = false)
        {
            Relations[(from.ToUpperInvariant(), to.ToUpperInvariant())] = allied;
            if (!oneWay) Relations[(to.ToUpperInvariant(), from.ToUpperInvariant())] = allied;
            return true;
        }
        public bool ClearRelation(string from, string to) => Relations.Remove((from.ToUpperInvariant(), to.ToUpperInvariant()));
    }

    [Fact]
    public void LiveFactionServiceDelegatesRelationsWhenOwnerImplementsThem()
    {
        var owner = new RelationLiveOwner();
        var service = new FactionService(live: owner);
        Assert.True(service.SetFactionAlly(First, Second));
        Assert.True(service.AreFactionsAllies(First, Second));
        Assert.True(service.AreFactionsAllies(Second, First));
        Assert.False(service.AreFactionsEnemies(First, Second));
        Assert.True(service.SetFactionEnemy(First, Second, oneWay: true));
        Assert.True(service.AreFactionsEnemies(First, Second));
        Assert.True(service.AreFactionsAllies(Second, First));
        Assert.True(service.ClearFactionRelation(First, Second));
        Assert.False(service.AreFactionsEnemies(First, Second));
        Assert.True(service.AreFactionsAllies(Second, First));
    }

    private sealed class BackwardsClipSource(AnimationClip clip) : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => clip;
    }

    private sealed class BackwardsSink : IAnimationSink
    {
        public List<bool> StartedBackwards { get; } = new();
        public List<double> Steps { get; } = new();
        public List<bool> EndedCompleted { get; } = new();
        public void Started(string refKey, AnimationClip clip) => StartedBackwards.Add(false);
        public void Started(string refKey, AnimationClip clip, bool backwards) => StartedBackwards.Add(backwards);
        public void Stepped(string refKey, AnimationClip clip, double seconds) => Steps.Add(seconds);
        public void Ended(string refKey, AnimationClip clip, bool completed) => EndedCompleted.Add(completed);
    }

    [Fact]
    public void ReferenceAnimationsPlayBackwardsStepsToZeroAndFinishes()
    {
        var clip = new AnimationClip("Open", 2.0f, [], Loops: false);
        var sink = new BackwardsSink();
        var animations = new ReferenceAnimations(new BackwardsClipSource(clip), sink);

        Assert.True(animations.Play("000123:Base.esm", "Open", null, 0, backwards: true));
        Assert.Equal([true], sink.StartedBackwards);

        animations.Advance(0.5);
        Assert.Equal(1.5, sink.Steps.Last(), 4);
        Assert.Equal(1, animations.Playing);

        var step = animations.Advance(2.0);
        Assert.Equal(0.0, sink.Steps.Last(), 4);
        Assert.Equal([true], sink.EndedCompleted);
        Assert.Equal(0, animations.Playing);
        Assert.Contains(step.Events, e => e.Name == ReferenceAnimations.DoneEvent);
    }

    [Fact]
    public void ReferenceAnimationsPlayBackwardsProcessesKeysInReverseAndRespectsOnceOnLoop()
    {
        var clip = new AnimationClip("Close", 2.0f, [new(0.5f, "Early"), new(1.0f, "Latch"), new(1.5f, "Late", Once: true)], Loops: true);
        var sink = new BackwardsSink();
        var animations = new ReferenceAnimations(new BackwardsClipSource(clip), sink);

        Assert.True(animations.Play("000123:Base.esm", "Close", "Latch", token: 42, backwards: true));
        var first = animations.Advance(1.2);
        Assert.Equal(["Late", "Latch"], first.Events.Select(e => e.Name).ToArray());
        Assert.Contains(first.Wakes, w => w.Token == 42 && w.Completed);

        var wrap = animations.Advance(1.5);
        Assert.Equal(["Early"], wrap.Events.Select(e => e.Name).ToArray());

        var secondPass = animations.Advance(0.5);
        Assert.Equal(["Latch"], secondPass.Events.Select(e => e.Name).ToArray());
        Assert.DoesNotContain(secondPass.Events, e => e.Name == "Late");
    }

    [Fact]
    public void FactionRelationsAreDirectionalAndExclusive()
    {
        var factions = new FactionService();
        Assert.False(factions.AreFactionsEnemies(First, Second));
        Assert.True(factions.SetFactionAlly(First, Second));
        Assert.True(factions.AreFactionsAllies(Second, First));
        Assert.True(factions.SetFactionEnemy(First, Second, oneWay: true));
        Assert.True(factions.AreFactionsEnemies(First, Second));
        Assert.False(factions.AreFactionsAllies(First, Second));
        Assert.True(factions.AreFactionsAllies(Second, First));
        Assert.False(factions.AreFactionsEnemies(Second, First));
        Assert.True(factions.SetFactionEnemy(First, Second));
        Assert.True(factions.AreFactionsEnemies(Second.ToLowerInvariant(), First));
        Assert.True(factions.SetFactionAlly(First, Second, oneWay: true));
        Assert.True(factions.AreFactionsEnemies(Second, First));
    }

    [Fact]
    public void CrimeGoldBucketsAreIndependentAndSaturate()
    {
        var factions = new FactionService();
        Assert.True(factions.ModifyCrimeGold(First, int.MaxValue));
        Assert.True(factions.ModifyCrimeGold(First, 1));
        Assert.True(factions.ModifyCrimeGold(First, 50, violent: true));
        Assert.Equal(int.MaxValue, factions.GetCrimeGold(First.ToLowerInvariant()));
        Assert.Equal(50, factions.GetCrimeGold(First, violent: true));
        Assert.True(factions.ModifyCrimeGold(First, int.MinValue));
        Assert.Equal(0, factions.GetCrimeGold(First));
        Assert.Equal(0, factions.GetCrimeGold(Second, violent: true));
        Assert.False(factions.ModifyCrimeGold("", 50));
    }

    [Fact]
    public void LayerOverridesAffectOnlyTheirOwnLayer()
    {
        var input = new InputLayerService();
        var first = input.CreateLayer(InputLayerFlags.Movement | InputLayerFlags.CamSwitch, "first");
        var second = input.CreateLayer(InputLayerFlags.Movement | InputLayerFlags.Menu, "second");
        Assert.True(input.SetCameraSwitchEnabled(first, true));
        Assert.True(input.SetPlayerMovementEnabled(first, true));
        Assert.True(input.IsControlEnabled(InputLayerFlags.CamSwitch));
        Assert.False(input.IsControlEnabled(InputLayerFlags.Movement));
        Assert.Equal(InputLayerFlags.Movement | InputLayerFlags.Menu, input.GetEffectiveDisabledFlags());
        Assert.True(input.SetLayerFlags(second, InputLayerFlags.Fighting));
        Assert.True(input.IsControlEnabled(InputLayerFlags.Movement));
        Assert.True(input.SetCameraSwitchEnabled(first, false));
        Assert.True(input.SetPlayerMovementEnabled(second, false));
        Assert.False(input.IsControlEnabled(InputLayerFlags.Movement | InputLayerFlags.CamSwitch));
        Assert.True(input.ReleaseLayer(first));
        Assert.False(input.ReleaseLayer(first));
        Assert.False(input.SetLayerFlags(first, InputLayerFlags.None));
        input.ClearAllLayers();
        Assert.Equal(InputLayerFlags.None, input.GetEffectiveDisabledFlags());
        Assert.True(input.CreateLayer(InputLayerFlags.None, "third") > second);
    }

    [Fact]
    public void FastTravelRequiresBothGlobalAndLayerPermission()
    {
        var input = new InputLayerService();
        Assert.True(input.IsFastTravelEnabled());
        input.CreateLayer(InputLayerFlags.FastTravel, "travel");
        Assert.True(input.SetFastTravelEnabled(true));
        Assert.False(input.IsFastTravelEnabled());
        Assert.True(input.SetFastTravelEnabled(false));
        input.ClearAllLayers();
        Assert.Equal(InputLayerFlags.FastTravel, input.GetEffectiveDisabledFlags());
        Assert.False(input.IsFastTravelEnabled());
        Assert.True(input.SetFastTravelEnabled(true));
        Assert.True(input.IsFastTravelEnabled());
    }

    [Fact]
    public void ActorPresentationKeepsAndForwardsState()
    {
        var sink = new ActorPresentationService();
        var actor = new ActorPresentationService(sink);
        Assert.True(actor.PlayIdleAnimation(Actor, First));
        Assert.True(actor.PlayGamebryoAnimation(Actor, "DoorOpen", backwards: true));
        Assert.True(actor.SendAnimationEvent(Actor, "Start"));
        Assert.True(actor.SetLookAtTarget(Actor, Second, true));
        Assert.True(actor.SetHeadTrackingEnabled(Actor, false));
        Assert.True(actor.SetExpressionOverride(Actor, 2, 0.75));
        Assert.True(actor.AttachHeadPart(Actor, First));
        Assert.True(actor.AttachHeadPart(Actor, First.ToLowerInvariant()));
        Assert.True(actor.UpdateBodyPreset(Actor, "{\"weight\":0.5}"));
        foreach (var state in new[] { actor.GetState(Actor.ToLowerInvariant()), sink.GetState(Actor) })
        {
            Assert.Equal(First, state.IdleKey);
            Assert.Equal(("DoorOpen", true), state.GamebryoAnimation);
            Assert.Equal("Start", state.LastAnimationEvent);
            Assert.Equal((Second, true), state.LookAt);
            Assert.False(state.HeadTrackingEnabled);
            Assert.Equal((2, 0.75), state.Expression);
            Assert.Equal(First, Assert.Single(state.HeadParts));
            Assert.Equal("{\"weight\":0.5}", state.BodyPresetJson);
        }
        Assert.True(actor.ClearLookAtTarget(Actor));
        Assert.True(actor.ClearExpressionOverride(Actor));
        Assert.Null(actor.GetState(Actor).LookAt);
        Assert.Null(sink.GetState(Actor).Expression);
        Assert.True(actor.GetState(Second).HeadTrackingEnabled);
    }

    [Fact]
    public void ActorPresentationForwardsPlaybackAndPreservesStateOnFailure()
    {
        var sink = new PlaybackSink();
        var actor = new ActorPresentationService(sink);
        Assert.True(actor.PlayIdleAnimation(Actor, First));
        Assert.Equal((Actor, First), sink.Idle);
        Assert.True(actor.PlayGamebryoAnimation(Actor, "Open", true));
        Assert.Equal((Actor, "Open", true), sink.Animation);
        Assert.True(actor.SendAnimationEvent(Actor, "Start"));
        Assert.Equal((Actor, "Start"), sink.Event);
        sink.Succeed = false;
        Assert.False(actor.PlayIdleAnimation(Actor, Second));
        Assert.False(actor.PlayGamebryoAnimation(Actor, "Close"));
        Assert.False(actor.SendAnimationEvent(Actor, "Stop"));
        Assert.Equal(First, actor.GetState(Actor).IdleKey);
        Assert.Equal(("Open", true), actor.GetState(Actor).GamebryoAnimation);
        Assert.Equal("Start", actor.GetState(Actor).LastAnimationEvent);
    }

    private sealed class PlaybackSink : IActorPresentationService
    {
        public bool Succeed { get; set; } = true;
        public (string, string) Idle { get; private set; }
        public (string, string, bool) Animation { get; private set; }
        public (string, string) Event { get; private set; }
        public bool PlayIdleAnimation(string actorRefKey, string idleKey) { Idle = (actorRefKey, idleKey); return Succeed; }
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) { Animation = (refKey, animName, backwards); return Succeed; }
        public bool SendAnimationEvent(string refKey, string eventName) { Event = (refKey, eventName); return Succeed; }
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => false;
        public bool ClearLookAtTarget(string actorRefKey) => false;
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => false;
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => false;
        public bool ClearExpressionOverride(string actorRefKey) => false;
        public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
    }

    [Fact]
    public void ActorPresentationRejectsInvalidStateWithoutOverwritingIt()
    {
        var actor = new ActorPresentationService();
        Assert.True(actor.UpdateBodyPreset(Actor, "{}"));
        Assert.False(actor.UpdateBodyPreset(Actor, "[]"));
        Assert.False(actor.UpdateBodyPreset(Actor, "{"));
        Assert.False(actor.SendAnimationEvent(Actor, " "));
        Assert.False(actor.PlayIdleAnimation("", First));
        Assert.False(actor.SetExpressionOverride(Actor, 2, double.NaN));
        Assert.False(actor.SetLookAtTarget(Actor, " ", false));
        Assert.Equal("{}", actor.GetState(Actor).BodyPresetJson);
        Assert.Null(actor.GetState(Actor).Expression);
        Assert.True(actor.SetLookAtTarget(Actor, Second, false));
        Assert.True(actor.SetLookAtTarget(Actor, null, false));
        Assert.Null(actor.GetState(Actor).LookAt);
    }

    [Fact]
    public void AudioServiceUsesLivePlaybackCallbacks()
    {
        var stopped = AudioPlayHandle.Invalid;
        var av = new AudioVisualService(playSound: (_, _) => new AudioPlayHandle(42),
            stopSound: handle => { stopped = handle; return true; });
        var handle = av.PlaySound(First, Actor);
        Assert.Equal(new AudioPlayHandle(42), handle);
        Assert.True(av.StopSound(handle));
        Assert.Equal(handle, stopped);
    }

    [Fact]
    public void RadioReadsFollowTheAttachedSink()
    {
        var sink = new AudioVisualService();
        Assert.True(sink.SetRadioStationActive(First, true));
        var av = new AudioVisualService(sink);
        Assert.True(av.IsRadioStationActive(First.ToLowerInvariant()));
        Assert.True(sink.SetRadioStationActive(First, false));
        Assert.False(av.IsRadioStationActive(First));
    }

    [Fact]
    public void AudioHandlesAreUniqueAndMusicAndRadioChangesReachTheSink()
    {
        var sink = new AudioVisualService();
        var av = new AudioVisualService(sink);
        var first = av.PlaySound(First, Actor);
        var second = av.PlaySound(First);
        Assert.True(first.IsValid);
        Assert.True(second.IsValid);
        Assert.NotEqual(first, second);
        Assert.False(av.PlaySound("").IsValid);
        Assert.False(av.StopSound(AudioPlayHandle.Invalid));
        Assert.True(av.StopSound(first));
        Assert.False(av.StopSound(first));
        Assert.False(sink.StopSound(first));
        Assert.True(av.StopSound(second));
        Assert.True(av.SetMusicTypeActive(First, true));
        Assert.True(av.SetRadioStationActive(First, true));
        Assert.True(sink.IsMusicTypeActive(First.ToLowerInvariant()));
        Assert.True(av.IsRadioStationActive(First.ToLowerInvariant()));
        Assert.True(av.SetMusicTypeActive(First, false));
        Assert.False(av.IsMusicTypeActive(First));
        Assert.True(sink.IsRadioStationActive(First));
        Assert.True(av.SetRadioStationActive(First, false));
        Assert.False(sink.IsRadioStationActive(First));
    }

    [Fact]
    public void ImageSpaceChangesSeparatePersistentAndCrossFadeState()
    {
        var sink = new AudioVisualService();
        var av = new AudioVisualService(sink);
        Assert.True(av.ApplyImageSpaceModifier(First, 0.5));
        Assert.True(av.ApplyImageSpaceModifier(Second, 0.7, 2));
        Assert.Equal((Second, 0.7), sink.CrossFadeModifier);
        Assert.False(av.ApplyImageSpaceModifier(First, 1, double.NaN));
        Assert.True(av.RemoveCrossFadeImageSpaceModifiers(2));
        Assert.Null(av.CrossFadeModifier);
        Assert.Equal(0.5, sink.GetImageSpaceStrength(First.ToLowerInvariant()));
        Assert.True(av.PopImageSpaceModifier(First, Second, 1));
        Assert.Null(sink.GetImageSpaceStrength(First));
        Assert.Equal((Second, 1.0), av.CrossFadeModifier);
        Assert.True(av.RemoveImageSpaceModifier(Second.ToLowerInvariant()));
        Assert.Null(sink.CrossFadeModifier);
        Assert.True(av.ApplyImageSpaceModifier(First));
        Assert.True(av.PopImageSpaceModifier(First));
        Assert.Null(av.GetImageSpaceStrength(First));
        Assert.True(av.TriggerScreenFade(true, 1.25, 0x12ABCDEF));
        Assert.False(av.TriggerScreenFade(false, double.PositiveInfinity));
        Assert.Equal((true, 1.25, 0x12ABCDEFu), sink.LastScreenFade);
    }

    [Fact]
    public void GeneratedRegistryDispatchesFactionAndInputCalls()
    {
        var services = new Services();
        Invoke(services, "faction", "modcrimegold", Ref(First), EngineValue.FromInt(15));
        Invoke(services, "Faction", "ModCrimeGold", Ref(First), EngineValue.FromInt(25), EngineValue.FromBool(true));
        Assert.Equal(40, Invoke(services, "Faction", "GetCrimeGold", Ref(First)).AsInt64());
        Invoke(services, "Faction", "SetCrimeGoldViolent", Ref(First), EngineValue.FromInt(30));
        Assert.Equal(30, Invoke(services, "Faction", "GetCrimeGoldViolent", Ref(First)).AsInt64());
        Assert.Equal(15, Invoke(services, "Faction", "GetCrimeGoldNonViolent", Ref(First)).AsInt64());

        var layer = Invoke(services, "InputEnableLayer", "Create");
        Assert.Equal(EngineValueKind.Reference, layer.Kind);
        Invoke(services, "InputEnableLayer", "EnableCamSwitch", layer, EngineValue.FromBool(false));
        Invoke(services, "InputEnableLayer", "EnableMovement", layer, EngineValue.FromBool(false));
        Assert.Equal(InputLayerFlags.CamSwitch | InputLayerFlags.Movement, services.InputLayers.GetEffectiveDisabledFlags());
        Invoke(services, "InputEnableLayer", "Reset", layer);
        Assert.Equal(InputLayerFlags.None, services.InputLayers.GetEffectiveDisabledFlags());
        Invoke(services, "Game", "EnableFastTravel", EngineValue.FromBool(false));
        Assert.False(Invoke(services, "Game", "IsFastTravelEnabled").AsBool());
        Assert.Equal(EngineValueKind.None, Invoke(services, "InputEnableLayer", "Delete", layer).Kind);
    }

    [Fact]
    public void GeneratedRegistryDispatchesActorAndAudioVisualCalls()
    {
        var services = new Services();
        Assert.True(InvokeActor(services, "PlayIdle", Ref(Actor), Ref(First)).AsBool());
        Assert.True(Invoke(services, "ObjectReference", "PlayAnimation", Ref(Actor), EngineValue.FromString("Start")).AsBool());
        InvokeActor(services, "SetLookAt", Ref(Actor), Ref(Second));
        InvokeActor(services, "SetHeadTracking", Ref(Actor), EngineValue.FromBool(false));
        InvokeActor(services, "ChangeHeadPart", Ref(Actor), Ref(First));
        var state = services.Presentation.GetState(Actor);
        Assert.Equal(First, state.IdleKey);
        Assert.Equal(("Start", false), state.GamebryoAnimation);
        Assert.Null(state.LastAnimationEvent);
        Assert.Equal((Second, false), state.LookAt);
        Assert.False(state.HeadTrackingEnabled);
        Assert.Equal(First, Assert.Single(state.HeadParts));
        InvokeActor(services, "ClearLookAt", Ref(Actor));
        Assert.True(services.Presentation.SetExpressionOverride(Actor, 1, 0.5));
        InvokeActor(services, "ClearExpressionOverride", Ref(Actor));
        Assert.Null(services.Presentation.GetState(Actor).LookAt);
        Assert.Null(services.Presentation.GetState(Actor).Expression);

        var sound = Invoke(services, "Sound", "Play", Ref(First), Ref(Actor));
        Assert.True(sound.AsInt64() > 0);
        Invoke(services, "Sound", "StopInstance", sound);
        Invoke(services, "MusicType", "Add", Ref(First));
        Assert.True(services.PresentationAudio.IsMusicTypeActive(First));
        Invoke(services, "MusicType", "Remove", Ref(First));
        Assert.False(services.PresentationAudio.IsMusicTypeActive(First));
        Invoke(services, "ObjectReference", "SetRadioOn", Ref(Actor));
        Assert.True(Invoke(services, "ObjectReference", "IsRadioOn", Ref(Actor)).AsBool());
        Invoke(services, "ImageSpaceModifier", "Apply", Ref(First));
        Invoke(services, "ImageSpaceModifier", "ApplyCrossFade", Ref(Second));
        Assert.Equal((Second, 1.0), services.PresentationAudio.CrossFadeModifier);
        Invoke(services, "ImageSpaceModifier", "RemoveCrossFade");
        Invoke(services, "ImageSpaceModifier", "PopTo", Ref(First), Ref(Second));
        Assert.Equal(1.0, services.PresentationAudio.GetImageSpaceStrength(Second));
        Invoke(services, "ImageSpaceModifier", "Remove", Ref(Second));
        Assert.Null(services.PresentationAudio.GetImageSpaceStrength(Second));
        Invoke(services, "Game", "FadeOutGame", EngineValue.FromBool(true), EngineValue.FromBool(false), EngineValue.FromInt(0), EngineValue.FromFloat(1.5));
        Assert.Equal((true, 1.5, 0xFFFFFFFFu), services.PresentationAudio.LastScreenFade);
    }

    [Fact]
    public void DispatchRefusesMissingServicesInvalidArgumentsAndUnsupportedOptions()
    {
        var services = new Services();
        Refused(null, "Faction", "GetCrimeGold", RefusalReason.MissingService, Ref(First));
        Refused(new Services { HasAudio = false }, "Sound", "StopInstance", RefusalReason.MissingService, EngineValue.FromInt(1));
        Refused(services, "Faction", "GetCrimeGold", RefusalReason.InvalidArgument, EngineValue.None);
        RefusedActor(services, "SetLookAt", RefusalReason.InvalidArgument, Ref(Actor));
        Refused(services, "InputEnableLayer", "Delete", RefusalReason.InvalidArgument, Ref(First));
        InvokeActor(services, "ChangeHeadPart", Ref(Actor), Ref(First));
        InvokeActor(services, "ChangeHeadPart", Ref(Actor), Ref(First), EngineValue.FromBool(true));
        Assert.Empty(services.Presentation.GetState(Actor).HeadParts);
        Assert.False(OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative("Faction", "UnregisteredNative", services, [], out _));
    }

    [Fact]
    public void DispatchAcceptsWhatTheLegacyPresentationBodiesAccept()
    {
        var services = new Services();
        Assert.Equal(EngineValueKind.None, Invoke(services, "InputEnableLayer", "Delete", Ref("InputEnableLayer:99")).Kind);
        Invoke(services, "Sound", "StopInstance", EngineValue.FromInt(99));
        Invoke(services, "ImageSpaceModifier", "ApplyCrossFade", Ref(First), EngineValue.FromInt(0));
        Assert.Equal((First, 1.0), services.PresentationAudio.CrossFadeModifier);
        Invoke(services, "ImageSpaceModifier", "PopTo", Ref(First), Ref(Second), EngineValue.FromFloat(0.5));
        Assert.Equal(0.5, services.PresentationAudio.GetImageSpaceStrength(Second));
    }

    [Fact]
    public void ActorPresentationDispatchRequiresSeparateValidReceiver()
    {
        var services = new Services();
        RefusedActor(services, "ClearLookAt", RefusalReason.InvalidArgument, EngineValue.None);
        RefusedActor(services, "ClearLookAt", RefusalReason.InvalidArgument, EngineValue.FromString(Actor));
        Assert.True(InvokeActor(services, "PlayIdle", Ref(Actor), Ref(First)).AsBool());
        Assert.Null(services.Presentation.GetState(First).IdleKey);
        Assert.Equal(First, services.Presentation.GetState(Actor).IdleKey);
    }

    [Fact]
    public void ReferencePositionDispatchUsesReceiverAndRejectsMissingNode()
    {
        var services = new Services();
        Assert.True(services.World.RegisterCell(First));
        var transform = EngineTransform.Identity with { Origin = new EngineVector3(1, 2, 3) };
        Assert.True(services.World.RegisterReference(Actor, new WorldQueryService.ReferenceState(First, Second, transform)));
        foreach (var (function, expected) in new[] { ("GetPositionX", 1d), ("GetPositionY", 2d), ("GetPositionZ", 3d) })
        {
            Assert.True(OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative("ObjectReference", function,
                new PapyrusNativeContext(Ref(Actor), services), [], out var result));
            Assert.Equal(expected, result.Real);
            Assert.Throws<InvalidOperationException>(() => OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative("ObjectReference", function,
                new PapyrusNativeContext(Ref(Second), services), [], out _));
        }
    }

    [Fact]
    public void GeneratedInventoryDispatchUsesTheInventoryService()
    {
        var services = new Services();
        Assert.Equal(EngineValueKind.None, InvokeOn(services, "ObjectReference", "AddItem", Ref(First), Ref(Second), EngineValue.FromInt(3)).Kind);
        Assert.Equal(3, InvokeOn(services, "ObjectReference", "GetItemCount", Ref(First), Ref(Second)).AsInt64());
        InvokeOn(services, "ObjectReference", "RemoveItem", Ref(First), Ref(Second), EngineValue.FromInt(1), EngineValue.FromBool(true), Ref(Actor));
        Assert.Equal(2, InvokeOn(services, "ObjectReference", "GetItemCount", Ref(First), Ref(Second)).AsInt64());
        Assert.Equal(1, InvokeOn(services, "ObjectReference", "GetItemCount", Ref(Actor), Ref(Second)).AsInt64());
        InvokeOn(services, "ObjectReference", "RemoveAllItems", Ref(Actor), Ref(First));
        Assert.Equal(3, InvokeOn(services, "ObjectReference", "GetItemCount", Ref(First), Ref(Second)).AsInt64());
        Assert.Equal(0, InvokeOn(services, "ObjectReference", "GetItemCount", Ref(Actor), Ref(Second)).AsInt64());
        Assert.Equal(EngineValueKind.None, InvokeOn(services, "ObjectReference", "AddItem", Ref(First), EngineValue.None).Kind);
        Assert.Throws<UnimplementedNativeException>(() => InvokeOn(services, "ObjectReference", "GetItemCount", EngineValue.None, Ref(Second)));
    }

    [Fact]
    public void GeneratedEquipmentDispatchUsesTheInventoryService()
    {
        var services = new Services();
        InvokeOn(services, "ObjectReference", "AddItem", Ref(Actor), Ref(Second));
        InvokeOn(services, "Actor", "EquipItem", Ref(Actor), Ref(Second), EngineValue.FromBool(true));
        Assert.True(InvokeOn(services, "Actor", "IsEquipped", Ref(Actor), Ref(Second)).AsBool());
        InvokeOn(services, "Actor", "UnequipItem", Ref(Actor), Ref(Second));
        Assert.False(InvokeOn(services, "Actor", "IsEquipped", Ref(Actor), Ref(Second)).AsBool());
    }

    private static EngineValue InvokeOn(IEngineServices? services, string script, string function, EngineValue receiver, params EngineValue[] arguments)
    {
        Assert.True(OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative(script, function,
            new PapyrusNativeContext(receiver, services), arguments, out var result));
        return result;
    }

    private static EngineValue InvokeActor(IEngineServices? services, string function, EngineValue receiver, params EngineValue[] arguments)
    {
        Assert.True(OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative("Actor", function,
            new PapyrusNativeContext(receiver, services), arguments, out var result));
        return result;
    }

    private static void RefusedActor(IEngineServices? services, string function, RefusalReason reason, EngineValue receiver, params EngineValue[] arguments)
    {
        var refusal = Assert.Throws<UnimplementedNativeException>(() => InvokeActor(services, function, receiver, arguments));
        Assert.Equal("Actor." + function, refusal.Key);
        Assert.Equal(reason, refusal.Reason);
    }

    private static EngineValue Ref(string key) => EngineValue.FromReference(new EngineRefHandle(key));

    private static EngineValue Invoke(IEngineServices? services, string script, string function, params EngineValue[] arguments)
    {
        Assert.True(OpenCwPapyrusGeneratedRegistry.TryDispatchPapyrusNative(script, function, services, arguments, out var result));
        return result;
    }

    private static void Refused(IEngineServices? services, string script, string function, RefusalReason reason, params EngineValue[] arguments)
    {
        var refusal = Assert.Throws<UnimplementedNativeException>(() => Invoke(services, script, function, arguments));
        Assert.Equal(CompatibilitySurfaceKind.PapyrusNative, refusal.Surface);
        Assert.Equal(script + "." + function, refusal.Key);
        Assert.Equal(reason, refusal.Reason);
    }

    private sealed class Services : IEngineServices
    {
        public ActorPresentationService Presentation { get; } = new();
        public AudioVisualService PresentationAudio { get; } = new();
        public bool HasAudio { get; init; } = true;
        public WorldQueryService World { get; } = new();
        public IWorldQueryService WorldQuery => World;
        public IWorldMutationService WorldMutation => null!;
        public IActorStateService ActorState => null!;
        public IActorPresentationService ActorPresentation => Presentation;
        public IFactionService Factions { get; } = new FactionService();
        public IInputLayerService InputLayers { get; } = new InputLayerService();
        public IInventoryService Inventory { get; } = new InventoryService();
        public IQuestSceneService QuestScenes => null!;
        public IAudioVisualService AudioVisual => HasAudio ? PresentationAudio : null!;
        public IUiMenuService UiMenus => null!;

        public bool TryGetService(EngineServiceSlot slot, out object? service)
        {
            service = slot switch
            {
                EngineServiceSlot.Faction => Factions,
                EngineServiceSlot.Inventory => Inventory,
                _ => null,
            };
            return service is not null;
        }
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class SceneReviewFixTests : HostFixture
{
    private const string Quest = "027411:Test.esm";
    private const string SceneA = "03467E:Test.esm";
    private const string SceneB = "03467F:Test.esm";

    [Theory]
    [MemberData(nameof(TestHosts.HostKinds), MemberType = typeof(TestHosts))]
    public void GetOwningQuestFeedsAQuestNative(HostKind kind)
    {
        var gate = TestHosts.Gate((SceneNativeAdapters.SystemKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(kind, gate,
            TestHosts.Stub("Quest", null, "Function Start() native", "Function Stop() native", "Function Reset() native", "Function CompleteQuest() native",
                "Function SetActive(Bool abActive) native", "Bool Function SetStage(Int aiStage) native"),
            TestHosts.Stub("Scene", null, "Function Start() native", "Function ForceStart() native", "Function Stop() native", "bool Function IsPlaying() native",
                "Quest Function GetOwningQuest() native"),
            TestHosts.Stub("Probe", null, "Scene Function MakeScene() global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nBool Function Stage()\n  Return Probe.MakeScene().GetOwningQuest().SetStage(10)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "MakeScene"), _ => PapyrusValue.FromObject(new EngineObjectReference(SceneA)));
        var world = new FakeWorld();
        var runtime = new SceneRuntime(key => Def(key), world);
        new SceneNativeAdapters(host, gate, runtime, world, _ => { }).Bind();
        var machine = new QuestStateMachine(gate);
        machine.Bind(host, new[] { Quest });
        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);

        var result = host.RunEvent(instance, "Stage");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(result.Value.Flag);
        Assert.Equal(10, machine.StageOf(Quest));
    }

    [Fact]
    public void AFailingSceneIsNamedMarkedFailedRemovedAndDoesNotStopTheOtherScene()
    {
        var world = new FakeWorld { Throwing = "Boom" };
        var log = new List<string>();
        var runtime = new SceneRuntime(Def, world, log.Add);
        runtime.Start(SceneA);
        runtime.Start(SceneB);

        runtime.Tick(0.5);
        runtime.Tick(0.5);
        runtime.Tick(5);

        Assert.True(runtime.ReportOf(SceneA)!.Failed);
        Assert.False(runtime.ReportOf(SceneA)!.Completed);
        Assert.False(runtime.IsPlaying(SceneA));
        Assert.Equal(1, world.SpeakCalls["Boom"]);
        Assert.Contains(log, line => line.Contains(SceneA) && line.Contains("failed") && line.Contains("Dialogue#Boom"));
        Assert.True(runtime.ReportOf(SceneB)!.Completed);
        Assert.False(runtime.ReportOf(SceneB)!.Failed);
    }

    [Fact]
    public void AFailingEndStageFailsTheRunInsteadOfThrowingFromTick()
    {
        var world = new FakeWorld { ThrowOnStage = true };
        var runtime = new SceneRuntime(Def, world);
        runtime.Start(SceneB);

        runtime.Tick(5);
        runtime.Tick(5);

        Assert.True(runtime.ReportOf(SceneB)!.Failed);
        Assert.False(runtime.ReportOf(SceneB)!.Completed);
        Assert.False(runtime.IsPlaying(SceneB));
    }

    [Fact]
    public void StopStillRemovesTheRunWhenReleasingAPackageThrows()
    {
        var world = new FakeWorld { ThrowOnEnd = true };
        var runtime = new SceneRuntime(key => new SceneDef(key, Quest, new[] { new ScenePhaseDef(0, "", null, null) },
            new[] { new SceneActionDef("Package#1", SceneActionKind.Package, 1, 0, 0, true, "P0:Test.esm", 0), new SceneActionDef("Timer#2", SceneActionKind.Timer, -1, 0, 0, false, null, 99) }, null, null), world);
        runtime.Start(SceneA);
        runtime.Tick(1);

        Assert.True(runtime.Stop(SceneA));

        Assert.False(runtime.IsPlaying(SceneA));
    }

    [Fact]
    public void SceneKeysCompareAsFormKeysSoPluginCaseDoesNotSplitARun()
    {
        var runtime = new SceneRuntime(Def, new FakeWorld());

        Assert.Equal(SceneStartOutcome.Started, runtime.Start("03467E:Test.esm").Outcome);

        Assert.Equal(SceneStartOutcome.AlreadyPlaying, runtime.Start("03467E:TEST.ESM").Outcome);
        Assert.True(runtime.IsPlaying("03467e:test.esm"));
    }

    [Fact]
    public void ForcedAliasesOfAResetQuestAreDroppedAndOthersKept()
    {
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "T:Test.esm") }, _ => "fill");
        resolver.ForceRefTo(Quest, 1, "forced");
        resolver.ForceRefTo("000001:Other.esm", 1, "other");
        var gate = TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY"));
        var machine = new QuestStateMachine(gate);
        machine.QuestReset += resolver.ClearQuest;
        machine.Apply(Quest, QuestNative.Start);
        Assert.Equal("forced", resolver.Resolve(Quest, 1));

        machine.Apply(Quest, QuestNative.Reset);

        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal("other", resolver.Resolve("000001:Other.esm", 1));
    }

    [Fact]
    public void StoppingAQuestEmptiesItsAliasesAndARestartKeepsWhatWasForcedWhileStopped()
    {
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "T:Test.esm") }, _ => "fill");
        var machine = new QuestStateMachine(TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY")));
        var changed = new List<string>();
        resolver.AliasChanged += changed.Add;
        resolver.Follow(machine);
        machine.Apply(Quest, QuestNative.Start);
        resolver.ForceRefTo(Quest, 2, "forced");
        changed.Clear();
        Assert.True(resolver.HoldsAny(Quest));

        machine.Apply(Quest, QuestNative.Stop);

        Assert.Null(resolver.Resolve(Quest, 1));
        Assert.Null(resolver.Resolve(Quest, 2));
        Assert.False(resolver.HoldsAny(Quest));
        Assert.Equal(new[] { Quest }, changed);

        resolver.ForceRefTo(Quest, 2, "again");
        machine.Apply(Quest, QuestNative.Start);

        Assert.Equal("again", resolver.Resolve(Quest, 2));
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
    }

    [Fact]
    public void AStopMadeByALoadKeepsTheAliasValues()
    {
        var resolver = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        var machine = new QuestStateMachine(TestHosts.Gate((QuestStateMachine.LifecycleKey, "ENGINE_POLICY")));
        resolver.Follow(machine, () => true);
        machine.Apply(Quest, QuestNative.Start);
        resolver.ForceRefTo(Quest, 1, "forced");

        machine.Apply(Quest, QuestNative.Stop);

        Assert.Equal("forced", resolver.Resolve(Quest, 1));
    }

    [Fact]
    public void StopAllReleasesEveryRunAndSetsNoEndStage()
    {
        var world = new FakeWorld();
        var runtime = new SceneRuntime(Def, world);
        runtime.Start(SceneA);
        runtime.Start(SceneB);
        runtime.Tick(0.5);

        runtime.StopAll();

        Assert.False(runtime.IsPlaying(SceneA));
        Assert.False(runtime.IsPlaying(SceneB));
        Assert.True(runtime.ReportOf(SceneA)!.Stopped);
        Assert.Empty(world.Stages);
        Assert.Equal(2, world.Stops.Count);
        runtime.Tick(5);
        Assert.Empty(world.Stages);
    }

    [Fact]
    public void ClearAllDropsForcedAliasesAndTheFillCache()
    {
        var calls = 0;
        var resolver = new QuestAliasResolver(quest => { calls++; return new[] { new AliasFillDef(quest, 1, false, "T:Test.esm") }; }, _ => "fill");
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal(1, calls);
        resolver.ForceRefTo(Quest, 2, "forced");
        Assert.Equal("forced", resolver.Resolve(Quest, 2));

        resolver.ClearAll();

        Assert.Null(resolver.Resolve(Quest, 2));
        Assert.Equal(2, calls);
        resolver.InvalidateFills();
        resolver.Resolve(Quest, 1);
        Assert.Equal(3, calls);
    }

    [Fact]
    public void AChangedEnvironmentVersionDropsTheCachedFillsAndAnEmptyListIsNeverCached()
    {
        object environment = new();
        var calls = 0;
        var empty = true;
        var resolver = new QuestAliasResolver(quest => { calls++; return empty ? Array.Empty<AliasFillDef>() : new[] { new AliasFillDef(quest, 1, false, "T:Test.esm") }; }, _ => "fill", () => environment);

        Assert.Null(resolver.Resolve(Quest, 1));
        empty = false;
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal(2, calls);
        environment = new object();
        Assert.Equal("fill", resolver.Resolve(Quest, 1));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void AForcedAliasResolvesWithoutTouchingTheEnvironmentVersionOrFills()
    {
        var resolver = new QuestAliasResolver(_ => throw new InvalidOperationException("no records"), _ => "fill", () => throw new InvalidOperationException("no records"));
        resolver.ForceRefTo(Quest, 1, "forced");

        Assert.Equal("forced", resolver.Resolve(Quest, 1));
    }

    [Fact]
    public void QuestKeysOfDifferentCaseShareOneForcedSlot()
    {
        var resolver = new QuestAliasResolver(quest => new[] { new AliasFillDef(quest, 1, false, "T:Test.esm") }, _ => "fill");
        resolver.ForceRefTo("027411:Test.esm", 1, "forced");

        Assert.Equal("forced", resolver.Resolve("027411:TEST.ESM", 1));
        resolver.Clear("027411:TEST.ESM", 1);
        Assert.Null(resolver.Resolve("027411:test.esm", 1));
        resolver.ForceRefTo("027411:Test.esm", 1, "again");
        resolver.ClearQuest("027411:TEST.ESM");
        Assert.Equal("fill", resolver.Resolve("027411:Test.esm", 1));
    }

    private static SceneDef TwoPhases(string key, params SceneActionDef[] actions) =>
        new(key, Quest, new[] { new ScenePhaseDef(0, "", null, null), new ScenePhaseDef(1, "", null, null) }, actions, null, 10);

    private static SceneActionDef Line(string topic, int phase) => new($"Dialogue#{topic}", SceneActionKind.Dialogue, 1, phase, phase, false, topic, 0);

    [Fact]
    public void AFrameHitchStartsTheNextPhaseAtTheClockOfTheFrameThatFinishedTheLast()
    {
        var runtime = new SceneRuntime(key => TwoPhases(key, Line("One", 0), Line("Two", 1)), new FakeWorld());
        runtime.Start(SceneA);
        runtime.Tick(0.1);

        runtime.Tick(10);

        var phase = runtime.Trace.Single(e => e.Kind == "phase-start" && e.Phase == 1);
        Assert.Equal(runtime.Now, phase.At, 6);
        Assert.False(runtime.ReportOf(SceneA)!.Completed);
        runtime.Tick(1.5);
        Assert.True(runtime.ReportOf(SceneA)!.Completed);
    }

    [Fact]
    public void AStoppedSceneStartsAgainCleanWithAFreshReport()
    {
        var world = new FakeWorld();
        var runtime = new SceneRuntime(key => TwoPhases(key, Line("One", 0), Line("Two", 1)), world);
        runtime.Start(SceneA);
        runtime.Tick(0.5);
        Assert.True(runtime.Stop(SceneA));
        var first = runtime.ReportOf(SceneA)!;
        Assert.Equal(new[] { 10 }, world.Stages);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(SceneA).Outcome);
        runtime.Tick(0.5);
        runtime.Tick(5);
        runtime.Tick(5);

        var second = runtime.ReportOf(SceneA)!;
        Assert.NotSame(first, second);
        Assert.True(first.Stopped);
        Assert.True(second.Completed);
        Assert.False(second.Stopped);
        Assert.Equal(2, second.Spoken);
        Assert.Equal(new[] { 10, 10 }, world.Stages);
    }

    [Fact]
    public void AFailureInBeginMidPhaseReleasesTheEarlierActionAndSetsNoStage()
    {
        var world = new FakeWorld { Throwing = "Boom" };
        var runtime = new SceneRuntime(key => TwoPhases(key, Line("One", 0), Line("Boom", 0)), world);
        runtime.Start(SceneA);

        runtime.Tick(0.5);
        runtime.Tick(5);

        var report = runtime.ReportOf(SceneA)!;
        Assert.True(report.Failed);
        Assert.False(runtime.IsPlaying(SceneA));
        Assert.Equal(1, report.Spoken);
        Assert.Equal(new[] { $"scene {SceneA} action Dialogue#One" }, world.Stops);
        Assert.Empty(world.Stages);
        Assert.Equal(1, world.SpeakCalls["Boom"]);
    }

    private static SceneDef? Def(string key) => key.ToUpperInvariant() switch
    {
        "03467E:TEST.ESM" => new SceneDef(key, Quest, new[] { new ScenePhaseDef(0, "", null, null) },
            new[] { new SceneActionDef("Dialogue#Boom", SceneActionKind.Dialogue, 1, 0, 0, false, "Boom", 0) }, null, 10),
        "03467F:TEST.ESM" => new SceneDef(key, Quest, new[] { new ScenePhaseDef(0, "", null, null) },
            new[] { new SceneActionDef("Dialogue#Ok", SceneActionKind.Dialogue, 1, 0, 0, false, "Ok", 0) }, null, 10),
        _ => null,
    };

    private sealed class FakeWorld : ISceneWorld
    {
        public string? Throwing { get; init; }

        public bool ThrowOnStage { get; init; }

        public bool ThrowOnEnd { get; init; }

        public Dictionary<string, int> SpeakCalls { get; } = new();

        public List<string> Stops { get; } = new();

        public List<int> Stages { get; } = new();

        public string? ResolveActor(string quest, int alias) => "A1:Test.esm";

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            SpeakCalls[topic] = SpeakCalls.GetValueOrDefault(topic) + 1;
            if (topic == Throwing) throw new InvalidOperationException("voice exploded");
            return new SpeechResult(SpeechStatus.Spoken, 1, "");
        }

        public void StopSpeech(string context, string actor) => Stops.Add(context);

        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");

        public void EndPackage(string package, string? actor, object? invocation)
        {
            if (ThrowOnEnd) throw new InvalidOperationException("package end exploded");
        }

        public bool SetStage(string quest, int stage)
        {
            Stages.Add(stage);
            return ThrowOnStage ? throw new InvalidOperationException("stage exploded") : true;
        }
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;

public sealed class ReferenceAdoptionPortTests : HostFixture
{
    private const string Actor = "000A10:Base.esm";
    private const string Helmet = "000B01:Base.esm";
    private const string Suit = "000B03:Base.esm";
    private const string Mod = "000C01:Base.esm";
    private const string Hardened = "0000E1:Base.esm";
    private const string AliasQuest = "000123:Base.esm";
    private static readonly string[] Forms = { Helmet, Suit, Mod, Hardened };

    private sealed class Side
    {
        public Side(bool seedMod, bool wornMod = false)
        {
            Mods = new ObjectModStack(_ =>
            {
                ModReads++;
                return Array.Empty<OmodPropertyEntry>();
            }, _ => false, (_, _) => false);
            if (wornMod) Assert.True(Mods.Attach(Actor, Helmet, Mod));
            Equipment.Equip(Actor, Helmet, new EquipSlot(1u << 0, false), false);
            Equipment.Equip(Actor, Suit, new EquipSlot((1u << 1) | (1u << 2), false), false);
            if (seedMod) Assert.True(Mods.Attach(Actor, ObjectModStack.Self, Mod));
        }

        public ActorEquipment Equipment { get; } = new();
        public ReferenceItemEvents Events { get; } = new(new EventRegistrations());
        public ObjectModStack Mods { get; }
        public int ModReads { get; private set; }
        public HeldItems Held { get; } = new HeldItems().With(Actor, (Helmet, 1));
        public int KeywordReads { get; private set; }

        public IReadOnlyCollection<string>? Keywords(string item)
        {
            KeywordReads++;
            return item == Helmet ? new[] { Hardened } : null;
        }

        public string[] Worn => Equipment.WornBy(Actor).ToArray();
        public string[] EventNames => Events.Queued.Select(queued => queued.Name).ToArray();
        public string[] SelfMods => Mods.ModsOf(Actor, ObjectModStack.Self).ToArray();
        public string[] HelmetMods => Mods.ModsOf(Actor, Helmet).ToArray();
    }

    private sealed record Run(long[] Reported, Side Ran, Side Idle, int Adopted);

    private static EquipSlot? NoSlot(string item) => null;

    private sealed class NoClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => null;
    }

    private static EngineServicesContainer Services(Side service, QuestSceneService quests, ReferenceAnimations? animations = null) =>
        new(new WorldQueryService(), new WorldMutationService(new WorldQueryService()), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(),
            new LiveInventoryService(service.Held, service.Equipment, service.Mods, service.Events, NoSlot, _ => null, service.Keywords, (_, _) => { }),
            quests, new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
                new CustomEventRegistry(), () => animations, () => null, () => service.Mods, () => null, () => null),
        };

    private Run Play(bool adopt, string body, bool seedMod = false, bool enableBeforeBind = false, bool fillAlias = false, bool wornMod = false)
    {
        var reported = new List<long>();
        var gate = TestHosts.Gate((EquipmentNativeAdapters.SystemKey, "APPROXIMATED"), (ObjectModNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", null,
                "bool Function AttachModToInventoryItem(Form akItem, Form akMod) native",
                "bool Function AttachMod(Form akMod, int index = 0) native",
                "Function RemoveMod(Form akMod) native",
                "Function RemoveAllMods() native",
                "Form[] Function GetAllMods() native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function UnequipAll() native",
                "Function UnequipItemSlot(int aiSlot) native",
                "bool Function WornHasKeyword(Form akKeyword) native"),
            TestHosts.Stub("Probe", null,
                "Actor Function Wearer() global native",
                "Actor Function Alias() global native",
                "Form Function AliasForm() global native",
                "Form Function F(int i) global native",
                "Function Report(bool value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  Actor a = Probe.Wearer()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Wearer"), _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Alias"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(AliasQuest, 1)) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "AliasForm"), _ => PapyrusValue.FromObject(
            new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(AliasQuest, 1))));
        host.RegisterNative(new NativeId("Probe", "F"), arguments => PapyrusValue.FromObject(new EngineObjectReference(Forms[arguments[0].Integer])));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { reported.Add(arguments[0].Flag ? 1 : 0); return PapyrusValue.None; });

        var legacy = new Side(seedMod, wornMod);
        var service = new Side(seedMod, wornMod);
        var quests = new QuestSceneService();
        if (fillAlias) Assert.True(quests.ForceAliasToReference(AliasQuest, "1", Actor));
        var services = Services(service, quests);

        var adopted = enableBeforeBind ? ReferenceServiceAdoption.Enable((RadicleScriptHost)host, services) : 0;
        new EquipmentNativeAdapters(host, gate, new EquipmentNativeState(legacy.Equipment, legacy.Held, null, legacy.Events), new EquipmentNativeCombat(NoSlot, legacy.Keywords)).Bind();
        new ObjectModNativeAdapters(host, gate, legacy.Mods, legacy.Held).Bind();
        if (adopt) adopted = ReferenceServiceAdoption.Enable((RadicleScriptHost)host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        return adopt ? new Run(reported.ToArray(), service, legacy, adopted) : new Run(reported.ToArray(), legacy, service, adopted);
    }

    private (Run Generated, Run Legacy) Both(string body, bool seedMod = false)
    {
        var generated = Play(true, body, seedMod);
        var legacy = Play(false, body, seedMod);
        Assert.Equal(8, generated.Adopted);
        Assert.Equal(legacy.Reported, generated.Reported);
        Assert.Equal(legacy.Ran.Worn, generated.Ran.Worn);
        Assert.Equal(legacy.Ran.EventNames, generated.Ran.EventNames);
        Assert.Equal(legacy.Ran.SelfMods, generated.Ran.SelfMods);
        Assert.Equal(legacy.Ran.HelmetMods, generated.Ran.HelmetMods);
        Assert.Equal(legacy.Idle.Worn, generated.Idle.Worn);
        Assert.Equal(legacy.Idle.SelfMods, generated.Idle.SelfMods);
        Assert.Equal(0, generated.Idle.KeywordReads);
        Assert.Empty(generated.Idle.EventNames);
        Assert.Empty(generated.Idle.HelmetMods);
        return (generated, legacy);
    }

    [Fact]
    public void UnequipAllTakesEveryWornPieceOffThroughTheInventoryService()
    {
        var (generated, _) = Both("  a.UnequipAll()\n");

        Assert.Empty(generated.Ran.Worn);
        Assert.Equal(new[] { ReferenceItemEvents.Unequipped, ReferenceItemEvents.Unequipped }, generated.Ran.EventNames);
        Assert.Equal(new[] { Helmet, Suit }, generated.Idle.Worn);
    }

    [Fact]
    public void UnequipItemSlotTakesOffOnlyThePieceOnThatSlotThroughTheInventoryService()
    {
        var (generated, _) = Both("  a.UnequipItemSlot(2)\n  a.UnequipItemSlot(40)\n");

        Assert.Equal(new[] { Helmet }, generated.Ran.Worn);
        Assert.Equal(new[] { ReferenceItemEvents.Unequipped }, generated.Ran.EventNames);
        Assert.Equal(new[] { Helmet, Suit }, generated.Idle.Worn);
    }

    [Fact]
    public void WornHasKeywordReadsWornRecordKeywordsThroughTheInventoryService()
    {
        var (generated, legacy) = Both(
            "  Probe.Report(a.WornHasKeyword(Probe.F(3)))\n  Probe.Report(a.WornHasKeyword(Probe.F(2)))\n  Probe.Report(a.WornHasKeyword(None))\n");

        Assert.Equal(new long[] { 1, 0, 0 }, generated.Reported);
        Assert.True(generated.Ran.KeywordReads > 0);
        Assert.Equal(legacy.Ran.KeywordReads, generated.Ran.KeywordReads);
    }

    [Fact]
    public void WornHasKeywordReadsNoObjectModRecordsOnEitherPath()
    {
        const string body = "  Probe.Report(a.WornHasKeyword(Probe.F(3)))\n  Probe.Report(a.WornHasKeyword(Probe.F(2)))\n";
        var generated = Play(true, body, wornMod: true);
        var legacy = Play(false, body, wornMod: true);

        Assert.Equal(new long[] { 1, 0 }, generated.Reported);
        Assert.Equal(legacy.Reported, generated.Reported);
        Assert.Equal(legacy.Ran.KeywordReads, generated.Ran.KeywordReads);
        Assert.Equal(1, legacy.Ran.ModReads);
        Assert.Equal(1, generated.Ran.ModReads);
        Assert.Equal(1, generated.Idle.ModReads);
    }

    [Fact]
    public void AttachModWritesTheScriptHostStateStackOnce()
    {
        var (generated, _) = Both(
            "  Probe.Report(a.AttachMod(Probe.F(2)))\n  Probe.Report(a.AttachMod(Probe.F(2), 1))\n  Probe.Report(a.AttachMod(None))\n");

        Assert.Equal(new long[] { 1, 0, 0 }, generated.Reported);
        Assert.Equal(new[] { Mod }, generated.Ran.SelfMods);
        Assert.Empty(generated.Idle.SelfMods);
    }

    [Fact]
    public void AttachModToInventoryItemNeedsAHeldItemThroughTheInventoryService()
    {
        var (generated, _) = Both(
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(0), Probe.F(2)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(1), Probe.F(2)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(None, Probe.F(2)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(0), None))\n");

        Assert.Equal(new long[] { 1, 0, 0, 0 }, generated.Reported);
        Assert.Equal(new[] { Mod }, generated.Ran.HelmetMods);
        Assert.Empty(generated.Ran.SelfMods);
    }

    [Fact]
    public void RemoveModTakesTheModOffTheScriptHostStateStack()
    {
        var (generated, _) = Both("  a.RemoveMod(None)\n  a.RemoveMod(Probe.F(3))\n  a.RemoveMod(Probe.F(2))\n", seedMod: true);

        Assert.Empty(generated.Ran.SelfMods);
        Assert.Equal(new[] { Mod }, generated.Idle.SelfMods);
    }

    [Fact]
    public void RemoveAllModsClearsTheScriptHostStateStack()
    {
        var (generated, _) = Both("  a.RemoveAllMods()\n", seedMod: true);

        Assert.Empty(generated.Ran.SelfMods);
        Assert.Equal(new[] { Mod }, generated.Idle.SelfMods);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQuestAliasReceiverStaysOnTheLegacyBodyOnceAdopted(bool filled)
    {
        var run = Play(true,
            "  Actor b = Probe.Alias()\n  b.UnequipAll()\n  b.UnequipItemSlot(2)\n  b.RemoveMod(Probe.F(2))\n  b.RemoveAllMods()\n" +
            "  Probe.Report(b.WornHasKeyword(Probe.F(3)))\n  Probe.Report(b.AttachMod(Probe.F(2)))\n" +
            "  Probe.Report(b.AttachModToInventoryItem(Probe.F(0), Probe.F(2)))\n", seedMod: true, fillAlias: filled);

        Assert.Equal(8, run.Adopted);
        Assert.Equal(new long[] { 0, 0, 0 }, run.Reported);
        foreach (var side in new[] { run.Ran, run.Idle })
        {
            Assert.Equal(new[] { Helmet, Suit }, side.Worn);
            Assert.Equal(new[] { Mod }, side.SelfMods);
            Assert.Empty(side.HelmetMods);
            Assert.Empty(side.EventNames);
            Assert.Equal(0, side.KeywordReads);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQuestAliasArgumentStaysOnTheLegacyBodyOnceAdopted(bool filled)
    {
        var run = Play(true,
            "  a.RemoveMod(Probe.AliasForm())\n  Probe.Report(a.WornHasKeyword(Probe.AliasForm()))\n  Probe.Report(a.AttachMod(Probe.AliasForm()))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.AliasForm(), Probe.F(2)))\n" +
            "  Probe.Report(a.AttachModToInventoryItem(Probe.F(0), Probe.AliasForm()))\n", seedMod: true, fillAlias: filled);

        Assert.Equal(8, run.Adopted);
        Assert.Equal(new long[] { 0, 0, 0, 0 }, run.Reported);
        foreach (var side in new[] { run.Ran, run.Idle })
        {
            Assert.Equal(new[] { Helmet, Suit }, side.Worn);
            Assert.Equal(new[] { Mod }, side.SelfMods);
            Assert.Empty(side.HelmetMods);
            Assert.Empty(side.EventNames);
            Assert.Equal(0, side.KeywordReads);
        }
    }

    private (bool Completed, int Ran, int Idle, int Adopted) StopListening(bool adopt, int senderKind)
    {
        var gate = TestHosts.Gate((ReferenceAnimationNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null,
                "bool Function RegisterForAnimationEvent(ObjectReference akSender, string asEventName) native",
                "Function UnregisterForAnimationEvent(ObjectReference akSender, string asEventName) native"),
            TestHosts.Stub("ObjectReference", "ScriptObject"),
            new ScriptSpec("Listener",
                "Scriptname Listener extends ObjectReference\nFunction StopListening(ObjectReference akSender)\n" +
                "  UnregisterForAnimationEvent(akSender, \"Latch\")\nEndFunction\n")));
        var legacy = new ReferenceAnimations(new NoClips());
        var service = new ReferenceAnimations(new NoClips());
        var quests = new QuestSceneService();
        if (senderKind == 1) Assert.True(quests.ForceAliasToReference(AliasQuest, "1", Actor));
        var services = Services(new Side(false), quests, service);
        new ReferenceAnimationEventNativeAdapters(host, gate, legacy,
            (quest, alias) => quests.ResolveAlias(quest, alias.ToString(CultureInfo.InvariantCulture))).Bind();
        var adopted = adopt ? ReferenceServiceAdoption.Enable((RadicleScriptHost)host, services) : 0;

        var sender = senderKind switch
        {
            0 => PapyrusValue.FromObject(new EngineObjectReference(Actor)),
            1 or 2 => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(AliasQuest, 1))),
            _ => PapyrusValue.None,
        };
        var listener = host.Attach("Listener");
        Assert.True(host.Initialize(listener).Completed);
        foreach (var table in new[] { legacy, service }) Assert.True(table.Register(listener, sender, Actor, "Latch"));
        var completed = host.RunEvent(listener, "StopListening", sender).Completed;
        return adopt ? (completed, service.Registered, legacy.Registered, adopted) : (completed, legacy.Registered, service.Registered, adopted);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void UnregisterForAnimationEventDropsTheRegistrationThroughTheScriptHostState(int senderKind, bool completes)
    {
        var generated = StopListening(true, senderKind);
        var legacy = StopListening(false, senderKind);

        Assert.Equal(1, generated.Adopted);
        Assert.Equal(completes, generated.Completed);
        Assert.Equal(completes ? 0 : 1, generated.Ran);
        Assert.Equal(1, generated.Idle);
        Assert.Equal((legacy.Completed, legacy.Ran, legacy.Idle), (generated.Completed, generated.Ran, generated.Idle));
    }

    [Fact]
    public void EnablingBeforeTheLegacyBinderAdoptsNothing()
    {
        var run = Play(false, "  a.UnequipAll()\n  a.RemoveAllMods()\n", seedMod: true, enableBeforeBind: true);

        Assert.Equal(0, run.Adopted);
        Assert.Empty(run.Ran.Worn);
        Assert.Empty(run.Ran.SelfMods);
        Assert.Equal(new[] { Helmet, Suit }, run.Idle.Worn);
        Assert.Equal(new[] { Mod }, run.Idle.SelfMods);
    }

    [Fact]
    public void GetAllModsReadsTypedObjectModsThroughTheScriptHostStateOnceAdopted()
    {
        var (empty, _) = Both("  Probe.Report(a.GetAllMods().Length == 0)\n");
        Assert.Equal(new long[] { 1 }, empty.Reported);

        var (seeded, _) = Both("  Form[] mods = a.GetAllMods()\n  Probe.Report(mods.Length == 1)\n", seedMod: true);
        Assert.Equal(new long[] { 1 }, seeded.Reported);
        Assert.Equal(new[] { Mod }, seeded.Ran.SelfMods);
    }

    private sealed class FakePlacer(string supported, string? scriptType, List<string> calls) : IFormPlacer
    {
        private int _next;

        public bool Supports(string baseFormKey) => baseFormKey == supported;

        public string? ScriptType(string baseFormKey) => scriptType;

        public string? Place(string receiverRefKey, string baseFormKey)
        {
            calls.Add($"{receiverRefKey}->{baseFormKey}");
            return $"dyn:{++_next}";
        }
    }

    [Fact]
    public void LinkedRefNativesReadThroughTheScriptHostStateOnceAdopted()
    {
        const string refA = "000100:Link.esm";
        const string refB = "000101:Link.esm";
        const string refC = "000102:Link.esm";
        const string kw = "000200:Link.esm";

        (string Seen, int RanCalls, int IdleCalls, int Adopted) Run(bool adopt, string body)
        {
            var seen = new List<string>();
            var gate = TestHosts.Gate((ReferenceLinkNativeAdapters.SystemKey, "ENGINE_POLICY"));
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
                TestHosts.Stub("Form"),
                TestHosts.Stub("Keyword", "Form"),
                TestHosts.Stub("ObjectReference", "Form",
                    "ObjectReference Function GetLinkedRef(Keyword apKeyword = None) native",
                    "ObjectReference Function GetNthLinkedRef(Int aiLinkedRef, Keyword apKeyword = None) native",
                    "ObjectReference[] Function GetLinkedRefChain(Keyword apKeyword = None, Int iMaxExpectedLinkedRefs = 100) native"),
                TestHosts.Stub("Probe", null,
                    "ObjectReference Function Start() global native",
                    "Keyword Function Kw() global native",
                    "Function Seen(ObjectReference r) global native"),
                new ScriptSpec("LinkCaller", "Scriptname LinkCaller\nFunction Go()\n  ObjectReference r = Probe.Start()\n" + body + "\nEndFunction\n")));
            host.RegisterNative(new NativeId("Probe", "Start"), _ => PapyrusValue.FromObject(new EngineObjectReference(refA) { ScriptType = "ObjectReference" }));
            host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference(kw) { ScriptType = "Keyword" }));
            host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
            {
                seen.Add(arguments[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.ScriptType}" : "none");
                return PapyrusValue.None;
            });

            var legacyCalls = 0;
            var serviceCalls = 0;
            string? Read(string current, string? keyword, ref int counter)
            {
                counter++;
                if (keyword is not null && keyword != kw) return null;
                return current switch
                {
                    refA => refB,
                    refB => refC,
                    refC => refA,
                    _ => null,
                };
            }

            new ReferenceLinkNativeAdapters(host, gate, (r, k) => Read(r, k, ref legacyCalls)).Bind();
            var services = Services(new Side(false), new QuestSceneService());
            ((LiveScriptHostState)services.ScriptHostState).LinkedRefSource = (r, k) => Read(r, k, ref serviceCalls);
            var adopted = adopt ? ReferenceServiceAdoption.Enable(host, services) : 0;

            var instance = host.Attach("LinkCaller");
            Assert.True(host.Initialize(instance).Completed);
            var result = host.RunEvent(instance, "Go");
            Assert.True(result.Completed, TestHosts.Describe(host, result));
            return adopt
                ? (string.Join(";", seen), serviceCalls, legacyCalls, adopted)
                : (string.Join(";", seen), legacyCalls, serviceCalls, adopted);
        }

        const string script =
            "  Probe.Seen(r.GetLinkedRef())\n" +
            "  Probe.Seen(r.GetLinkedRef(Probe.Kw()))\n" +
            "  Probe.Seen(r.GetNthLinkedRef(0))\n" +
            "  Probe.Seen(r.GetNthLinkedRef(2, Probe.Kw()))\n" +
            "  ObjectReference[] chain = r.GetLinkedRefChain(Probe.Kw(), 10)\n" +
            "  Probe.Seen(chain[0])\n" +
            "  Probe.Seen(chain[1])\n" +
            "  ObjectReference[] capped = r.GetLinkedRefChain(Probe.Kw(), 1)\n" +
            "  Probe.Seen(capped[0])\n";

        var legacy = Run(false, script);
        var adopted = Run(true, script);

        Assert.Equal(3, adopted.Adopted);
        Assert.Equal(legacy.Seen, adopted.Seen);
        Assert.Equal(
            $"{refB}|ObjectReference;{refB}|ObjectReference;{refA}|ObjectReference;{refC}|ObjectReference;{refB}|ObjectReference;{refC}|ObjectReference;{refB}|ObjectReference",
            adopted.Seen);
        Assert.True(adopted.RanCalls > 0);
        Assert.Equal(0, adopted.IdleCalls);
    }

    [Fact]
    public void GetLinkedRefChildrenReturnsDeduplicatedKeywordFilteredChildren()
    {
        const string parent = "00000100:Link.esm";
        const string childA = "00000101:Link.esm";
        const string childB = "00000102:Link.esm";
        const string childC = "00000103:Link.esm";
        const string kw = "00000200:Link.esm";
        const string otherKw = "00000201:Link.esm";

        var seen = new List<string>();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("Keyword", "Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "ObjectReference[] Function GetLinkedRefChildren(Keyword apKeyword = None) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function ParentRef() global native",
                "Keyword Function Kw() global native",
                "Keyword Function OtherKw() global native",
                "Function Count(Int n) global native",
                "Function Seen(ObjectReference r) global native"),
            new ScriptSpec("ChildCaller",
                "Scriptname ChildCaller\n" +
                "Function Go()\n" +
                "  ObjectReference p = Probe.ParentRef()\n" +
                "  ObjectReference[] untyped = p.GetLinkedRefChildren()\n" +
                "  Probe.Count(untyped.Length)\n" +
                "  Probe.Seen(untyped[0])\n" +
                "  ObjectReference[] typed = p.GetLinkedRefChildren(Probe.Kw())\n" +
                "  Probe.Count(typed.Length)\n" +
                "  Probe.Seen(typed[0])\n" +
                "  Probe.Seen(typed[1])\n" +
                "  ObjectReference[] empty = p.GetLinkedRefChildren(Probe.OtherKw())\n" +
                "  Probe.Count(empty.Length)\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "ParentRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(parent) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference(kw) { ScriptType = "Keyword" }));
        host.RegisterNative(new NativeId("Probe", "OtherKw"), _ => PapyrusValue.FromObject(new EngineObjectReference(otherKw) { ScriptType = "Keyword" }));
        host.RegisterNative(new NativeId("Probe", "Count"), args => { seen.Add($"count:{args[0].Integer}"); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "Seen"), args =>
        {
            seen.Add(args[0].Reference is EngineObjectReference form ? $"{form.Identity}|{form.ScriptType}" : "none");
            return PapyrusValue.None;
        });

        var overrides = new OpenCommonwealth.Services.Interaction.ReferenceOverrides();
        overrides.SetLink(childA, null, "100:link.esm");
        overrides.SetLink(childB, kw, parent);
        overrides.SetLink(childC, kw, "00000100:LINK.ESM");

        var services = Services(new Side(false), new QuestSceneService());
        ((LiveScriptHostState)services.ScriptHostState).LinkedRefChildrenSource = (target, keyword) =>
        {
            var list = new List<string>(overrides.ChildrenOf(target, keyword));
            if (keyword == kw) list.Add(childB.ToUpperInvariant());
            return list;
        };
        Assert.True(host.TryRegisterGeneratedNative(new NativeId("ObjectReference", "GetLinkedRefChildren"), services, NativeTargetKind.EngineObject));

        var instance = host.Attach("ChildCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Go");
        Assert.True(result.Completed, TestHosts.Describe(host, result));

        Assert.Equal(new[]
        {
            "count:1",
            $"{childA}|ObjectReference",
            "count:2",
            $"{childB}|ObjectReference",
            $"{childC}|ObjectReference",
            "count:0",
        }, seen, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AdoptedGetLinkedRefChildrenResolvesFilledQuestAliasAndRejectsUnfilled(bool fillAlias)
    {
        const string quest = "00000050:Link.esm";
        const string parent = "00000100:Link.esm";
        const string child = "00000101:Link.esm";
        const string kw = "00000200:Link.esm";

        var seen = new List<string>();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(),
            TestHosts.Stub("Form"),
            TestHosts.Stub("Keyword", "Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "ObjectReference[] Function GetLinkedRefChildren(Keyword apKeyword = None) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function AliasRef() global native",
                "Keyword Function Kw() global native",
                "Function Seen(ObjectReference r) global native"),
            new ScriptSpec("AliasChildCaller",
                "Scriptname AliasChildCaller\n" +
                "Function Go()\n" +
                "  ObjectReference[] children = Probe.AliasRef().GetLinkedRefChildren(Probe.Kw())\n" +
                "  Probe.Seen(children[0])\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "AliasRef"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(quest, 1)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Kw"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(kw) { ScriptType = "Keyword" }));
        host.RegisterNative(new NativeId("Probe", "Seen"), args =>
        {
            seen.Add(args[0].Reference is EngineObjectReference form ? form.Identity : "none");
            return PapyrusValue.None;
        });
        host.RegisterNative(new NativeId("ObjectReference", "GetLinkedRefChildren"), _ => throw new InvalidOperationException("legacy should be adopted"), NativeTargetKind.EngineObject);

        var quests = new QuestSceneService();
        if (fillAlias) Assert.True(quests.ForceAliasToReference(quest, "1", parent));
        var services = Services(new Side(false), quests);
        ((LiveScriptHostState)services.ScriptHostState).LinkedRefChildrenSource = (target, keyword) =>
            target == parent && keyword == kw ? [child] : [];
        ReferenceServiceAdoption.Enable(host, services);

        var instance = host.Attach("AliasChildCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Go");
        if (fillAlias)
        {
            Assert.True(result.Completed, TestHosts.Describe(host, result));
            Assert.Equal([child], seen, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            Assert.False(result.Completed);
            Assert.Contains("currently unfilled", host.LastNativeFailure);
        }
    }

    [Fact]
    public void PlaceAtMeSpawnsTypedDynamicReferencesThroughTheServicesOnceAdopted()
    {
        const string anchor = "000100:Place.esm";
        const string npc = "000200:Place.esm";
        const string chair = "000201:Place.esm";

        (bool Completed, string Seen, string? Failure, string[] Ran, string[] Idle, int Adopted) Run(bool adopt, string form, string call)
        {
            var seen = new List<string>();
            var gate = TestHosts.Gate((PlaceAtMeNativeAdapters.SystemKey, "APPROXIMATED"));
            var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
                TestHosts.Stub("Form"),
                TestHosts.Stub("ObjectReference", "Form",
                    "ObjectReference Function PlaceAtMe(Form akFormToPlace, Int aiCount = 1, Bool abForcePersist = false, Bool abInitiallyDisabled = false, Bool abDeleteWhenAble = true) native"),
                TestHosts.Stub("Actor", "ObjectReference"),
                TestHosts.Stub("Probe", null,
                    "ObjectReference Function Anchor() global native",
                    "Form Function Thing() global native",
                    "Function Seen(ObjectReference r) global native"),
                new ScriptSpec("PlaceCaller", "Scriptname PlaceCaller\nFunction Go()\n  Probe.Seen(" + call + ")\nEndFunction\n")));
            host.RegisterNative(new NativeId("Probe", "Anchor"), _ => PapyrusValue.FromObject(new EngineObjectReference(anchor) { ScriptType = "ObjectReference" }));
            host.RegisterNative(new NativeId("Probe", "Thing"), _ => PapyrusValue.FromObject(new EngineObjectReference(form)));
            host.RegisterNative(new NativeId("Probe", "Seen"), arguments =>
            {
                seen.Add(arguments[0].Reference is EngineObjectReference placed ? $"{placed.Identity}|{placed.Owner?.Key}|{placed.ScriptType}" : "none");
                return PapyrusValue.None;
            });

            var legacyCalls = new List<string>();
            var serviceCalls = new List<string>();
            var legacyPlacer = new FakePlacer(npc, "Actor", legacyCalls);
            var servicePlacer = new FakePlacer(npc, "Actor", serviceCalls);
            var legacyWorld = new WorldMutationService(new WorldQueryService(), legacyPlacer.Place);
            var serviceWorld = new WorldMutationService(new WorldQueryService(), servicePlacer.Place);

            new PlaceAtMeNativeAdapters(host, gate, legacyPlacer, legacyWorld).Bind();
            var services = new EngineServicesContainer(new WorldQueryService(), serviceWorld, new ActorStateService(),
                new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
                new QuestSceneService(), new AudioVisualService(), new UiMenuService())
            {
                ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
                    new CustomEventRegistry(), () => null, () => null, () => null, () => null, () => null)
                {
                    FormPlacer = servicePlacer,
                },
            };
            var adopted = adopt ? ReferenceServiceAdoption.Enable(host, services) : 0;

            var instance = host.Attach("PlaceCaller");
            Assert.True(host.Initialize(instance).Completed);
            var result = host.RunEvent(instance, "Go");
            return adopt
                ? (result.Completed, string.Join(";", seen), host.LastNativeFailure, serviceCalls.ToArray(), legacyCalls.ToArray(), adopted)
                : (result.Completed, string.Join(";", seen), host.LastNativeFailure, legacyCalls.ToArray(), serviceCalls.ToArray(), adopted);
        }

        var legacySpawn = Run(false, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 2)");
        var adoptedSpawn = Run(true, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 2)");
        Assert.Equal(1, adoptedSpawn.Adopted);
        Assert.True(adoptedSpawn.Completed, adoptedSpawn.Failure);
        Assert.Equal(legacySpawn.Seen, adoptedSpawn.Seen);
        Assert.Equal($"{PapyrusOwnerId.ForDynamicReference(npc, "dyn:2").Key}|{PapyrusOwnerId.ForDynamicReference(npc, "dyn:2").Key}|Actor", adoptedSpawn.Seen);
        Assert.Equal(legacySpawn.Ran, adoptedSpawn.Ran);
        Assert.Empty(adoptedSpawn.Idle);

        var legacyZero = Run(false, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 0)");
        var adoptedZero = Run(true, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 0)");
        Assert.True(adoptedZero.Completed, adoptedZero.Failure);
        Assert.Equal("none", adoptedZero.Seen);
        Assert.Equal(legacyZero.Seen, adoptedZero.Seen);
        Assert.Empty(adoptedZero.Ran);
        Assert.Empty(adoptedZero.Idle);

        var legacyBad = Run(false, chair, "Probe.Anchor().PlaceAtMe(Probe.Thing())");
        var adoptedBad = Run(true, chair, "Probe.Anchor().PlaceAtMe(Probe.Thing())");
        Assert.False(adoptedBad.Completed);
        Assert.Equal(legacyBad.Failure, adoptedBad.Failure);
        Assert.Empty(adoptedBad.Idle);

        var legacyPersist = Run(false, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 1, true)");
        var adoptedPersist = Run(true, npc, "Probe.Anchor().PlaceAtMe(Probe.Thing(), 1, true)");
        Assert.True(legacyPersist.Completed, legacyPersist.Failure);
        Assert.True(adoptedPersist.Completed, adoptedPersist.Failure);
        Assert.Equal(legacyPersist.Seen, adoptedPersist.Seen);
        Assert.Equal(legacyPersist.Ran, adoptedPersist.Ran);
        Assert.Empty(adoptedPersist.Idle);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class ReferenceWorldAndUiAdoptionPortTests : HostFixture
{
    private const string Cell = "000010:Base.esm";
    private const string BaseForm = "000020:Base.esm";
    private const string Target = "000100:Base.esm";
    private const string Activator = "000101:Base.esm";
    private const string Quest = "000200:Base.esm";

    private sealed class DoorSide : IReferenceOpenAccess
    {
        public Dictionary<string, bool> Open { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TrySetOpen(string refKey, bool open)
        {
            Open[refKey] = open;
            return true;
        }

        public bool TryGetOpen(string refKey, out bool open) => Open.TryGetValue(refKey, out open);
    }

    private sealed class LiveWorldSide : IWorldValueOwner
    {
        public List<(string Key, bool Enabled)> EnableCalls { get; } = new();
        public List<string> Deleted { get; } = new();
        public List<(string Key, bool Open)> OpenCalls { get; } = new();
        public List<(string Target, string? Activator, bool DefaultOnly)> Activations { get; } = new();
        public Dictionary<string, bool> Enabled { get; } = new(StringComparer.OrdinalIgnoreCase) { [Target] = true };

        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => false;
        public bool? IsReferenceEnabled(string key) => Enabled.TryGetValue(key, out var state) && state;

        public bool? SetReferenceEnabled(string key, bool enabled)
        {
            Enabled[key] = enabled;
            EnableCalls.Add((key, enabled));
            return true;
        }

        public bool? DeleteReference(string key)
        {
            Deleted.Add(key);
            Enabled[key] = false;
            return true;
        }

        public bool? SetOpenState(string key, bool open)
        {
            OpenCalls.Add((key, open));
            return true;
        }

        public bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
        {
            Activations.Add((targetRefKey, activatorRefKey, defaultProcessingOnly));
            return !defaultProcessingOnly;
        }
    }

    private sealed class LegacyUiSide : IUiService
    {
        public List<string> Notifications { get; } = new();
        public List<string> Boxes { get; } = new();
        public HashSet<string> OpenMenus { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<(string, string), string> Values { get; } = new();
        public List<(string Menu, string Path, int ArgCount)> Invokes { get; } = new();

        public void Notify(string text) => Notifications.Add(text);
        public void MessageBox(string text) => Boxes.Add(text);
        public void ShowMessage(string text, Action<int> answer, CancellationToken cancelled) { }
        public void Terminal(string text) { }
        public bool OpenMenu(string menu) => OpenMenus.Add(menu);
        public bool IsMenuOpen(string menu) => OpenMenus.Contains(menu);
        public PapyrusValue Get(string menu, string path) => Values.TryGetValue((menu.ToUpperInvariant(), path), out var value) ? PapyrusValue.FromString(value) : PapyrusValue.None;
        public void Set(string menu, string path, PapyrusValue value) => Values[(menu.ToUpperInvariant(), path)] = value.Text ?? string.Empty;

        public PapyrusValue Invoke(string menu, string path, IReadOnlyList<PapyrusValue> arguments)
        {
            Invokes.Add((menu, path, arguments.Count));
            return PapyrusValue.FromInt(arguments.Count);
        }
    }

    private sealed class ServiceUiHost : IUiMenuHost
    {
        public List<string> Texts { get; } = new();
        public List<(string Menu, string Path, int ArgCount)> Invokes { get; } = new();

        public MenuModalMode GetModalMode(string menuName) => MenuModalMode.PauseWorld;
        public void ShowText(string text) => Texts.Add(text);

        public EngineValue InvokeMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments)
        {
            Invokes.Add((menuName, memberPath, arguments.Count));
            return EngineValue.FromInt(arguments.Count);
        }
    }

    private static EngineServicesContainer Services(WorldQueryService query, QuestSceneService quests, IUiMenuService? ui = null) =>
        new(query, new WorldMutationService(query), new ActorStateService(), new ActorPresentationService(),
            new FactionService(), new InputLayerService(), new InventoryService(), quests,
            new AudioVisualService(), ui ?? new UiMenuService());

    private (long[] Flags, LiveWorldSide ServiceSide, List<(string, bool)> LegacyEnable, List<string> LegacyDeleted,
        DoorSide LegacyDoors, List<(string, string?, bool)> LegacyActivations, int Adopted, bool Completed, string Failure)
        RunReference(bool adopt, string body, bool fillAlias = false, bool adoptBeforeBind = false)
    {
        var flags = new List<long>();
        var gate = TestHosts.Gate(
            (EnableNativeAdapters.SystemKey, "APPROXIMATED"),
            (ReferenceOpenNativeAdapters.SystemKey, "APPROXIMATED"),
            (ReferenceActivateNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null,
                "Function Enable(bool abFadeIn = false) native",
                "Function Disable(bool abFadeOut = false) native",
                "Function EnableNoWait(bool abFadeIn = false) native",
                "Function DisableNoWait(bool abFadeOut = false) native",
                "Function Delete() native",
                "bool Function IsDisabled() native",
                "bool Function IsEnabled() native",
                "Function SetOpen(bool abOpen = true) native",
                "bool Function Activate(ObjectReference akActivator, bool abDefaultProcessingOnly = false) native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Ref() global native",
                "ObjectReference Function Act() global native",
                "ObjectReference Function AliasRef() global native",
                "Function Report(bool value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  ObjectReference r = Probe.Ref()\n  ObjectReference a = Probe.Act()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Ref"), _ => PapyrusValue.FromObject(new EngineObjectReference(Target) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Act"), _ => PapyrusValue.FromObject(new EngineObjectReference(Activator) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "AliasRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Report"), arguments => { flags.Add(arguments[0].Flag ? 1 : 0); return PapyrusValue.None; });

        var legacyEnable = new List<(string, bool)>();
        var legacyState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { [Target] = true };
        var legacyDeleted = new List<string>();
        var legacyDoors = new DoorSide();
        var legacyActivations = new List<(string, string?, bool)>();
        var activations = new DeferredActivations(new PapyrusEventBridge(host, gate));

        var liveSide = new LiveWorldSide();
        var worldQuery = new WorldQueryService(liveValues: liveSide);
        var quests = new QuestSceneService();
        if (fillAlias) Assert.True(quests.ForceAliasToReference(Quest, "1", Target));
        var services = Services(worldQuery, quests);

        var adopted = adoptBeforeBind ? ReferenceWorldServiceAdoption.Enable((RadicleScriptHost)host, services) : 0;
        new EnableNativeAdapters(host, gate,
            (key, enabled) => { legacyState[key] = enabled; legacyEnable.Add((key, enabled)); },
            key => { legacyDeleted.Add(key); legacyState[key] = false; },
            key => legacyState.TryGetValue(key, out var on) && on,
            (q, id) => fillAlias && q == Quest && id == 1 ? Target : null).Bind();
        new ReferenceOpenNativeAdapters(host, gate, legacyDoors).Bind();
        new ReferenceActivateNativeAdapters(host, gate, activations,
            (q, id) => fillAlias && q == Quest && id == 1 ? Target : null,
            (key, who, defaultOnly) =>
            {
                var whoKey = who.Reference is EngineObjectReference r ? r.Identity : null;
                legacyActivations.Add((key, whoKey, defaultOnly));
                return !defaultOnly;
            }).Bind();
        if (adopt) adopted = ReferenceWorldServiceAdoption.Enable((RadicleScriptHost)host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        return (flags.ToArray(), liveSide, legacyEnable, legacyDeleted, legacyDoors, legacyActivations, adopted, result.Completed, TestHosts.Describe(host, result));
    }

    [Fact]
    public void GetDistanceMeasuresPlacedReferencesAndTreatsUnplacedOnesAsFar()
    {
        var world = new WorldQueryService(key => key == Target ? new EngineVector3(0, 0, 0)
            : key == Activator ? new EngineVector3(3, 4, 0) : null);
        EngineValue Reference(string key) => EngineValue.FromReference(new EngineRefHandle(key));

        Assert.Equal(5, ReferenceWorldServiceNativeAdapters.GetDistance(world, Reference(Target), Reference(Activator)));
        Assert.Equal(float.MaxValue, ReferenceWorldServiceNativeAdapters.GetDistance(world, Reference(Target), Reference("0000FF:Base.esm")));
    }

    [Fact]
    public void EnableDisableDeleteAndQueryMatchLegacyOnBothPaths()
    {
        const string body =
            "  Probe.Report(r.IsEnabled())\n" +
            "  Probe.Report(r.IsDisabled())\n" +
            "  r.Disable(true)\n" +
            "  Probe.Report(r.IsEnabled())\n" +
            "  Probe.Report(r.IsDisabled())\n" +
            "  r.EnableNoWait(false)\n" +
            "  Probe.Report(r.IsEnabled())\n" +
            "  r.DisableNoWait()\n" +
            "  Probe.Report(r.IsDisabled())\n" +
            "  r.Enable()\n" +
            "  r.Delete()\n" +
            "  Probe.Report(r.IsEnabled())\n";
        var generated = RunReference(adopt: true, body, adoptBeforeBind: true);
        var legacy = RunReference(adopt: false, body);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(9, generated.Adopted);
        Assert.Equal(legacy.Flags, generated.Flags);
        Assert.Equal(new long[] { 1, 0, 0, 1, 1, 1, 0 }, generated.Flags);
        Assert.Equal(legacy.LegacyEnable, generated.ServiceSide.EnableCalls);
        Assert.Equal(legacy.LegacyDeleted, generated.ServiceSide.Deleted);
        Assert.Empty(generated.LegacyEnable);
        Assert.Empty(generated.LegacyDeleted);
    }

    [Fact]
    public void SetOpenAndActivateMatchLegacyOnBothPaths()
    {
        const string body =
            "  r.SetOpen()\n" +
            "  r.SetOpen(false)\n" +
            "  Probe.Report(r.Activate(a))\n" +
            "  Probe.Report(r.Activate(None, true))\n";
        var generated = RunReference(adopt: true, body);
        var legacy = RunReference(adopt: false, body);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(legacy.Flags, generated.Flags);
        Assert.Equal(new long[] { 1, 0 }, generated.Flags);
        Assert.Equal(new[] { (Target, true), (Target, false) }, generated.ServiceSide.OpenCalls);
        Assert.Equal(legacy.LegacyActivations, generated.ServiceSide.Activations);
        Assert.Empty(generated.LegacyDoors.Open);
        Assert.Empty(generated.LegacyActivations);
    }

    [Fact]
    public void AliasReceiverResolvesForEnableAndActivateAndRefusesForSetOpen()
    {
        const string enableBody =
            "  ObjectReference alias = Probe.AliasRef()\n" +
            "  alias.Disable()\n" +
            "  Probe.Report(alias.IsDisabled())\n" +
            "  Probe.Report(alias.Activate(a, false))\n";
        var generated = RunReference(adopt: true, enableBody, fillAlias: true);
        var legacy = RunReference(adopt: false, enableBody, fillAlias: true);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(legacy.Flags, generated.Flags);
        Assert.Equal(legacy.LegacyEnable, generated.ServiceSide.EnableCalls);
        Assert.Equal(legacy.LegacyActivations, generated.ServiceSide.Activations);

        const string openBody = "  ObjectReference alias = Probe.AliasRef()\n  alias.SetOpen(true)\n";
        var generatedOpen = RunReference(adopt: true, openBody, fillAlias: true);
        var legacyOpen = RunReference(adopt: false, openBody, fillAlias: true);
        Assert.False(generatedOpen.Completed);
        Assert.False(legacyOpen.Completed);
    }

    [Fact]
    public void AnUnfilledAliasActivatorIsRefusedByTheGeneratedPath()
    {
        const string body =
            "  ObjectReference alias = Probe.AliasRef()\n" +
            "  Probe.Report(r.Activate(alias, false))\n";
        var generated = RunReference(adopt: true, body, fillAlias: false);
        var legacy = RunReference(adopt: false, body, fillAlias: false);

        Assert.False(generated.Completed);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Empty(generated.ServiceSide.Activations);
        Assert.Empty(generated.LegacyActivations);
    }

    [Fact]
    public void SimulationWorldMutationHandlesWave2dWithoutLiveOwner()
    {
        var query = new WorldQueryService();
        Assert.True(query.RegisterCell(Cell));
        Assert.True(query.RegisterReference(Target, new WorldQueryService.ReferenceState(Cell, BaseForm, EngineTransform.Identity)));
        Assert.True(query.RegisterReference(Activator, new WorldQueryService.ReferenceState(Cell, BaseForm, EngineTransform.Identity)));
        var mutation = new WorldMutationService(query);

        Assert.True(mutation.SetOpenState(Target, true, false));
        Assert.True(query.GetReferenceState(Target)!.IsOpen);
        Assert.True(mutation.ActivateReference(Target, Activator, false));
        Assert.Equal((Activator, false), query.GetReferenceState(Target)!.LastActivation);
        Assert.True(mutation.DeleteReference(Target));
        Assert.Null(query.GetReferenceState(Target));
    }

    private (List<string> Strings, List<long> Numbers, LegacyUiSide LegacySide, ServiceUiHost ServiceHost, UiMenuService ServiceMenu, int Adopted)
        RunUi(bool adopt, string body, bool adoptBeforeAttach = false)
    {
        var strings = new List<string>();
        var numbers = new List<long>();
        var gate = TestHosts.Gate((UiServices.BindingKey, "PROVEN"), (UiServices.MenuKey, "PROVEN"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Debug", null,
                "Function Notification(string asNotificationText) global native",
                "Function MessageBox(string asMessageBoxText) global native"),
            TestHosts.Stub("Message", null,
                "int Function Show(float afArg1 = 0.0) native"),
            TestHosts.Stub("UI", null,
                "Function OpenMenu(string asMenuName) global native",
                "bool Function IsMenuOpen(string asMenuName) global native",
                "string Function Get(string asMenuName, string asMemberPath) global native",
                "Function Set(string asMenuName, string asMemberPath, string aValue) global native",
                "int Function Invoke(string asMenuName, string asMemberPath, string arg1, int arg2) global native"),
            TestHosts.Stub("Probe", null,
                "Function ReportText(string value) global native",
                "Function ReportInt(int value) global native",
                "Function ReportBool(bool value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "ReportText"), arguments => { strings.Add(arguments[0].Text ?? string.Empty); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "ReportInt"), arguments => { numbers.Add(arguments[0].Integer); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "ReportBool"), arguments => { numbers.Add(arguments[0].Flag ? 1 : 0); return PapyrusValue.None; });

        var legacySide = new LegacyUiSide();
        var serviceHost = new ServiceUiHost();
        var serviceMenu = new UiMenuService(serviceHost);
        var services = Services(new WorldQueryService(), new QuestSceneService(), serviceMenu);

        var adopted = adoptBeforeAttach ? UiMenuServiceAdoption.Enable((RadicleScriptHost)host, services) : 0;
        var report = new UiServices(host, legacySide, gate).Attach();
        Assert.Equal(11, report.Bound);
        if (adopt) adopted = UiMenuServiceAdoption.Enable((RadicleScriptHost)host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        return (strings, numbers, legacySide, serviceHost, serviceMenu, adopted);
    }

    [Fact]
    public void UiAndDebugNativesMatchLegacyOnBothPaths()
    {
        const string body =
            "  Debug.Notification(\"hello\")\n" +
            "  Debug.MessageBox(\"world\")\n" +
            "  Probe.ReportBool(UI.IsMenuOpen(\"PipboyMenu\"))\n" +
            "  UI.OpenMenu(\"PipboyMenu\")\n" +
            "  Probe.ReportBool(UI.IsMenuOpen(\"PipboyMenu\"))\n" +
            "  UI.Set(\"PipboyMenu\", \"root.title\", \"Stats\")\n" +
            "  Probe.ReportText(UI.Get(\"PipboyMenu\", \"root.title\"))\n" +
            "  Probe.ReportInt(UI.Invoke(\"PipboyMenu\", \"root.refresh\", \"tab\", 3))\n";
        var generated = RunUi(adopt: true, body, adoptBeforeAttach: true);
        var legacy = RunUi(adopt: false, body);

        Assert.Equal(7, generated.Adopted);
        Assert.Equal(legacy.Strings, generated.Strings);
        Assert.Equal(new[] { "Stats" }, generated.Strings);
        Assert.Equal(legacy.Numbers, generated.Numbers);
        Assert.Equal(new long[] { 0, 1, 2 }, generated.Numbers);
        Assert.Equal(new[] { "hello", "world" }, generated.ServiceHost.Texts);
        Assert.Equal(new[] { ("PipboyMenu", "root.refresh", 2) }, generated.ServiceHost.Invokes);
        Assert.Empty(generated.LegacySide.Notifications);
        Assert.Empty(generated.LegacySide.Boxes);
        Assert.Empty(generated.LegacySide.OpenMenus);
        Assert.Empty(generated.LegacySide.Invokes);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class WorldAdoptionPortTests : HostFixture
{
    private sealed class Rig(RadicleScriptHost host, EvidenceGate gate, EngineServicesContainer services)
    {
        public RadicleScriptHost Host { get; } = host;
        public EngineServicesContainer Services { get; } = services;
        public List<string> LegacyCalls { get; } = new();

        public void BindLegacy() => new StartupNativeAdapters(Host, gate, new StartupHostCallbacks
        {
            IsPluginInstalled = name =>
            {
                LegacyCalls.Add(name);
                return name == "Legacy.esm";
            },
        }).Bind();

        public (bool Legacy, bool Service, bool Blank) Run()
        {
            var instance = Host.Attach("PluginAdoptionUser");
            Assert.True(Host.Initialize(instance).Completed, instance.Failure);
            Assert.True(Host.TryReadScalarProperty(instance, "HasLegacy", out var legacy));
            Assert.True(Host.TryReadScalarProperty(instance, "HasService", out var service));
            Assert.True(Host.TryReadScalarProperty(instance, "HasBlank", out var blank));
            return ((bool)legacy, (bool)service, (bool)blank);
        }
    }

    private Rig NewRig()
    {
        var gate = TestHosts.DefaultGate();
        var game = TestHosts.Stub("Game", null, "Bool Function IsPluginInstalled(String asName) native global");
        var user = new ScriptSpec("PluginAdoptionUser", "Scriptname PluginAdoptionUser\n" +
            "Bool Property HasLegacy Auto\nBool Property HasService Auto\nBool Property HasBlank Auto\n" +
            "Event OnInit()\n  HasLegacy = Game.IsPluginInstalled(\"Legacy.esm\")\n  HasService = Game.IsPluginInstalled(\"Service.esm\")\n" +
            "  HasBlank = Game.IsPluginInstalled(\" \")\nEndEvent\n");
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, game, user));
        var world = new WorldQueryService();
        Assert.True(world.SetPluginInstalled("Service.esm", true));
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService());
        return new Rig(host, gate, services);
    }

    [Fact]
    public void IsPluginInstalledAnswersFromTheWorldQueryServiceOnceAdopted()
    {
        var rig = NewRig();
        rig.BindLegacy();
        Assert.Equal(1, WorldServiceAdoption.Enable(rig.Host, rig.Services));

        Assert.Equal((false, true, false), rig.Run());
        Assert.Empty(rig.LegacyCalls);
    }

    [Fact]
    public void IsPluginInstalledStaysOnTheLegacyCallbackWithoutAdoption()
    {
        var rig = NewRig();
        rig.BindLegacy();

        Assert.Equal((true, false, false), rig.Run());
        Assert.Equal(new[] { "Legacy.esm", "Service.esm" }, rig.LegacyCalls);
    }

    [Fact]
    public void EnablingBeforeTheLegacyBinderAdoptsNothing()
    {
        var rig = NewRig();
        Assert.Equal(0, WorldServiceAdoption.Enable(rig.Host, rig.Services));
        rig.BindLegacy();

        Assert.Equal((true, false, false), rig.Run());
        Assert.Equal(new[] { "Legacy.esm", "Service.esm" }, rig.LegacyCalls);
    }

    private const string Junk = "000800:Test.esm";
    private const string BaseOne = "000801:Test.esm";
    private const string BaseTwo = "000802:Test.esm";
    private const string Extra = "000810:Test.esm";
    private const string NotAList = "000811:Test.esm";

    private static EngineServicesContainer Services(WorldQueryService world, IScriptHostStateService? state = null) =>
        new(world, new WorldMutationService(world), new ActorStateService(), new ActorPresentationService(), new FactionService(),
            new InputLayerService(), new InventoryService(), new QuestSceneService(), new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = state ?? MissingScriptHostState.Instance,
        };

    private sealed class JunkList(string[] members) : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string listKey) => string.Equals(listKey, Junk, StringComparison.OrdinalIgnoreCase) ? members : null;
    }

    private RadicleScriptHost ListHost(EvidenceGate gate)
    {
        var user = new ScriptSpec("ListAdoptionUser", "Scriptname ListAdoptionUser\n" +
            "FormList Property Stock Auto\nFormList Property Missing Auto\n" +
            "Int Property Size Auto\nInt Property MissingSize Auto\nInt Property SizeAfter Auto\n" +
            "Function Count()\n  Size = Stock.GetSize()\n  MissingSize = Missing.GetSize()\nEndFunction\n" +
            "Function Clear()\n  Stock.Revert()\n  Missing.Revert()\n  SizeAfter = Stock.GetSize()\nEndFunction\n");
        return (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"),
            TestHosts.Stub("FormList", "Form", "Int Function GetSize() native", "Function Revert() native"), user));
    }

    private static int RunList(RadicleScriptHost host, string function, string property)
    {
        var instance = host.Attach("ListAdoptionUser", new Dictionary<string, PapyrusValue>
        {
            ["Stock"] = PapyrusValue.FromObject(new EngineObjectReference(Junk)),
            ["Missing"] = PapyrusValue.FromObject(new EngineObjectReference(NotAList)),
        });
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, function);
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        if (host.TryReadScalarProperty(instance, "MissingSize", out var missing)) Assert.Equal(0, (int)missing);
        Assert.True(host.TryReadScalarProperty(instance, property, out var value));
        return (int)value;
    }

    private (RadicleScriptHost Legacy, RadicleScriptHost Adopted, FormListRuntime LegacyLists, FormListRuntime BypassedLists, FormListRuntime ServiceLists) ListRig()
    {
        var gate = TestHosts.Gate((FormListNativeAdapters.SystemKey, "APPROXIMATED"));
        var legacyLists = new FormListRuntime(new JunkList(new[] { BaseOne, BaseTwo }));
        var legacy = ListHost(gate);
        Assert.Equal(7, new FormListNativeAdapters(legacy, gate, legacyLists, null!, _ => { }, _ => null).Bind(includeLeveled: false).Bound);

        var bypassedLists = new FormListRuntime(new JunkList(new[] { BaseOne }));
        var serviceLists = new FormListRuntime(new JunkList(new[] { BaseOne, BaseTwo }));
        var adopted = ListHost(gate);
        Assert.Equal(7, new FormListNativeAdapters(adopted, gate, bypassedLists, null!, _ => { }, _ => null).Bind(includeLeveled: false).Bound);
        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
            new CustomEventRegistry(), () => null, () => serviceLists, () => null, () => null, () => null);
        Assert.Equal(2, WorldServiceAdoption.Enable(adopted, Services(new WorldQueryService(), state)));
        return (legacy, adopted, legacyLists, bypassedLists, serviceLists);
    }

    [Fact]
    public void FormListGetSizeReadsTheScriptHostStateOnceAdopted()
    {
        var rig = ListRig();
        Assert.True(rig.LegacyLists.AddForm(Junk, Extra));
        Assert.True(rig.ServiceLists.AddForm(Junk, Extra));

        Assert.Equal(3, RunList(rig.Legacy, "Count", "Size"));
        Assert.Equal(3, RunList(rig.Adopted, "Count", "Size"));
        Assert.Equal(1, rig.BypassedLists.Size(Junk));
    }

    [Fact]
    public void FormListRevertClearsTheScriptHostStateOnceAdopted()
    {
        var rig = ListRig();
        Assert.True(rig.LegacyLists.AddForm(Junk, Extra));
        Assert.True(rig.BypassedLists.AddForm(Junk, Extra));
        Assert.True(rig.ServiceLists.AddForm(Junk, Extra));

        Assert.Equal(2, RunList(rig.Legacy, "Clear", "SizeAfter"));
        Assert.Empty(rig.LegacyLists.AddedForms(Junk));
        Assert.Equal(2, RunList(rig.Adopted, "Clear", "SizeAfter"));
        Assert.Empty(rig.ServiceLists.AddedForms(Junk));
        Assert.Single(rig.BypassedLists.AddedForms(Junk));
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class WorldAdoptionPortWave2Tests : HostFixture
{
    private const string Global = "000901:Test.esm";
    private const string NoGlobal = "000902:Test.esm";
    private const string Door = "000903:Test.esm";
    private const string Other = "000904:Test.esm";
    private const string Keyword = "000905:Test.esm";
    private const string RecordKeyword = "000906:Test.esm";
    private const string KeywordList = "000907:Test.esm";
    private const string Location = "000908:Test.esm";
    private const string RefType = "000909:Test.esm";
    private const string Base = "00090A:Test.esm";
    private const string Quest = "00090B:Test.esm";
    private const string Player = "00090C:Test.esm";
    private const string FiledQuest = "00090D:Test.esm";
    private const string FiledUnknownKind = "00090E:Test.esm";
    private const string TypedList = "00090F:Test.esm";

    private static readonly (string Name, string Type)[] Inputs =
    {
        ("Ref", "ObjectReference"), ("Target", "ObjectReference"), ("Thing", "Form"), ("Spare", "Form"), ("Gv", "GlobalVariable"),
        ("Kw", "Keyword"), ("Other", "Keyword"), ("Kws", "FormList"), ("Loc", "Location"), ("LocType", "LocationRefType"),
    };

    private static readonly string[] Outputs = { "F", "I", "B", "C" };

    private sealed record Outcome(bool Completed, string Values, string Calls, string? Failure, int Sentinel);

    private sealed class ListSource : IFormListSource
    {
        public IReadOnlyList<string>? BaseForms(string listKey) => listKey switch
        {
            KeywordList => new[] { RecordKeyword },
            TypedList => new[] { FiledQuest, FiledUnknownKind },
            _ => null,
        };
    }

    private sealed class FakeWorld
    {
        private readonly Dictionary<string, double> _globals = new() { [Global] = 2.0 };
        private readonly Dictionary<string, bool> _locked = new();

        public FakeWorld(double? days, bool callbacks, string? player)
        {
            IStartupNativeHost startup = callbacks
                ? new StartupHostCallbacks
                {
                    Log = line => Calls.Add("startup " + line),
                    RequestAutoSave = () => Calls.Add("autosave"),
                    RequestSave = () => Calls.Add("save"),
                    IsInMenuMode = () => true,
                    RealHoursPlayed = () => days,
                    PreloadTargetArea = key => Calls.Add("preload " + key),
                    HasDirectLos = (viewer, target, sourceNode, targetNode) =>
                    {
                        Calls.Add($"los {viewer} {target} [{sourceNode}] [{targetNode}]");
                        return true;
                    },
                }
                : new StartupHostCallbacks { Log = line => Calls.Add("startup " + line) };
            IObjectStateNativeHost objectState = callbacks
                ? new ObjectStateHostCallbacks
                {
                    SetLocked = (key, locked, asOwner) =>
                    {
                        Calls.Add($"lock {key} {locked} {asOwner}");
                        _locked[key] = locked;
                    },
                    IsLocked = key => _locked.TryGetValue(key, out var locked) && locked,
                    GetLockLevel = key => key == Door ? 75 : throw new InvalidOperationException($"GetLockLevel: no readable reference {key}"),
                }
                : new ObjectStateHostCallbacks();
            Func<string?>? playerRef = null;
            Func<string, (string Key, string? Signature)?>? resolveForm = null;
            if (callbacks)
            {
                playerRef = () =>
                {
                    Calls.Add("player");
                    return player;
                };
                resolveForm = key =>
                {
                    Calls.Add("resolve " + key);
                    if (key == FiledQuest) return (key, "QUST");
                    if (key == FiledUnknownKind) return (key, null);
                    return null;
                };
            }
            Host = new WorldNativeHost(
                hours => Calls.Add("pass " + hours.ToString(CultureInfo.InvariantCulture)),
                () => days,
                line => Calls.Add("log " + line),
                key => _globals.TryGetValue(key, out var value) ? value : (double?)null,
                (key, value) =>
                {
                    Calls.Add($"set {key} {value.ToString(CultureInfo.InvariantCulture)}");
                    _globals[key] = value;
                },
                startup,
                objectState,
                new KeywordOverlay(),
                form => form == Door ? new[] { RecordKeyword } : null,
                new LocationRefTypeOverlay(),
                (workshop, target) =>
                {
                    Calls.Add($"buildable {workshop} {target}");
                    return target == Other;
                },
                playerRef,
                resolveForm,
                GameSettingFloat: callbacks ? name => name == "fTestSetting" ? 1.5 : (double?)null : null);
        }

        public List<string> Calls { get; } = new();
        public FormListRuntime Lists { get; } = new(new ListSource());
        public WorldNativeHost Host { get; }
    }

    private static readonly ScriptSpec[] Stubs =
    {
        TestHosts.Stub("Game", null,
            "Function Warning(String asMessage) native global",
            "Function Error(String asMessage) native global",
            "Function PassTime(Int aiHours) native global",
            "Float Function GetGameSettingFloat(String asGameSetting) native global",
            "Float Function GetRealHoursPassed() native global",
            "Function RequestAutoSave() native global",
            "Function RequestSave() native global",
            "Bool Function IsInMenuMode() native global",
            "Actor Function GetPlayer() native global",
            "Form Function GetFormFromFile(Int aiFormID, String asFilename) native global"),
        TestHosts.Stub("Actor", "Form"),
        TestHosts.Stub("Utility", null, "Float Function GetCurrentGameTime() native global"),
        TestHosts.Stub("Form", null,
            "Bool Function HasKeywordInFormList(FormList akList) native"),
        TestHosts.Stub("Keyword"),
        TestHosts.Stub("FormList", null, "Form Function GetAt(Int aiIndex) native"),
        TestHosts.Stub("Location"),
        TestHosts.Stub("LocationRefType"),
        TestHosts.Stub("GlobalVariable", null,
            "Float Function GetValue() native",
            "Function SetValue(Float afValue) native",
            "Float Function Mod(Float afHowMuch) native"),
        TestHosts.Stub("ObjectReference", null,
            "Function PreloadTargetArea() native",
            "Bool Function HasDirectLOS(ObjectReference akTarget, String asSourceNode, String asTargetNode) native",
            "Function Lock(Bool abLock, Bool abAsOwner) native",
            "Bool Function IsLocked() native",
            "Int Function GetLockLevel() native",
            "Function AddKeyword(Keyword akKeyword) native",
            "Function RemoveKeyword(Keyword akKeyword) native",
            "Function ResetKeyword(Keyword akKeyword) native",
            "Bool Function HasKeyword(Keyword akKeyword) native",
            "Function ClearFromOldLocations() native",
            "Function SetLocRefType(Location akLocation, LocationRefType akType) native",
            "Bool Function IsWithinBuildableArea(ObjectReference akTarget) native"),
        TestHosts.Stub("Probe", null, Inputs.Select(input => $"{input.Type} Function {input.Name}In() native global")
            .Append("Function Seen(Form akForm) native global").ToArray()),
    };

    private static ScriptSpec User(string body) => new("Wave2User", "Scriptname Wave2User\n" +
        "Float Property F Auto\nInt Property I Auto\nBool Property B Auto\nBool Property C Auto\n" +
        "Function Go()\n" + string.Concat(Inputs.Select(input => $"  {input.Type} {input.Name} = Probe.{input.Name}In()\n")) +
        "  " + body + "\nEndFunction\n");

    private static EngineServicesContainer Services(IScriptHostStateService state)
    {
        var world = new WorldQueryService();
        return new(world, new WorldMutationService(world), new ActorStateService(), new ActorPresentationService(), new FactionService(),
            new InputLayerService(), new InventoryService(), new QuestSceneService(), new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = state,
        };
    }

    private static Dictionary<string, PapyrusValue> Props(params (string Name, PapyrusValue Value)[] entries) =>
        entries.ToDictionary(entry => entry.Name, entry => entry.Value);

    private static PapyrusValue Plain(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    private static PapyrusValue Placed(string key) => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForPlacedReference(Base, key)));

    private static PapyrusValue Owned(string key) => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(key)));

    private static PapyrusValue Alias() => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1)));

    private static void BindLegacy(RadicleScriptHost host, EvidenceGate gate, FakeWorld world)
    {
        var shared = world.Host;
        GameTimeNativeAdapters.BindPassTime(host, gate, shared.PassTime);
        new CoreNativeAdapters(host, gate, shared.GameDays, shared.PlayerRef ?? (() => null), shared.Log).Bind();
        new FormLookupNativeAdapters(host, gate, shared.ResolveForm ?? (_ => null), shared.GlobalValue, shared.SetGlobalValue).Bind();
        new StartupNativeAdapters(host, gate, shared.Startup).Bind(presentationOwnsImageSpace: true);
        new ObjectStateNativeAdapters(host, gate, shared.ObjectState, shared.Log).Bind();
        new FormListNativeAdapters(host, gate, world.Lists, null!, shared.Log,
            key => shared.ResolveForm?.Invoke(key)?.Signature is { } sig ? FormScriptTypes.For(sig) : null).Bind(includeLeveled: false);
        new KeywordNativeAdapters(host, gate, shared.Keywords, shared.RecordKeywords, key => world.Lists.Members(key)).Bind();
        new ReferenceLocationAndWorkshopNativeAdapters(host, gate, shared.LocationRefTypes, shared.IsWithinBuildableArea, shared.Log).Bind();
    }

    private Outcome Run(string native, NativeTargetKind kind, string body, Dictionary<string, PapyrusValue>? props, bool adopt,
        bool source = true, bool callbacks = true, double? days = 2.5, string? player = Player)
    {
        var gate = TestHosts.Gate((CoreNativeAdapters.SystemKey, "ENGINE_POLICY"), (GameTimeNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (ObjectStateNativeAdapters.SystemKey, "ENGINE_POLICY"), (KeywordNativeAdapters.SystemKey, "ENGINE_POLICY"),
            (FormListNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate, Stubs.Append(User(body)).ToArray()));
        foreach (var input in Inputs)
        {
            var held = props is not null && props.TryGetValue(input.Name, out var value) ? value : PapyrusValue.None;
            host.RegisterNative(new NativeId("Probe", input.Name + "In"), (PapyrusValue _, IReadOnlyList<PapyrusValue> _) => held);
        }
        var world = new FakeWorld(days, callbacks, player);
        host.RegisterNative(new NativeId("Probe", "Seen"), (PapyrusValue _, IReadOnlyList<PapyrusValue> arguments) =>
        {
            world.Calls.Add(arguments[0].Reference is EngineObjectReference form ? $"seen {form.Identity}|{form.Owner?.Key}|{form.ScriptType}" : "seen none");
            return PapyrusValue.None;
        });
        var sentinel = 0;
        if (adopt)
        {
            var name = native.Split('.');
            Assert.True(host.TryRegisterNative(new NativeId(name[0], name[1]), (PapyrusValue _, IReadOnlyList<PapyrusValue> _) =>
            {
                sentinel++;
                return PapyrusValue.None;
            }, kind));
        }
        BindLegacy(host, gate, world);
        if (adopt)
        {
            var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(ScriptTimers.GameTimeHandlerName), new EventRegistrations(),
                new CustomEventRegistry(), () => null, () => world.Lists, () => null, () => null, () => null)
            {
                WorldHostSource = source ? () => world.Host : null,
            };
            WorldServiceAdoption.Enable(host, Services(state));
        }

        var instance = host.Attach("Wave2User");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Go");
        var values = string.Concat(Outputs.Select(output =>
            $"{output}={(host.TryReadScalarProperty(instance, output, out var read) ? Convert.ToString(read, CultureInfo.InvariantCulture) : "?")};"));
        return new Outcome(result.Completed, values, string.Join("|", world.Calls), host.LastNativeFailure, sentinel);
    }

    private Outcome Same(string native, NativeTargetKind kind, string body, Dictionary<string, PapyrusValue>? props, string expectedCalls,
        string? expectedValues = null, bool callbacks = true, double? days = 2.5, string? player = Player)
    {
        var legacy = Run(native, kind, body, props, adopt: false, callbacks: callbacks, days: days, player: player);
        var adopted = Run(native, kind, body, props, adopt: true, callbacks: callbacks, days: days, player: player);
        Assert.Equal(expectedCalls, legacy.Calls);
        Assert.Equal(legacy, adopted);
        if (expectedValues is not null)
        {
            Assert.True(legacy.Completed, legacy.Failure);
            Assert.Contains(expectedValues, legacy.Values);
        }
        return adopted;
    }

    private void StaysLegacy(string native, NativeTargetKind kind, string body, Dictionary<string, PapyrusValue>? props, bool callbacks = true) =>
        Assert.True(Run(native, kind, body, props, adopt: true, callbacks: callbacks).Sentinel > 0, native);

    private void RefusesUnfilledAlias(string native, NativeTargetKind kind, string body, Dictionary<string, PapyrusValue>? props)
    {
        var adopted = Run(native, kind, body, props, adopt: true);
        Assert.Equal(0, adopted.Sentinel);
        Assert.False(adopted.Completed);
        Assert.Contains("currently unfilled", adopted.Failure);
    }

    [Fact]
    public void TheLogSinksWriteTheSameLineOnceAdopted()
    {
        Same("Game.Warning", NativeTargetKind.Static, "Game.Warning(\"careful\")", null, "log warning: careful");
        Same("Game.Error", NativeTargetKind.Static, "Game.Error(\"broken\")", null, "log error: broken");
    }

    [Fact]
    public void GetCurrentGameTimeReadsTheSharedClockOnceAdopted()
    {
        Same("Utility.GetCurrentGameTime", NativeTargetKind.Static, "F = Utility.GetCurrentGameTime()", null, "", "F=2.5;");
        var stopped = Same("Utility.GetCurrentGameTime", NativeTargetKind.Static, "F = Utility.GetCurrentGameTime()", null, "", days: null);
        Assert.Contains("no game clock is running", stopped.Failure);
    }

    [Fact]
    public void GetGameSettingFloatReadsTheSettingAndRefusesAnUnknownOne()
    {
        var known = Run("Game.GetGameSettingFloat", NativeTargetKind.Static, "F = Game.GetGameSettingFloat(\"fTestSetting\")", null, adopt: true);
        Assert.True(known.Completed, known.Failure);
        Assert.Contains("F=1.5;", known.Values);
        var unknown = Run("Game.GetGameSettingFloat", NativeTargetKind.Static, "F = Game.GetGameSettingFloat(\"fMissing\")", null, adopt: true);
        Assert.Contains("no float game setting fMissing", unknown.Failure);
    }

    [Fact]
    public void GetRealHoursPassedReadsThePlayTimeAndRefusesAnUnknownOne()
    {
        const string body = "F = Game.GetRealHoursPassed()";
        var known = Run("Game.GetRealHoursPassed", NativeTargetKind.Static, body, null, adopt: true, days: 2.5);
        Assert.True(known.Completed, known.Failure);
        Assert.Contains("F=2.5;", known.Values);
        var unknown = Run("Game.GetRealHoursPassed", NativeTargetKind.Static, body, null, adopt: true, days: null);
        Assert.Contains("the play time of this game is unknown", unknown.Failure);
    }

    [Fact]
    public void PassTimeAdvancesTheSharedClockOnceAdopted()
    {
        Same("Game.PassTime", NativeTargetKind.Static, "Game.PassTime(5)", null, "pass 5");
        var negative = Same("Game.PassTime", NativeTargetKind.Static, "Game.PassTime(-2)", null, "");
        Assert.Equal(0, negative.Sentinel);
        Assert.Contains("Game.PassTime cannot pass -2 hours", negative.Failure);
    }

    [Fact]
    public void GetPlayerComesBackAsATypedActorFromTheSharedHostOnceAdopted()
    {
        const string body = "Probe.Seen(Game.GetPlayer())";
        var seen = Same("Game.GetPlayer", NativeTargetKind.Static, body, null, "player|seen " + Player + "||Actor");
        Assert.Equal(0, seen.Sentinel);
        var unresolved = Same("Game.GetPlayer", NativeTargetKind.Static, body, null, "player", player: null);
        Assert.Contains("the PlayerRef record is not resolved", unresolved.Failure);
        StaysLegacy("Game.GetPlayer", NativeTargetKind.Static, body, null, callbacks: false);
    }

    [Fact]
    public void GetFormFromFileComesBackTypedByRecordKindFromTheSharedHostOnceAdopted()
    {
        Same("Game.GetFormFromFile", NativeTargetKind.Static, "Probe.Seen(Game.GetFormFromFile(16779533, \"Test.esm\"))", null,
            "resolve " + FiledQuest + "|seen " + FiledQuest + "||Quest");
        Same("Game.GetFormFromFile", NativeTargetKind.Static, "Probe.Seen(Game.GetFormFromFile(2318, \"Test.esm\"))", null,
            "resolve " + FiledUnknownKind + "|seen " + FiledUnknownKind + "||");
        Same("Game.GetFormFromFile", NativeTargetKind.Static, "Probe.Seen(Game.GetFormFromFile(2319, \"Test.esm\"))", null,
            "resolve 00090F:Test.esm|seen none");
        StaysLegacy("Game.GetFormFromFile", NativeTargetKind.Static, "Probe.Seen(Game.GetFormFromFile(2317, \"Test.esm\"))", null, callbacks: false);
    }

    [Fact]
    public void NothingIsAdoptedWithoutTheSharedHostObjects()
    {
        var run = Run("Game.Warning", NativeTargetKind.Static, "Game.Warning(\"careful\")", null, adopt: true, source: false);
        Assert.Equal(1, run.Sentinel);
        Assert.Equal("", run.Calls);
    }

    [Fact]
    public void GlobalVariableNativesUseTheSharedGlobalStoreOnceAdopted()
    {
        var held = Props(("Gv", Plain(Global)));
        Same("GlobalVariable.GetValue", NativeTargetKind.EngineObject, "F = Gv.GetValue()", held, "", "F=2;");
        Same("GlobalVariable.SetValue", NativeTargetKind.EngineObject, "Gv.SetValue(4.5)\n  F = Gv.GetValue()", held, "set " + Global + " 4.5", "F=4.5;");
        Same("GlobalVariable.Mod", NativeTargetKind.EngineObject, "F = Gv.Mod(1.5)", held, "set " + Global + " 3.5", "F=3.5;");
    }

    [Fact]
    public void AMissingGlobalStopsWithTheLegacyTextOnceAdopted()
    {
        var missing = Props(("Gv", Plain(NoGlobal)));
        Assert.Contains(NoGlobal + " is not a global variable in the load order",
            Same("GlobalVariable.GetValue", NativeTargetKind.EngineObject, "F = Gv.GetValue()", missing, "").Failure);
        Assert.Contains(NoGlobal + " is not a global variable in the load order",
            Same("GlobalVariable.Mod", NativeTargetKind.EngineObject, "F = Gv.Mod(1.5)", missing, "").Failure);
    }

    [Fact]
    public void AnOwnedGlobalReceiverUsesTheGeneratedPathOnceAdopted()
    {
        var owner = PapyrusOwnerId.ForForm(Global);
        var owned = Props(("Gv", PapyrusValue.FromObject(new EngineObjectReference(owner))));
        Same("GlobalVariable.GetValue", NativeTargetKind.EngineObject, "F = Gv.GetValue()", owned, "");
        Same("GlobalVariable.SetValue", NativeTargetKind.EngineObject, "Gv.SetValue(4.5)", owned, "set " + owner.Key + " 4.5");
        Same("GlobalVariable.Mod", NativeTargetKind.EngineObject, "F = Gv.Mod(1.5)", owned, "");
    }

    [Fact]
    public void SaveRequestsAndMenuModeUseTheSharedStartupHostOnceAdopted()
    {
        Same("Game.RequestAutoSave", NativeTargetKind.Static, "Game.RequestAutoSave()", null, "autosave|startup Game.RequestAutoSave: queued");
        Same("Game.RequestSave", NativeTargetKind.Static, "Game.RequestSave()", null, "save");
        Same("Game.IsInMenuMode", NativeTargetKind.Static, "B = Game.IsInMenuMode()", null, "", "B=True;");
    }

    [Fact]
    public void AStartupNativeWithoutItsCallbackStaysOnTheLegacyRefusal()
    {
        StaysLegacy("Game.RequestAutoSave", NativeTargetKind.Static, "Game.RequestAutoSave()", null, callbacks: false);
        StaysLegacy("Game.RequestSave", NativeTargetKind.Static, "Game.RequestSave()", null, callbacks: false);
        StaysLegacy("Game.IsInMenuMode", NativeTargetKind.Static, "B = Game.IsInMenuMode()", null, callbacks: false);
    }

    [Fact]
    public void PreloadTargetAreaUsesTheSharedStartupHostOnceAdopted()
    {
        const string body = "Ref.PreloadTargetArea()";
        Same("ObjectReference.PreloadTargetArea", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door))),
            "preload " + Door + "|startup ObjectReference.PreloadTargetArea: " + Door);
        Same("ObjectReference.PreloadTargetArea", NativeTargetKind.EngineObject, body, Props(("Ref", Placed(Door))),
            "preload " + Door + "|startup ObjectReference.PreloadTargetArea: " + Door);
        RefusesUnfilledAlias("ObjectReference.PreloadTargetArea", NativeTargetKind.EngineObject, body, Props(("Ref", Alias())));
        StaysLegacy("ObjectReference.PreloadTargetArea", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door))), callbacks: false);
    }

    [Fact]
    public void HasDirectLosUsesTheSharedStartupHostOnceAdopted()
    {
        const string body = "B = Ref.HasDirectLOS(Target, \"Head\", \"\")";
        Same("ObjectReference.HasDirectLOS", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door)), ("Target", Placed(Other))),
            "los " + Door + " " + Other + " [Head] []", "B=True;");
        var missingTarget = Same("ObjectReference.HasDirectLOS", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door))), "");
        Assert.Contains("ObjectReference.HasDirectLOS needs a target reference, not None", missingTarget.Failure);
        RefusesUnfilledAlias("ObjectReference.HasDirectLOS", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door)), ("Target", Alias())));
        RefusesUnfilledAlias("ObjectReference.HasDirectLOS", NativeTargetKind.EngineObject, body, Props(("Ref", Alias()), ("Target", Plain(Other))));
    }

    [Fact]
    public void LockNativesUseTheSharedObjectStateHostOnceAdopted()
    {
        const string body = "Ref.Lock(True, True)\n  B = Ref.IsLocked()\n  Ref.Lock(False, False)\n  C = Ref.IsLocked()\n  I = Ref.GetLockLevel()";
        const string calls = "lock " + Door + " True True|lock " + Door + " False False";
        foreach (var native in new[] { "ObjectReference.Lock", "ObjectReference.IsLocked", "ObjectReference.GetLockLevel" })
        {
            Same(native, NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door))), calls, "I=75;B=True;C=False;");
            Same(native, NativeTargetKind.EngineObject, body, Props(("Ref", Placed(Door))), calls, "I=75;B=True;C=False;");
        }
        RefusesUnfilledAlias("ObjectReference.Lock", NativeTargetKind.EngineObject, "Ref.Lock(True, True)", Props(("Ref", Alias())));
        RefusesUnfilledAlias("ObjectReference.IsLocked", NativeTargetKind.EngineObject, "B = Ref.IsLocked()", Props(("Ref", Alias())));
        RefusesUnfilledAlias("ObjectReference.GetLockLevel", NativeTargetKind.EngineObject, "I = Ref.GetLockLevel()", Props(("Ref", Alias())));
        StaysLegacy("ObjectReference.Lock", NativeTargetKind.EngineObject, "Ref.Lock(True, True)", Props(("Ref", Plain(Door))), callbacks: false);
    }

    [Fact]
    public void AnUnreadableLockLevelStopsWithTheHostTextOnceAdopted()
    {
        var stopped = Same("ObjectReference.GetLockLevel", NativeTargetKind.EngineObject, "I = Ref.GetLockLevel()", Props(("Ref", Plain(Other))), "");
        Assert.Contains("GetLockLevel: no readable reference " + Other, stopped.Failure);
    }

    [Fact]
    public void KeywordChangesGoToTheSharedOverlayOnceAdopted()
    {
        const string add = "B = Ref.HasKeyword(Kw)\n  Ref.AddKeyword(Kw)\n  C = Ref.HasKeyword(Kw)";
        const string remove = "B = Ref.HasKeyword(Kw)\n  Ref.RemoveKeyword(Kw)\n  C = Ref.HasKeyword(Kw)";
        foreach (var target in new[] { Plain(Door), Placed(Door) })
        {
            Same("ObjectReference.AddKeyword", NativeTargetKind.EngineObject, add, Props(("Ref", target), ("Kw", Plain(Keyword))), "", "B=False;C=True;");
            Same("ObjectReference.HasKeyword", NativeTargetKind.EngineObject, add, Props(("Ref", target), ("Kw", Plain(Keyword))), "", "B=False;C=True;");
            Same("ObjectReference.RemoveKeyword", NativeTargetKind.EngineObject, remove, Props(("Ref", target), ("Kw", Plain(RecordKeyword))), "", "B=True;C=False;");
        }
    }

    [Fact]
    public void ResetKeywordDropsTheScriptChangeSoTheRecordAnswersAgain()
    {
        const string body = "Ref.RemoveKeyword(Kw)\n  B = Ref.HasKeyword(Kw)\n  Ref.ResetKeyword(Kw)\n  C = Ref.HasKeyword(Kw)";
        var run = Run("ObjectReference.ResetKeyword", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door)), ("Kw", Plain(RecordKeyword))), adopt: true);
        Assert.True(run.Completed, run.Failure);
        Assert.Equal(0, run.Sentinel);
        Assert.Contains("B=False;C=True;", run.Values);
    }

    [Fact]
    public void FormKeywordQueriesReadTheSharedOverlayAndRecordsOnceAdopted()
    {
        Same("Form.HasKeywordInFormList", NativeTargetKind.EngineObject, "B = Thing.HasKeywordInFormList(Kws)\n  C = Spare.HasKeywordInFormList(Kws)",
            Props(("Thing", Plain(Door)), ("Spare", Plain(Other)), ("Kws", Plain(KeywordList))), "", "B=True;C=False;");
    }

    [Fact]
    public void KeywordCallsWithOwnedOrMissingInputsMatchLegacyOnceAdopted()
    {
        const string has = "B = Ref.HasKeyword(Kw)";
        RefusesUnfilledAlias("ObjectReference.HasKeyword", NativeTargetKind.EngineObject, has, Props(("Ref", Alias()), ("Kw", Plain(Keyword))));
        Same("ObjectReference.HasKeyword", NativeTargetKind.EngineObject, has, Props(("Ref", Plain(Door)), ("Kw", Owned(Keyword))), "", "B=False;");
        Same("ObjectReference.HasKeyword", NativeTargetKind.EngineObject, has, Props(("Ref", Plain(Door))), "");
        Same("ObjectReference.AddKeyword", NativeTargetKind.EngineObject, "Ref.AddKeyword(Kw)", Props(("Ref", Plain(Door)), ("Kw", Owned(Keyword))), "");
        RefusesUnfilledAlias("ObjectReference.RemoveKeyword", NativeTargetKind.EngineObject, "Ref.RemoveKeyword(Kw)", Props(("Ref", Alias()), ("Kw", Plain(Keyword))));
        Same("Form.HasKeywordInFormList", NativeTargetKind.EngineObject, "B = Thing.HasKeywordInFormList(Kws)", Props(("Thing", Plain(Door))), "", "B=False;");
        Same("Form.HasKeywordInFormList", NativeTargetKind.EngineObject, "B = Thing.HasKeywordInFormList(Kws)", Props(("Thing", Plain(Door)), ("Kws", Owned(KeywordList))), "", "B=False;");
    }

    [Fact]
    public void LocationRefTypeChangesGoToTheSharedOverlayOnceAdopted()
    {
        const string body = "Ref.SetLocRefType(Loc, LocType)\n  Ref.SetLocRefType(Loc, None)\n  Ref.SetLocRefType(Loc, LocType)\n  Ref.ClearFromOldLocations()";
        const string calls = "log ObjectReference.SetLocRefType " + Door + " location=" + Location + " refType=" + RefType
            + "|log ObjectReference.SetLocRefType " + Door + " location=" + Location + " refType=None"
            + "|log ObjectReference.SetLocRefType " + Door + " location=" + Location + " refType=" + RefType
            + "|log ObjectReference.ClearFromOldLocations " + Door;
        foreach (var native in new[] { "ObjectReference.SetLocRefType", "ObjectReference.ClearFromOldLocations" })
        {
            Same(native, NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door)), ("Loc", Plain(Location)), ("LocType", Plain(RefType))), calls);
            Same(native, NativeTargetKind.EngineObject, body, Props(("Ref", Placed(Door)), ("Loc", Owned(Location)), ("LocType", Owned(RefType))), calls);
        }
        RefusesUnfilledAlias("ObjectReference.SetLocRefType", NativeTargetKind.EngineObject, "Ref.SetLocRefType(Loc, LocType)",
            Props(("Ref", Alias()), ("Loc", Plain(Location)), ("LocType", Plain(RefType))));
        RefusesUnfilledAlias("ObjectReference.ClearFromOldLocations", NativeTargetKind.EngineObject, "Ref.ClearFromOldLocations()", Props(("Ref", Alias())));
        Same("ObjectReference.SetLocRefType", NativeTargetKind.EngineObject, "Ref.SetLocRefType(Loc, LocType)", Props(("Ref", Plain(Door)), ("LocType", Plain(RefType))), "");
    }

    [Fact]
    public void IsWithinBuildableAreaAsksTheSharedWorkshopCheckOnceAdopted()
    {
        const string body = "B = Ref.IsWithinBuildableArea(Target)\n  C = Target.IsWithinBuildableArea(Ref)";
        Same("ObjectReference.IsWithinBuildableArea", NativeTargetKind.EngineObject, body, Props(("Ref", Plain(Door)), ("Target", Placed(Other))),
            "buildable " + Door + " " + Other + "|buildable " + Other + " " + Door, "B=True;C=False;");
        Same("ObjectReference.IsWithinBuildableArea", NativeTargetKind.EngineObject, "B = Ref.IsWithinBuildableArea(Target)", Props(("Ref", Plain(Door))), "", "B=False;");
        RefusesUnfilledAlias("ObjectReference.IsWithinBuildableArea", NativeTargetKind.EngineObject, "B = Ref.IsWithinBuildableArea(Target)", Props(("Ref", Plain(Door)), ("Target", Alias())));
    }

    [Fact]
    public void FormListGetAtReturnsTypedFormsThroughTheSharedHostOnceAdopted()
    {
        const string body = "Probe.Seen(Kws.GetAt(0))\n  Probe.Seen(Kws.GetAt(1))\n  Probe.Seen(Kws.GetAt(5))";
        Same("FormList.GetAt", NativeTargetKind.EngineObject, body, Props(("Kws", Plain(TypedList))),
            $"resolve {FiledQuest}|seen {FiledQuest}||Quest|resolve {FiledUnknownKind}|seen {FiledUnknownKind}||" + "|seen none");
        Same("FormList.GetAt", NativeTargetKind.EngineObject, "Probe.Seen(Kws.GetAt(0))", Props(("Kws", Plain(Other))),
            $"log FormList.GetAt on {Other}: Radicle has no FormList with that key|seen none");
        RefusesUnfilledAlias("FormList.GetAt", NativeTargetKind.EngineObject, "Probe.Seen(Kws.GetAt(0))", Props(("Kws", Alias())));
        StaysLegacy("FormList.GetAt", NativeTargetKind.EngineObject, "Probe.Seen(Kws.GetAt(0))", Props(("Kws", Plain(TypedList))), callbacks: false);
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class WorldInteractionAdoptionPortTests : HostFixture
{
    private const string Target = "000100:Base.esm";
    private const string NodeB = "000101:Base.esm";
    private const string NodeC = "000102:Base.esm";
    private const string Marker = "000110:Base.esm";
    private const string UnknownMarker = "000111:Base.esm";
    private const string DoorRef = "000120:Base.esm";
    private const string AnimRef = "000121:Base.esm";
    private const string KeywordForm = "000300:Base.esm";
    private const string Quest = "000200:Base.esm";

    private sealed class DoorSide : IReferenceOpenAccess
    {
        public Dictionary<string, bool> Open { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool TrySetOpen(string refKey, bool open)
        {
            Open[refKey] = open;
            return true;
        }

        public bool TryGetOpen(string refKey, out bool open) => Open.TryGetValue(refKey, out open);
    }

    private sealed class OpenClips : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) =>
            animation == "Open" ? new AnimationClip("Open", 1.0f, Array.Empty<AnimationKey>()) : null;
    }

    private sealed class LiveWorldSide : IWorldValueOwner
    {
        public Dictionary<string, (bool Blocked, bool HideText)> Blocks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Key, bool Blocked, bool HideText)> BlockCalls { get; } = new();
        public List<string> FastTravelRequests { get; } = new();
        public FastTravelState Travel { get; } = new(key =>
            StringComparer.OrdinalIgnoreCase.Equals(key, Marker) ? new MapMarkerState(false, false) : null);
        public Dictionary<(string RefKey, string Keyword), string> Links { get; } = new();
        public Dictionary<string, int> OpenStates { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool IsDoorLocked(string key) => false;
        public int GetLockLevel(string key) => 0;
        public bool SetDoorLocked(string key, bool locked, bool isLockOperation) => false;
        public double GetGlobalValue(string key) => 0;
        public bool SetGlobalValue(string key, double value) => false;

        public bool? IsActivationBlocked(string key) => Blocks.TryGetValue(key, out var state) && state.Blocked;

        public bool? SetActivationBlocked(string key, bool blocked, bool hideActivateText)
        {
            Blocks[key] = (blocked, hideActivateText);
            BlockCalls.Add((key, blocked, hideActivateText));
            return true;
        }

        public bool? RequestFastTravel(string destinationRefKey)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(destinationRefKey, UnknownMarker)) return false;
            FastTravelRequests.Add(destinationRefKey);
            return true;
        }

        public bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) => Travel.AddToMap(markerRefKey, allowFastTravel);

        public bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) => Travel.SetMarkerTravel(markerRefKey, enabled);

        public bool? CanFastTravelToMarker(string markerRefKey) => Travel.Marker(markerRefKey) is { CanTravel: true };

        public bool TryGetLinkedReference(string refKey, string? keywordKey, out string? targetRefKey)
        {
            var lookup = (refKey.ToUpperInvariant(), string.IsNullOrWhiteSpace(keywordKey) ? string.Empty : keywordKey.ToUpperInvariant());
            targetRefKey = Links.TryGetValue(lookup, out var next) ? next : null;
            return true;
        }

        public int? GetOpenState(string key) => OpenStates.TryGetValue(key, out var state) ? state : 0;
    }

    private sealed class MinimalWorldQuery : IWorldQueryService
    {
        public bool CellExists(string cellKey) => false;
        public string? GetCurrentCellKey() => null;
        public string? GetCurrentWorldspaceKey() => null;
        public bool TryGetReferencePosition(string refKey, out EngineVector3 position) { position = EngineVector3.Zero; return false; }
        public bool TryGetReferenceTransform(string refKey, out EngineTransform transform) { transform = EngineTransform.Identity; return false; }
        public bool IsReferenceEnabled(string refKey) => false;
        public bool IsReferenceLoaded(string refKey) => false;
        public bool IsDoorLocked(string doorRefKey) => false;
        public int GetLockLevel(string doorRefKey) => 0;
        public bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey) => false;
        public double GetDistance(string fromRefKey, string toRefKey) => double.PositiveInfinity;
        public bool IsPluginInstalled(string pluginName) => false;
        public double GetGlobalValue(string globalKey) => 0;
        public IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null) => Array.Empty<string>();
    }

    private sealed class MinimalWorldMutation : IWorldMutationService
    {
        public bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn) => false;
        public bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation) => false;
        public bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform) => false;
        public string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled) => null;
        public bool DeleteReference(string refKey) => false;
        public bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation) => false;
        public bool SetLockLevel(string doorRefKey, int lockLevel) => false;
        public bool SetOpenState(string refKey, bool open, bool immediate) => false;
        public bool SetActivateTextOverride(string refKey, string? text) => false;
        public bool SetGlobalValue(string globalKey, double value) => false;
        public void PreloadTargetArea(string refKey) { }
        public bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly) => false;
    }

    private static EngineServicesContainer Services(WorldQueryService query, QuestSceneService quests) =>
        new(query, new WorldMutationService(query), new ActorStateService(), new ActorPresentationService(),
            new FactionService(), new InputLayerService(), new InventoryService(), quests,
            new AudioVisualService(), new UiMenuService());

    private (long[] Values, LiveWorldSide ServiceSide, List<(string, bool, bool)> LegacyBlocks, List<string> LegacyTravel,
        FastTravelState LegacyTravelState, int Adopted, bool Completed, string Failure)
        RunWorld(bool adopt, string body, bool fillAlias = false, bool cyclicLinks = false, bool adoptBeforeBind = false)
    {
        var values = new List<long>();
        var gate = TestHosts.Gate(
            (ActivationNativeAdapters.SystemKey, "APPROXIMATED"),
            (FastTravelNativeAdapters.SystemKey, "APPROXIMATED"),
            (ReferenceLinkNativeAdapters.SystemKey, "APPROXIMATED"),
            (ReferenceOpenNativeAdapters.SystemKey, "APPROXIMATED"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Keyword", null),
            TestHosts.Stub("ObjectReference", null,
                "Function BlockActivation(bool abBlocked = true, bool abHideActivateText = false) native",
                "bool Function IsActivationBlocked() native",
                "Function AddToMap(bool abAllowFastTravel = false) native",
                "bool Function CanFastTravelToMarker() native",
                "bool Function CanFastTravelToMapMarker() native",
                "Function EnableFastTravel(bool abEnable = true) native",
                "int Function CountLinkedRefChain(Keyword apKeyword = None, int maxExpectedLinkedRefs = 100) native",
                "int Function GetOpenState() native"),
            TestHosts.Stub("Game", null,
                "Function FastTravel(ObjectReference akDestination) global native"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Ref() global native",
                "ObjectReference Function MarkerRef() global native",
                "ObjectReference Function BadMarkerRef() global native",
                "ObjectReference Function DoorRef() global native",
                "ObjectReference Function AnimRef() global native",
                "ObjectReference Function AliasRef() global native",
                "Keyword Function Kw() global native",
                "Function ReportInt(int value) global native",
                "Function ReportBool(bool value) global native"),
            new ScriptSpec("Caller", "Scriptname Caller\nFunction Run()\n  ObjectReference r = Probe.Ref()\n  ObjectReference m = Probe.MarkerRef()\n" + body + "\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Ref"), _ => PapyrusValue.FromObject(new EngineObjectReference(Target) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "MarkerRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(Marker) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "BadMarkerRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(UnknownMarker) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "DoorRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(DoorRef) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "AnimRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(AnimRef) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "AliasRef"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForQuestAlias(Quest, 1)) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Kw"), _ => PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(KeywordForm)) { ScriptType = "Keyword" }));
        host.RegisterNative(new NativeId("Probe", "ReportInt"), arguments => { values.Add(arguments[0].Integer); return PapyrusValue.None; });
        host.RegisterNative(new NativeId("Probe", "ReportBool"), arguments => { values.Add(arguments[0].Flag ? 1 : 0); return PapyrusValue.None; });

        var legacyBlocks = new List<(string, bool, bool)>();
        var legacyBlockState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var legacyTravel = new List<string>();
        var legacyTravelState = new FastTravelState(key =>
            StringComparer.OrdinalIgnoreCase.Equals(key, Marker) ? new MapMarkerState(false, false) : null);
        var legacyDoors = new DoorSide();
        legacyDoors.Open[DoorRef] = true;
        var animations = new ReferenceAnimations(new OpenClips());
        animations.Play(AnimRef, "Open");

        var liveSide = new LiveWorldSide();
        liveSide.OpenStates[DoorRef] = ReferenceOpenStates.Open;
        liveSide.OpenStates[AnimRef] = animations.OpenState(AnimRef) ?? 0;

        liveSide.Links[(Target.ToUpperInvariant(), string.Empty)] = NodeB;
        liveSide.Links[(NodeB.ToUpperInvariant(), string.Empty)] = NodeC;
        if (cyclicLinks) liveSide.Links[(NodeC.ToUpperInvariant(), string.Empty)] = Target;
        liveSide.Links[(Target.ToUpperInvariant(), KeywordForm.ToUpperInvariant())] = NodeC;

        string? LegacyLinkRead(string refKey, string? keywordKey)
        {
            var lookup = (refKey.ToUpperInvariant(), string.IsNullOrWhiteSpace(keywordKey) ? string.Empty : keywordKey.ToUpperInvariant());
            return liveSide.Links.TryGetValue(lookup, out var next) ? next : null;
        }

        var worldQuery = new WorldQueryService(liveValues: liveSide);
        var quests = new QuestSceneService();
        if (fillAlias) Assert.True(quests.ForceAliasToReference(Quest, "1", Marker));
        var services = Services(worldQuery, quests);

        var adopted = adoptBeforeBind ? WorldInteractionServiceAdoption.Enable((RadicleScriptHost)host, services) : 0;
        new ActivationNativeAdapters(host, gate,
            (key, blocked, hide) => { legacyBlockState[key] = blocked; legacyBlocks.Add((key, blocked, hide)); },
            key => legacyBlockState.TryGetValue(key, out var blocked) && blocked,
            (q, id) => fillAlias && q == Quest && id == 1 ? Marker : null).Bind();
        new FastTravelNativeAdapters(host, gate, legacyTravelState,
            key =>
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(key, UnknownMarker)) return false;
                legacyTravel.Add(key);
                return true;
            },
            resolveAlias: (q, id) => fillAlias && q == Quest && id == 1 ? Marker : null).Bind();
        new ReferenceLinkNativeAdapters(host, gate, LegacyLinkRead).Bind();
        new ReferenceOpenNativeAdapters(host, gate, legacyDoors, animations).Bind();
        if (adopt) adopted = WorldInteractionServiceAdoption.Enable((RadicleScriptHost)host, services);

        var instance = host.Attach("Caller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        return (values.ToArray(), liveSide, legacyBlocks, legacyTravel, legacyTravelState, adopted, result.Completed, TestHosts.Describe(host, result));
    }

    [Fact]
    public void ActivationAndFastTravelMatchLegacyOnBothPaths()
    {
        const string body =
            "  Probe.ReportBool(r.IsActivationBlocked())\n" +
            "  r.BlockActivation()\n" +
            "  Probe.ReportBool(r.IsActivationBlocked())\n" +
            "  r.BlockActivation(true, true)\n" +
            "  r.BlockActivation(false)\n" +
            "  Probe.ReportBool(r.IsActivationBlocked())\n" +
            "  Probe.ReportBool(m.CanFastTravelToMarker())\n" +
            "  Probe.ReportBool(m.CanFastTravelToMapMarker())\n" +
            "  m.AddToMap()\n" +
            "  Probe.ReportBool(m.CanFastTravelToMarker())\n" +
            "  m.AddToMap(true)\n" +
            "  Probe.ReportBool(m.CanFastTravelToMarker())\n" +
            "  Probe.ReportBool(m.CanFastTravelToMapMarker())\n" +
            "  m.EnableFastTravel(false)\n" +
            "  Probe.ReportBool(m.CanFastTravelToMarker())\n" +
            "  m.EnableFastTravel()\n" +
            "  Probe.ReportBool(m.CanFastTravelToMapMarker())\n" +
            "  Game.FastTravel(m)\n";
        var generated = RunWorld(adopt: true, body, adoptBeforeBind: true);
        var legacy = RunWorld(adopt: false, body);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(9, generated.Adopted);
        Assert.Equal(legacy.Values, generated.Values);
        Assert.Equal(new long[] { 0, 1, 0, 0, 0, 0, 1, 1, 0, 1 }, generated.Values);
        Assert.Equal(legacy.LegacyBlocks, generated.ServiceSide.BlockCalls);
        Assert.Equal(legacy.LegacyTravel, generated.ServiceSide.FastTravelRequests);
        Assert.Empty(generated.LegacyBlocks);
        Assert.Empty(generated.LegacyTravel);
    }

    [Fact]
    public void LinkedRefChainAndOpenStateMatchLegacyOnBothPaths()
    {
        const string body =
            "  Keyword k = Probe.Kw()\n" +
            "  Probe.ReportInt(r.CountLinkedRefChain())\n" +
            "  Probe.ReportInt(r.CountLinkedRefChain(k))\n" +
            "  Probe.ReportInt(r.CountLinkedRefChain(None, 1))\n" +
            "  Probe.ReportInt(r.CountLinkedRefChain(None, 0))\n" +
            "  Probe.ReportInt(Probe.DoorRef().GetOpenState())\n" +
            "  Probe.ReportInt(Probe.AnimRef().GetOpenState())\n" +
            "  Probe.ReportInt(r.GetOpenState())\n";
        var generated = RunWorld(adopt: true, body, cyclicLinks: true);
        var legacy = RunWorld(adopt: false, body, cyclicLinks: true);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(legacy.Values, generated.Values);
        Assert.Equal(new long[] { 3, 2, 2, 1, ReferenceOpenStates.Open, ReferenceOpenStates.Opening, 0 }, generated.Values);
    }

    [Fact]
    public void AliasResolutionAndRefusalMatchLegacy()
    {
        const string aliasAllowedBody =
            "  ObjectReference alias = Probe.AliasRef()\n" +
            "  alias.BlockActivation(true, false)\n" +
            "  Probe.ReportBool(alias.IsActivationBlocked())\n" +
            "  alias.AddToMap(true)\n" +
            "  Probe.ReportBool(alias.CanFastTravelToMarker())\n" +
            "  Game.FastTravel(alias)\n";
        var generated = RunWorld(adopt: true, aliasAllowedBody, fillAlias: true);
        var legacy = RunWorld(adopt: false, aliasAllowedBody, fillAlias: true);

        Assert.True(generated.Completed, generated.Failure);
        Assert.True(legacy.Completed, legacy.Failure);
        Assert.Equal(legacy.Values, generated.Values);
        Assert.Equal(new long[] { 1, 1 }, generated.Values);
        Assert.Equal(new[] { Marker }, generated.ServiceSide.FastTravelRequests);

        var openOnAliasGenerated = RunWorld(adopt: true, "  Probe.AliasRef().GetOpenState()\n", fillAlias: true);
        var openOnAliasLegacy = RunWorld(adopt: false, "  Probe.AliasRef().GetOpenState()\n", fillAlias: true);
        Assert.False(openOnAliasGenerated.Completed);
        Assert.False(openOnAliasLegacy.Completed);

        var linkOnAliasGenerated = RunWorld(adopt: true, "  Probe.AliasRef().CountLinkedRefChain()\n", fillAlias: true);
        var linkOnAliasLegacy = RunWorld(adopt: false, "  Probe.AliasRef().CountLinkedRefChain()\n", fillAlias: true);
        Assert.False(linkOnAliasGenerated.Completed);
        Assert.False(linkOnAliasLegacy.Completed);

        var badTravelGenerated = RunWorld(adopt: true, "  Game.FastTravel(Probe.BadMarkerRef())\n");
        var badTravelLegacy = RunWorld(adopt: false, "  Game.FastTravel(Probe.BadMarkerRef())\n");
        Assert.False(badTravelGenerated.Completed);
        Assert.False(badTravelLegacy.Completed);
    }

    [Fact]
    public void DefaultInterfaceMembersRefuseWhenUnconnected()
    {
        IWorldQueryService query = new MinimalWorldQuery();
        IWorldMutationService mutation = new MinimalWorldMutation();

        Assert.Throws<UnimplementedNativeException>(() => query.IsActivationBlocked(Target));
        Assert.Throws<UnimplementedNativeException>(() => query.IsNoFavorAllowed(Target));
        Assert.Throws<UnimplementedNativeException>(() => query.CanFastTravelToMarker(Marker));
        Assert.Throws<UnimplementedNativeException>(() => query.GetLinkedReference(Target));
        Assert.Throws<UnimplementedNativeException>(() => query.GetOpenState(DoorRef));
        Assert.Throws<UnimplementedNativeException>(() => mutation.SetActivationBlocked(Target, true, false));
        Assert.Throws<UnimplementedNativeException>(() => mutation.SetNoFavorAllowed(Target, true));
        Assert.Throws<UnimplementedNativeException>(() => mutation.RequestFastTravel(Marker));
        Assert.Throws<UnimplementedNativeException>(() => mutation.AddMapMarkerToMap(Marker, true));
        Assert.Throws<UnimplementedNativeException>(() => mutation.SetMapMarkerFastTravel(Marker, true));
    }

    [Fact]
    public void SetNoFavorAllowedTracksPerReferenceFlagWithTrueDefaultAndInheritedCalls()
    {
        var world = new WorldQueryService();
        var mutation = new WorldMutationService(world);
        var receiver = EngineValue.FromReference(new EngineRefHandle(Target));

        Assert.False(world.IsNoFavorAllowed(Target));
        WorldInteractionServiceNativeAdapters.SetNoFavorAllowed(mutation, receiver, Array.Empty<EngineValue>());
        Assert.True(world.IsNoFavorAllowed(Target));
        WorldInteractionServiceNativeAdapters.SetNoFavorAllowed(mutation, receiver, new[] { EngineValue.FromBool(false) });
        Assert.False(world.IsNoFavorAllowed(Target));
        WorldInteractionServiceNativeAdapters.SetNoFavorAllowed(mutation, receiver, new[] { EngineValue.FromBool(true) });
        Assert.True(world.IsNoFavorAllowed(Target));
        Assert.Throws<InvalidOperationException>(() =>
            WorldInteractionServiceNativeAdapters.SetNoFavorAllowed(mutation, receiver, new[] { EngineValue.FromInt(1) }));

        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null, "Function SetNoFavorAllowed(bool abNoFavorAllowed = true) native"),
            new ScriptSpec("DefaultBlockFollowerActivation",
                "Scriptname DefaultBlockFollowerActivation extends ObjectReference\n" +
                "Function OnLoad()\n  SetNoFavorAllowed()\nEndFunction\n" +
                "Function Allow()\n  SetNoFavorAllowed(false)\nEndFunction\n")));
        var services = new EngineServicesContainer(world, mutation, new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(),
            new QuestSceneService(), new AudioVisualService(), new UiMenuService());
        foreach (var native in WorldInteractionServiceNativeAdapters.Adopted)
            host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject);

        var script = host.Attach("DefaultBlockFollowerActivation", owner: PapyrusOwnerId.ForPlacedReference("000100:Test.esm", DoorRef));
        Assert.True(host.Initialize(script).Completed, script.Failure);
        Assert.False(world.IsNoFavorAllowed(DoorRef));
        Assert.True(host.RunEvent(script, "OnLoad").Completed, host.LastNativeFailure);
        Assert.True(world.IsNoFavorAllowed(DoorRef));
        Assert.True(host.RunEvent(script, "Allow").Completed, host.LastNativeFailure);
        Assert.False(world.IsNoFavorAllowed(DoorRef));

        Assert.True(world.RegisterCell("000100:Test.esm"));
        Assert.True(world.RegisterReference(Target, new("000100:Test.esm", "000200:Test.esm", EngineTransform.Identity)));
        Assert.True(mutation.SetNoFavorAllowed(Target, true));
        Assert.True(world.IsNoFavorAllowed(Target));
        Assert.True(mutation.DeleteReference(Target));
        Assert.False(world.IsNoFavorAllowed(Target));

        Assert.True(mutation.SetNoFavorAllowed(DoorRef, true));
        Assert.True(world.IsNoFavorAllowed(DoorRef));
        world.Clear();
        Assert.False(world.IsNoFavorAllowed(DoorRef));
    }

    [Fact]
    public void SetNoFavorAllowedBlocksFavorModeActivationUntilCleared()
    {
        const string CellKey = "000100:Test.esm";
        const string BaseKey = "000200:Test.esm";
        const string Follower = DoorRef;
        const string PaddedTarget = "00000100:Base.esm";
        const string PaddedFollower = "00000120:Base.esm";
        var world = new WorldQueryService();
        var state = new ActorStateService();
        var overlay = new ActorRuntimeOverlay();
        var actors = new LiveActorValueService(
            state,
            new ActorValueOverlay(),
            new ActiveMagicEffects(),
            (string _, string _, out string source) => { source = ""; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(overlay)));
        var mutation = new WorldMutationService(world, isActorDoingFavor: actors.IsActorDoingFavor);
        Assert.True(world.RegisterCell(CellKey));
        Assert.True(world.RegisterReference(Target, new(CellKey, BaseKey, EngineTransform.Identity)));
        Assert.True(world.RegisterReference(Follower, new(CellKey, BaseKey, EngineTransform.Identity)));
        Assert.True(state.SetState(Follower, new ActorStateService.State()));

        actors.SetActorDoingFavor(PaddedFollower, true, false);
        Assert.True(actors.IsActorDoingFavor(Follower));
        Assert.True(mutation.ActivateReference(Target, Follower, false));
        Assert.Equal((Follower, false), world.GetReferenceState(Target)!.LastActivation);

        Assert.True(mutation.SetNoFavorAllowed(PaddedTarget, true));
        Assert.True(world.IsNoFavorAllowed(Target));
        Assert.True(mutation.ActivateReference(Target, null, false));
        Assert.Equal(((string?)null, false), world.GetReferenceState(Target)!.LastActivation);
        Assert.False(mutation.ActivateReference(Target, Follower, false));
        Assert.Equal(((string?)null, false), world.GetReferenceState(Target)!.LastActivation);
        Assert.False(mutation.ActivateReference(Target, Follower, true));
        Assert.Equal(((string?)null, false), world.GetReferenceState(Target)!.LastActivation);

        Assert.True(mutation.SetNoFavorAllowed(Target, false));
        Assert.False(world.IsNoFavorAllowed(PaddedTarget));
        Assert.True(mutation.ActivateReference(Target, Follower, false));
        Assert.Equal((Follower, false), world.GetReferenceState(Target)!.LastActivation);

        Assert.True(mutation.SetNoFavorAllowed(Target, true));
        actors.SetActorDoingFavor(Follower, false, false);
        Assert.False(actors.IsActorDoingFavor(PaddedFollower));
        Assert.True(mutation.ActivateReference(Target, Follower, false));

        actors.SetActorDoingFavor(Follower, true, true);
        Assert.False(mutation.ActivateReference(Target, Follower, false));
        Assert.True(actors.KillActor(Follower));
        Assert.False(actors.IsActorDoingFavor(Follower));
        Assert.False(overlay.IsDoingFavor(Follower));
        Assert.True(mutation.ActivateReference(Target, Follower, false));

        actors.SetActorDoingFavor(Follower, true, false);
        Assert.False(mutation.ActivateReference(Target, Follower, false));
        Assert.True(actors.ResurrectActor(Follower));
        Assert.False(actors.IsActorDoingFavor(Follower));
        Assert.False(overlay.IsDoingFavor(Follower));
        Assert.True(mutation.ActivateReference(Target, Follower, false));

        world.Clear();
        Assert.False(world.IsNoFavorAllowed(Target));
    }
}
}
