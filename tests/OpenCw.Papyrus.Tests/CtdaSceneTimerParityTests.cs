using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;
using DialogueInfo = Radicle.Interop.DialogueInfo;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Papyrus.Tests;

public sealed class CtdaSceneTimerParityTests
{
    private const string Quest = "027411:Test.esm";
    private const string Scene = "03467E:Test.esm";

    private sealed class StubActorFacts : IConditionFacts
    {
        public bool? IsDead { get; init; }
        public double? Level { get; init; }
        public int? Sex { get; init; }
        public FormKey? IdForm { get; init; }
        public Dictionary<FormKey, int> Factions { get; } = new();
        public Dictionary<FormKey, int> Items { get; } = new();
        public bool? IsId(FormKey form) => IdForm is { } id ? id == form : null;
        public bool? InFaction(FormKey faction) => Factions.TryGetValue(faction, out var rank) && rank >= 0;
        public int? FactionRank(FormKey faction) => Factions.TryGetValue(faction, out var rank) ? rank : -1;
        public int? ItemsHeld(FormKey item) => Items.TryGetValue(item, out var count) ? count : 0;
    }

    private sealed class ParitySceneWorld : ISceneWorld
    {
        public List<string> Calls { get; } = new();
        public bool? QuestEnabled { get; set; } = true;
        public bool? TimeFrozen { get; set; }
        public bool? ActorInDialogue { get; set; }
        public bool? ActorsInCombat { get; set; }
        public bool? ActorsObservingCombat { get; set; }
        public int PackageTokenCounter;

        public string? ResolveActor(string quest, int alias) => $"A{alias}:Test.esm";

        public SpeechResult Speak(string context, string topic, string? actor)
        {
            Calls.Add($"speak:{topic}:{actor}");
            return new SpeechResult(SpeechStatus.Spoken, 10.0, "");
        }

        public void StopSpeech(string context, string actor) => Calls.Add($"stop-speech:{actor}");

        public void PauseSpeech(string context, string actor, bool paused) =>
            Calls.Add($"pause-speech:{actor}:{paused}");

        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            var token = ++PackageTokenCounter;
            Calls.Add($"begin-pkg:{package}:{actor}#{token}");
            return new PackageResult(true, "", token);
        }

        public void EndPackage(string package, string? actor, object? invocation) =>
            Calls.Add($"end-pkg:{package}:{actor}#{invocation}");

        public void PausePackage(string package, string? actor, object? invocation, bool paused) =>
            Calls.Add($"pause-pkg:{package}:{actor}#{invocation}:{paused}");

        public bool SetStage(string quest, int stage)
        {
            Calls.Add($"stage:{stage}");
            return true;
        }

        public bool? IsQuestEnabledForScene(string quest) => QuestEnabled;
        public bool? IsTimeFrozen => TimeFrozen;
        public bool? IsSceneActorInPlayerDialogue(string scene, IReadOnlyList<string> actors) => ActorInDialogue;
        public bool? AreSceneActorsInCombat(string scene, IReadOnlyList<string> actors) => ActorsInCombat;
        public bool? AreSceneActorsObservingCombat(string scene, IReadOnlyList<string> actors) => ActorsObservingCombat;
    }

    // ---- [1.2] Generic CTDA flag handling ----

    [Fact]
    public void SwapSubjectAndTargetSwapsOnlyWhenBothSubjectAndTargetArePresent()
    {
        var swapRule = new CtdaRule(CtdaEvaluator.FlagSwapSubjectAndTarget, BitConverter.SingleToUInt32Bits(1f), 0, (uint)CtdaRunOn.Subject, 0);

        var both = CtdaEvaluator.ResolveSubjectAndTarget(swapRule, 0, new CtdaContext(SubjectRef: "A", TargetRef: "B"));
        Assert.Equal(("B", "A"), both);

        // When target is null, swapping does nothing.
        var noTarget = CtdaEvaluator.ResolveSubjectAndTarget(swapRule, 0, new CtdaContext(SubjectRef: "A", TargetRef: null));
        Assert.Equal(("A", (string?)null), noTarget);

        // RunOn=QuestAlias clears target to null, so Swap is a no-op.
        var aliasRule = swapRule with { RunOn = (uint)CtdaRunOn.QuestAlias };
        var aliasResolved = CtdaEvaluator.ResolveSubjectAndTarget(aliasRule, 3, new CtdaContext(
            SubjectRef: "A",
            TargetRef: "B",
            ScopeQuest: Quest,
            ResolveAlias: (q, id) => q == Quest && id == 3 ? "ALIAS_REF" : null));
        Assert.Equal(("ALIAS_REF", (string?)null), aliasResolved);

        // RunOn=CombatTarget sets target=originalSubject, subject=combatTarget; Swap flips them back.
        var combatRule = swapRule with { RunOn = (uint)CtdaRunOn.CombatTarget };
        var combatResolved = CtdaEvaluator.ResolveSubjectAndTarget(combatRule, 0, new CtdaContext(
            SubjectRef: "NPC",
            TargetRef: "OTHER",
            ResolveCombatTarget: actor => actor == "NPC" ? "ENEMY" : null));
        Assert.Equal(("NPC", "ENEMY"), combatResolved);
    }

    [Fact]
    public void UseAliasesAndUsePackageDataResolveParamsWithVanillaPrecedence()
    {
        var meta = new CtdaParamMeta(Param0IsReference: true, Param0IsForm: true, Param1IsReference: false, Param1IsForm: false, RequiresSubject: true);
        var context = new CtdaContext(
            SubjectRef: "SUBJ",
            TargetRef: "TARG",
            ScopeQuest: Quest,
            ResolveAlias: (q, id) => q == Quest && id == 4 ? "ALIAS_4" : null,
            ResolvePackageDataRef: (_, _, uid) => uid == 4 ? "PACK_REF_4" : null,
            ResolvePackageDataValue: uid => uid == 7 ? CtdaPackageValue.FromFloat(9.8f) : uid == 8 ? CtdaPackageValue.FromBool(true) : null);

        // UseAliases (0x02) resolves reference param from alias.
        var aliasRule = new CtdaRule(CtdaEvaluator.FlagUseAliases, 0, 0, 0, 0);
        var aliasCheck = CtdaEvaluator.Resolve(aliasRule, 0, EngineValue.FromInt(4), EngineValue.None, meta, context);
        Assert.Equal("ALIAS_4", aliasCheck.Param0.Text);

        // When both UseAliases (0x02) and UsePackageData (0x08) are set, UseAliases wins (if / else if in vanilla).
        var bothRule = new CtdaRule(CtdaEvaluator.FlagUseAliases | CtdaEvaluator.FlagUsePackageData, 0, 0, 0, 0);
        var bothCheck = CtdaEvaluator.Resolve(bothRule, 0, EngineValue.FromInt(4), EngineValue.None, meta, context);
        Assert.Equal("ALIAS_4", bothCheck.Param0.Text);

        // UsePackageData (0x08) resolves reference param via package data ref and scalar non-form param via Int/Float/Bool.
        var packRule = new CtdaRule(CtdaEvaluator.FlagUsePackageData, 0, 0, 0, 0);
        var packCheck = CtdaEvaluator.Resolve(packRule, 0, EngineValue.FromInt(4), EngineValue.FromInt(7), meta, context);
        Assert.Equal("PACK_REF_4", packCheck.Param0.Text);
        Assert.Equal(9L, packCheck.Param1.Integer); // float 9.8f truncated to int 9 per vanilla

        var packBoolCheck = CtdaEvaluator.Resolve(packRule, 0, EngineValue.FromInt(4), EngineValue.FromInt(8), meta, context);
        Assert.Equal(1L, packBoolCheck.Param1.Integer);

        // Default (neither 0x02 nor 0x08): empty reference param0 defaults to resolved target.
        var plainRule = new CtdaRule(0, 0, 0, 0, 0);
        var defaultRefCheck = CtdaEvaluator.Resolve(plainRule, 0, EngineValue.None, EngineValue.None, meta, context);
        Assert.Equal("TARG", defaultRefCheck.Param0.Text);
    }

    [Fact]
    public void GenericCtdaEvaluatorEvaluatesSwapAndAliasAndPackageDataEndToEnd()
    {
        var getDead = RadicleConditionFunctions.Id("GetDead")!.Value;
        var getIsSex = RadicleConditionFunctions.Id("GetIsSex")!.Value;
        var getIsId = RadicleConditionFunctions.Id("GetIsID")!.Value;
        var targetForm = new FormKey("Test.esm", 0x555);

        var facts = new Dictionary<string, IConditionFacts>(StringComparer.Ordinal)
        {
            ["SUBJ"] = new StubActorFacts { IsDead = false, Sex = 0, IdForm = new FormKey("Test.esm", 0x111) },
            ["TARG"] = new StubActorFacts { IsDead = true, Sex = 1, IdForm = targetForm },
        };
        var context = new CtdaContext(
            SubjectRef: "SUBJ",
            TargetRef: "TARG",
            ScopeQuest: Quest,
            ResolveAlias: (_, id) => id == 2 ? targetForm.ToString() : null,
            ResolvePackageDataValue: uid => uid == 5 ? CtdaPackageValue.FromInt(1) : null);

        // SwapSubjectAndTarget (0x10) on GetDead == 1 checks TARG (dead=true) instead of SUBJ (dead=false).
        var swapRow = new RadicleCondition(CtdaEvaluator.FlagSwapSubjectAndTarget, BitConverter.SingleToUInt32Bits(1f), getDead, 0, 0, 0, (uint)ConditionRunOn.Subject, 0, 0, null, null);
        Assert.Equal(CtdaVerdict.True, ConditionFunctionProvider.Verdict([new RecipeCondition(swapRow, null, null, null, null)], context, key => facts.GetValueOrDefault(key)));

        // UsePackageData (0x08) on GetIsSex with UID=5 (int 1) on Target (Sex=1) -> True.
        var packRow = new RadicleCondition(CtdaEvaluator.FlagUsePackageData, BitConverter.SingleToUInt32Bits(1f), getIsSex, 0, 5, 0, (uint)ConditionRunOn.Target, 0, 0, null, null);
        Assert.Equal(CtdaVerdict.True, ConditionFunctionProvider.Verdict([new RecipeCondition(packRow, null, null, null, null)], context, key => facts.GetValueOrDefault(key)));

        // UseAliases (0x02) on GetIsID with alias 2 -> resolves to targetForm on Target -> True.
        var aliasRow = new RadicleCondition(CtdaEvaluator.FlagUseAliases, BitConverter.SingleToUInt32Bits(1f), getIsId, 0, 2, 0, (uint)ConditionRunOn.Target, 0, 0, null, null);
        Assert.Equal(CtdaVerdict.True, ConditionFunctionProvider.Verdict([new RecipeCondition(aliasRow, null, null, null, null)], context, key => facts.GetValueOrDefault(key)));
    }

    // ---- [1.3] All 11 CTDA RunOn modes (0..10) ----

    [Fact]
    public void AllElevenRunOnModesResolveExpectedActors()
    {
        var context = new CtdaContext(
            SubjectRef: "SUBJ",
            TargetRef: "TARG",
            ScopeQuest: Quest,
            ScopeActor: "SCOPE_ACTOR",
            PlayerRef: SceneRuntime.PlayerRefKey,
            CommandTargetRef: "CMD_TARGET",
            EventCameraRef: "CAM_REF",
            ResolveReference: raw => raw == 0x1234 ? "NON_PLAYER_REF" : null,
            ResolveCombatTarget: actor => actor == "SUBJ" ? "COMBAT_TARGET" : null,
            ResolveLinkedRef: (actor, kw) => actor == "SUBJ" && kw == 0xAA ? "LINKED_REF" : null,
            ResolveAlias: (q, id) => q == Quest && id == 5 ? "ALIAS_REF" : null,
            ResolvePackageDataRef: (actor, q, uid) => actor == "SCOPE_ACTOR" && q == Quest && uid == 6 ? "PACK_REF" : null,
            ResolveEventRef: idx => idx == 7 ? "EVENT_REF" : null,
            ResolveKiller: actor => actor == "SUBJ" ? "KILLER_REF" : null);

        (string? Subject, string? Target) Eval(CtdaRunOn runOn, uint reference = 0, int dataId = 0) =>
            CtdaEvaluator.ResolveSubjectAndTarget(new CtdaRule(0, 0, 0, (uint)runOn, reference), dataId, context);

        Assert.Equal(("SUBJ", "TARG"), Eval(CtdaRunOn.Subject));
        Assert.Equal(("TARG", "SUBJ"), Eval(CtdaRunOn.Target));
        Assert.Equal(("NON_PLAYER_REF", "TARG"), Eval(CtdaRunOn.Reference, reference: 0x1234));
        Assert.Equal(("COMBAT_TARGET", "SUBJ"), Eval(CtdaRunOn.CombatTarget));
        Assert.Equal(("LINKED_REF", (string?)null), Eval(CtdaRunOn.LinkedReference, dataId: 0xAA));
        Assert.Equal(("ALIAS_REF", (string?)null), Eval(CtdaRunOn.QuestAlias, dataId: 5));
        Assert.Equal(("PACK_REF", (string?)null), Eval(CtdaRunOn.PackageData, dataId: 6));
        Assert.Equal(("EVENT_REF", (string?)null), Eval(CtdaRunOn.EventData, dataId: 7));
        Assert.Equal(("CMD_TARGET", "TARG"), Eval(CtdaRunOn.CommandTarget));
        Assert.Equal(("CAM_REF", "TARG"), Eval(CtdaRunOn.EventCameraRef));
        Assert.Equal(("KILLER_REF", "TARG"), Eval(CtdaRunOn.MyKiller));

        // CommandTarget returns null (never falls back to Player) when no actor is commanded.
        var noCmd = CtdaEvaluator.ResolveSubjectAndTarget(
            new CtdaRule(0, 0, 0, (uint)CtdaRunOn.CommandTarget, 0), 0,
            context with { CommandTargetRef = null });
        Assert.Equal(((string?)null, "TARG"), noCmd);
    }

    [Fact]
    public void StoreLiveStatePackageSubjectsResolvesAllElevenRunOnModes()
    {
        var subjects = StoreLiveState.PackageSubjects(
            actorKey: "NPC",
            alias: id => id == 5 ? "ALIAS_5" : null,
            data: id => id == 6 ? "PACK_6" : null,
            target: "TARGET",
            combatTarget: actor => actor == "NPC" ? "ENEMY" : null,
            linkedRef: (actor, kw) => actor == "NPC" && kw == 4 ? "LINKED_4" : null,
            eventRef: id => id == 7 ? "EVENT_7" : null,
            commandTarget: "CMD_8",
            eventCameraRef: "CAM_9",
            killer: actor => actor == "NPC" ? "KILLER_10" : null);

        var nonPlayer = new FormKey("Test.esm", 0x999);
        Assert.Equal("NPC", subjects(new LiveSubject((uint)ConditionRunOn.Subject, null, 0, 0)));
        Assert.Equal("TARGET", subjects(new LiveSubject((uint)ConditionRunOn.Target, null, 0, 0)));
        Assert.Equal(nonPlayer.ToString(), subjects(new LiveSubject((uint)ConditionRunOn.Reference, nonPlayer, 0x999, 0)));
        Assert.Equal("ENEMY", subjects(new LiveSubject((uint)ConditionRunOn.CombatTarget, null, 0, 0)));
        Assert.Equal("LINKED_4", subjects(new LiveSubject((uint)ConditionRunOn.LinkedReference, null, 0, 4)));
        Assert.Equal("ALIAS_5", subjects(new LiveSubject((uint)ConditionRunOn.QuestAlias, null, 0, 5)));
        Assert.Equal("PACK_6", subjects(new LiveSubject((uint)ConditionRunOn.PackageData, null, 0, 6)));
        Assert.Equal("EVENT_7", subjects(new LiveSubject((uint)ConditionRunOn.EventData, null, 0, 7)));
        Assert.Equal("CMD_8", subjects(new LiveSubject((uint)ConditionRunOn.CommandTarget, null, 0, 0)));
        Assert.Equal("CAM_9", subjects(new LiveSubject((uint)ConditionRunOn.EventCameraRef, null, 0, 0)));
        Assert.Equal("KILLER_10", subjects(new LiveSubject((uint)ConditionRunOn.MyKiller, null, 0, 0)));
    }

    // ---- [1.9] Scene start/pause behavior ----

    [Fact]
    public void SceneRefusesStartAndStopsMidRunWhenParentQuestIsDisabledOrStopping()
    {
        var world = new ParitySceneWorld { QuestEnabled = false };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [new("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 5)], null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);

        Assert.Equal(SceneStartOutcome.Refused, runtime.Start(Scene).Outcome);
        Assert.Equal(SceneStartOutcome.Refused, runtime.StartHosted(Scene).Outcome);
        Assert.False(runtime.IsPlaying(Scene));

        world.QuestEnabled = true;
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        runtime.Tick(0.5);
        Assert.True(runtime.IsPlaying(Scene));

        // Parent quest starts stopping -> active scene ends on tick (SetSceneActive(false)).
        world.QuestEnabled = false;
        runtime.Tick(0.1);
        Assert.False(runtime.IsPlaying(Scene));
    }

    [Fact]
    public void SceneTracksDistinctPauseReasonsPausesAudioAndPackagesAndRestartsNonDialogueActionsOnUnpause()
    {
        var world = new ParitySceneWorld();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [
                new("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0),
                new("Package#1", SceneActionKind.Package, 1, 0, 0, false, "P0", 0),
                new("Timer#2", SceneActionKind.Timer, -1, 0, 0, false, null, 5),
            ], null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        runtime.Tick(1.0); // enters phase 0, begins Dialogue#0, Package#1, Timer#2
        world.Calls.Clear();

        // Pause by Combat AND Dialogue: first pause actually pauses audio + package.
        Assert.True(runtime.Pause(Scene, ScenePauseReason.Combat, true));
        Assert.True(runtime.Pause(Scene, ScenePauseReason.Dialogue, true));
        Assert.Equal(ScenePauseReason.Combat | ScenePauseReason.Dialogue, runtime.PauseReasonsOf(Scene));
        Assert.Contains("pause-speech:A1:Test.esm:True", world.Calls);
        Assert.Contains("pause-pkg:P0:A1:Test.esm#1:True", world.Calls);

        // Clearing only Dialogue must NOT unpause while Combat pause is still held.
        world.Calls.Clear();
        Assert.True(runtime.Pause(Scene, ScenePauseReason.Dialogue, false));
        Assert.True(runtime.IsPaused(Scene));
        Assert.Equal(ScenePauseReason.Combat, runtime.PauseReasonsOf(Scene));
        Assert.Empty(world.Calls);

        // Clearing Combat via auto-unpause in Tick unpauses audio + package AND restarts Package#1 & Timer#2,
        // while NOT restarting Dialogue#0.
        world.ActorsInCombat = false;
        runtime.Tick(2.0);
        Assert.False(runtime.IsPaused(Scene));
        Assert.Equal(ScenePauseReason.None, runtime.PauseReasonsOf(Scene));
        Assert.Contains("pause-speech:A1:Test.esm:False", world.Calls);
        Assert.Contains("pause-pkg:P0:A1:Test.esm#1:False", world.Calls);
        Assert.Contains("end-pkg:P0:A1:Test.esm#1", world.Calls);
        Assert.Contains("begin-pkg:P0:A1:Test.esm#2", world.Calls);
        Assert.DoesNotContain(world.Calls, call => call.StartsWith("speak:", StringComparison.Ordinal));
    }

    [Fact]
    public void FreezeAutoUnpauseWaitsUntilOtherPauseReasonsClear()
    {
        var world = new ParitySceneWorld { TimeFrozen = true };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [
                new("Package#0", SceneActionKind.Package, 1, 0, 0, false, "P0", 0),
                new("Timer#1", SceneActionKind.Timer, -1, 0, 0, false, null, 10),
            ], null, null);
        var runtime = new SceneRuntime(key => key == Scene ? def : null, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);

        runtime.Pause(Scene, ScenePauseReason.Freeze, true);
        runtime.Pause(Scene, ScenePauseReason.ObserveCombat, true);

        // Time unfreezes while ObserveCombat is still active: Freeze must NOT clear yet.
        world.TimeFrozen = false;
        world.ActorsObservingCombat = true;
        runtime.Tick(0.1);
        Assert.True(runtime.IsPaused(Scene));
        Assert.True(runtime.PauseReasonsOf(Scene).HasFlag(ScenePauseReason.Freeze));

        // Once ObserveCombat clears, Freeze clears on next tick and scene resumes + restarts package.
        world.ActorsObservingCombat = false;
        runtime.Tick(0.1); // clears ObserveCombat (still paused by Freeze)
        Assert.True(runtime.IsPaused(Scene));
        Assert.Equal(ScenePauseReason.Freeze, runtime.PauseReasonsOf(Scene));
        runtime.Tick(0.1); // clears Freeze and unpauses
        Assert.False(runtime.IsPaused(Scene));
    }

    [Fact]
    public void PackageOverrideBookHidesPausedInvocationsAndRestoresOnUnpause()
    {
        var book = new PackageOverrideBook<string>();
        var first = book.Begin("A1", "P1", "travel");
        Assert.Equal("travel", book.Of("A1"));
        var revBefore = book.Revision;

        Assert.True(book.SetPaused(first, true));
        Assert.Null(book.Of("A1"));
        Assert.True(book.Revision > revBefore);

        Assert.True(book.SetPaused(first, false));
        Assert.Equal("travel", book.Of("A1"));
    }

    // ---- [1.11] ScriptTimers and Utility.Wait bounds ----

    [Fact]
    public void StartTimerClampsDelayTo33MsMinAnd24HoursMax()
    {
        var gate = TestHosts.Gate((ReferenceTimerNativeAdapters.SystemKey, "PROVEN"));
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function StartTimer(float afInterval, int aiTimerID = 0) native"),
            new ScriptSpec("TimerBounds",
                "Scriptname TimerBounds extends ScriptObject\n" +
                "Function Run()\n" +
                "  StartTimer(-5.0, 1)\n" +
                "  StartTimer(0.01, 2)\n" +
                "  StartTimer(100000.0, 3)\n" +
                "EndFunction\n"));
        var timers = new ScriptTimers();
        new ReferenceTimerNativeAdapters(host, gate, timers).Bind();
        var instance = host.Attach("TimerBounds");
        Assert.True(host.Initialize(instance).Completed);
        Assert.True(host.RunEvent(instance, "Run").Completed);

        // Neither id=1 (-5s) nor id=2 (0.01s) fires before 33ms; both fire at 33ms.
        Assert.Empty(timers.Advance(0.032));
        var dueMin = timers.Advance(0.0011).Select(x => x.Id).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 1, 2 }, dueMin);

        // id=3 (100,000s) is clamped to 86,400s (24h).
        var remaining = Assert.Single(timers.Scheduled).Remaining;
        Assert.InRange(remaining, 86_400.0 - 0.05, 86_400.0);
        Assert.Empty(timers.Advance(86_399.0));
        var dueMax = timers.Advance(1.5);
        Assert.Equal(3, Assert.Single(dueMax).Id);
    }

    [Fact]
    public void UtilityWaitReturnsImmediatelyForNonPositiveAndCapsAt24Hours()
    {
        var gate = TestHosts.Gate((NativeWait.Key, "PROVEN"), ("system.chargen", "PROVEN"));
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null),
            TestHosts.Stub("Utility", null,
                "Function Wait(float afSeconds) global native",
                "Function WaitMenuMode(float afSeconds) global native"),
            TestHosts.Stub("Probe", null, "Function Mark(int n) global native"),
            new ScriptSpec("WaitBounds",
                "Scriptname WaitBounds extends ScriptObject\n" +
                "Function Instant()\n" +
                "  Utility.Wait(0.0)\n" +
                "  Utility.Wait(-2.0)\n" +
                "  Probe.Mark(1)\n" +
                "EndFunction\n" +
                "Function LongWait()\n" +
                "  Utility.Wait(200000.0)\n" +
                "  Probe.Mark(2)\n" +
                "EndFunction\n"));
        var marks = new List<long>();
        host.RegisterNative(new NativeId("Probe", "Mark"), args => { marks.Add(args[0].Integer); return PapyrusValue.None; });
        var chargen = new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => true, Log = _ => { } });
        chargen.Bind();
        var instance = host.Attach("WaitBounds");
        Assert.True(host.Initialize(instance).Completed);

        // Non-positive Utility.Wait returns immediately without suspending.
        var instant = host.RunEvent(instance, "Instant");
        Assert.True(instant.Completed);
        Assert.Equal(new long[] { 1 }, marks);

        // Positive wait > 86,400s caps at 86,400s.
        var suspended = host.RunEvent(instance, "LongWait");
        Assert.Equal(VmStopReason.Waiting, suspended.Reason);
        Assert.Equal(0, chargen.Tick(86_399.0));
        Assert.Equal(1, chargen.Tick(2.0));
        for (var step = 0; step < 5; step++) host.RunStep(512);
        Assert.Equal(new long[] { 1, 2 }, marks);

        // Adopted ScriptHostLatentNativeAdapters.Wait & WaitMenuMode also return immediately for <= 0 and cap at 86,400s.
        var recordedWaitSeconds = new List<double>();
        var waitState = new RecordingWaitState(recordedWaitSeconds);
        ScriptHostLatentNativeAdapters.Wait(waitState, [EngineValue.FromFloat(0.0)]);
        ScriptHostLatentNativeAdapters.Wait(waitState, [EngineValue.FromFloat(-3.5)]);
        ScriptHostLatentNativeAdapters.WaitMenuMode(waitState, [EngineValue.FromFloat(0.0)]);
        Assert.Empty(recordedWaitSeconds);

        Assert.Throws<NativeWait>(() => ScriptHostLatentNativeAdapters.Wait(waitState, [EngineValue.FromFloat(250_000.0)]));
        Assert.Equal(new[] { 86_400.0 }, recordedWaitSeconds);
    }

    private sealed class RecordingWaitState(List<double> recorded) : IScriptHostStateService
    {
        public long BeginUtilityWait(double seconds)
        {
            recorded.Add(seconds);
            return recorded.Count;
        }
    }

    // ---- [1.10] Multi-level InfoGroup nesting recursion ----

    [Fact]
    public void SelectLineRecursesThroughArbitrarilyNestedInfoGroups()
    {
        static FormKey K(uint id) => new("Fallout4.esm", id);
        static DialogueInfoData NestedLine(uint id, ushort leafFlags, params InfoGroupLevel[] chain)
        {
            var parent = chain.Length > 0 ? chain[^1].Key : (FormKey?)null;
            var info = new DialogueInfo(leafFlags, null, null, null, null, null, parent, null, null,
                new DialogueText(Radicle.Interop.Native.NameKind.Absent, null, 0), [], []);
            return new DialogueInfoData(K(id), info, [], null, [], GroupFlags: chain.Length > 0 ? chain[^1].Flags : null, GroupChain: chain);
        }

        var rootRandom = new InfoGroupLevel(K(100), DialogueRules.InfoRandom);
        var midA = new InfoGroupLevel(K(200), DialogueRules.InfoRandom);
        var midB = new InfoGroupLevel(K(201), DialogueRules.InfoRandom);
        var lines = new[]
        {
            NestedLine(1, DialogueRules.InfoRandom, rootRandom, midA),
            NestedLine(2, DialogueRules.InfoRandom, rootRandom, midA),
            NestedLine(3, DialogueRules.InfoRandom, rootRandom, midB),
            NestedLine(4, DialogueRules.InfoRandom, rootRandom, midB),
        };

        // Depth 0 picks rootRandom (only candidate).
        // Depth 1 rolls between midA (0) and midB (1) -> pick 1 (midB).
        // Depth 2 rolls between leaf 3 (0) and leaf 4 (1) -> pick 1 (leaf 4).
        var rolls = new Queue<int>([1, 1]);
        var picked = DialogueRules.SelectLine(lines, _ => true, count => Math.Min(rolls.Dequeue(), count - 1));
        Assert.Equal(4u, picked!.Key.LocalId);

        // Verify SaidLines tracks holds inside nested non-repeating groups and marks ancestor GroupMarksSaid.
        var said = new SaidLines();
        var rootMarks = new InfoGroupLevel(K(300), DialogueRules.GroupMarksSaid);
        var innerNoRepeat = new InfoGroupLevel(K(301), 0);
        var pair = new[] { NestedLine(10, 0, rootMarks, innerNoRepeat), NestedLine(11, 0, rootMarks, innerNoRepeat) };

        var first = DialogueRules.SelectLine(pair, _ => true, _ => 0, groups: said);
        Assert.Equal(10u, first!.Key.LocalId);
        said.Speak(first, 1.0);
        Assert.True(said.Said(K(300))); // ancestor group with GroupMarksSaid marked!

        var second = DialogueRules.SelectLine(pair, _ => true, _ => 0, groups: said);
        Assert.Equal(11u, second!.Key.LocalId); // leaf 10 held back inside nested group!
    }

    [Fact]
    public void DialogueConditionValuesResolvesSwapAndExtendedRunOnModesThroughLivePass()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ctda-dialogue-parity-");
        try
        {
            var path = System.IO.Path.Combine(dir.FullName, "CtdaParity.esp");
            using (var file = PluginFile.Create("CtdaParity.esp"))
            {
                file.SetNextFormId(0x800);
                file.CreateRawRecord("MISC", 131);
                System.IO.File.WriteAllBytes(path, file.ToBytes());
            }
            using var env = RadicleEnvironment.Load([path]);
            var record = env.Winner(new FormKey("CtdaParity.esp", 0x800))!.Value;
            var getDead = RadicleConditionFunctions.Id("GetDead")!.Value;

            var npcRef = new FormKey("CtdaParity.esp", 0x901);
            var playerRef = new FormKey("Fallout4.esm", 0x14);
            var nonPlayerRef = new FormKey("CtdaParity.esp", 0x902);
            var combatRef = new FormKey("CtdaParity.esp", 0x903);
            var linkedRef = new FormKey("CtdaParity.esp", 0x904);
            var killerRef = new FormKey("CtdaParity.esp", 0x905);
            var camRef = new FormKey("CtdaParity.esp", 0x906);
            var cmdRef = new FormKey("CtdaParity.esp", 0x907);

            var deadActor = (FormKey r) => new ActorFacts(null, null, null, null, 10, Dead: true, Ref: r, Sex: 1);
            var aliveActor = (FormKey r) => new ActorFacts(null, null, null, null, 10, Dead: false, Ref: r, Sex: 1);

            var source = new DialogueSource(
                Npc: aliveActor(npcRef),
                HourOfDay: 12.0,
                Player: () => deadActor(playerRef),
                PlayerRef: playerRef,
                Global: _ => null,
                NpcRef: npcRef,
                RefLookup: r => r == nonPlayerRef ? deadActor(nonPlayerRef) : null,
                CombatTarget: r => r == npcRef ? deadActor(combatRef) : null,
                LinkedRef: (r, _) => r == npcRef ? deadActor(linkedRef) : null,
                EventCameraRef: deadActor(camRef),
                Killer: r => r == npcRef ? deadActor(killerRef) : null);

            InfoCondition MakeCond(byte flags, ConditionRunOn runOn, FormKey? reference = null, ushort? fn = null, int param1 = 0)
            {
                var rawRef = reference?.LocalId ?? 0u;
                var func = fn ?? getDead;
                var rule = new ConditionRule(flags, BitConverter.SingleToUInt32Bits(1f), func, (uint)runOn, rawRef);
                var row = new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(1f), func, 0, param1, 0, (uint)runOn, rawRef, 0, null, null);
                return new InfoCondition(rule, null, null, Source: record, Row: row, Reference: reference);
            }

            var recEnv = RecordEnvironmentAdapter.Of(env);

            // SwapSubjectAndTarget (0x10): Subject is alive NPC, Target is dead Player -> swapped checks Player (Dead=true) == 1 -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(CtdaEvaluator.FlagSwapSubjectAndTarget, ConditionRunOn.Subject)], false, source).Eligible);

            // UseAliases (0x02) on non-reference function (GetIsSex, param1=1): must NOT overwrite non-ref param1 via alias lookup!
            var getIsSex = RadicleConditionFunctions.Id("GetIsSex")!.Value;
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(CtdaEvaluator.FlagUseAliases, ConditionRunOn.Subject, fn: getIsSex, param1: 1)], false, source).Eligible);

            // Non-player Reference (RunOn=2): dead nonPlayerRef -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.Reference, nonPlayerRef)], false, source).Eligible);

            // CombatTarget (RunOn=3): dead combatRef -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.CombatTarget)], false, source).Eligible);

            // LinkedReference (RunOn=4): dead linkedRef -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.LinkedReference)], false, source).Eligible);

            // CommandTarget (RunOn=8): null when no actor is commanded (must NOT fall back to dead Player) -> NOT eligible;
            // when CommandTarget is set to dead cmdRef -> Eligible!
            Assert.False(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.CommandTarget)], false, source).Eligible);
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.CommandTarget)], false, source with { CommandTarget = deadActor(cmdRef) }).Eligible);

            // EventCameraRef (RunOn=9): dead camRef -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.EventCameraRef)], false, source).Eligible);

            // MyKiller (RunOn=10): dead killerRef -> Eligible!
            Assert.True(DialogueConditionValues.Verdict(recEnv, new LiveStateStore(),
                [MakeCond(0, ConditionRunOn.MyKiller)], false, source).Eligible);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void QuestConditionsEvaluatesContextFlagsWhenSuppliedAndUnknownWhenMissing()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ctda-quest-parity-");
        try
        {
            var path = System.IO.Path.Combine(dir.FullName, "QuestParity.esp");
            using (var file = PluginFile.Create("QuestParity.esp"))
            {
                file.SetNextFormId(0x800);
                file.CreateRawRecord("MISC", 131);
                System.IO.File.WriteAllBytes(path, file.ToBytes());
            }
            using var env = RadicleEnvironment.Load([path]);
            var record = env.Winner(new FormKey("QuestParity.esp", 0x800))!.Value;
            var recEnv = RecordEnvironmentAdapter.Of(env);

            var questKey = new FormKey("QuestParity.esp", 0x100);
            var npcKey = new FormKey("QuestParity.esp", 0x901);
            var targetKey = new FormKey("QuestParity.esp", 0x902);
            var aliasActorKey = new FormKey("QuestParity.esp", 0x903);
            var aliasBaseKey = new FormKey("QuestParity.esp", 0x904);
            var pkgActorKey = new FormKey("QuestParity.esp", 0x905);
            var pkgBaseKey = new FormKey("QuestParity.esp", 0x906);
            var globalKey = new FormKey("QuestParity.esp", 0x907);

            var store = new LiveStateStore();
            store.PutActor(npcKey.ToString(), new ActorFacts(null, null, null, null, 5, Dead: false, Ref: npcKey, Sex: 0));
            store.PutActor(targetKey.ToString(), new ActorFacts(null, null, null, null, 5, Dead: true, Ref: targetKey, Sex: 1));
            store.PutActor(aliasActorKey.ToString(), new ActorFacts(aliasBaseKey, null, null, null, 5, Dead: false, Ref: aliasActorKey, Sex: 1));
            store.PutActor(pkgActorKey.ToString(), new ActorFacts(pkgBaseKey, null, null, null, 5, Dead: false, Ref: pkgActorKey, Sex: 1));
            store.PrimeGlobals([globalKey], g => g == globalKey ? 42.0 : null);
            store.PackageDataRefOf = (actor, _, uid) => actor == npcKey.ToString() && uid == 3 ? pkgActorKey.ToString() : null;
            store.PackageDataValueOf = (actor, uid) => actor == npcKey.ToString() && uid == 7
                ? new CtdaPackageValue(CtdaPackageValueKind.Int, 1, 0f, false)
                : null;

            var getDead = RadicleConditionFunctions.Id("GetDead")!.Value;
            var getIsSex = RadicleConditionFunctions.Id("GetIsSex")!.Value;
            var getIsId = RadicleConditionFunctions.Id("GetIsID")!.Value;
            var getGlobal = RadicleConditionFunctions.Id("GetGlobalValue")!.Value;

            QuestStoredCondition Row(byte flags, ushort fn, float expected, uint param1 = 0) =>
                new(flags, BitConverter.SingleToUInt32Bits(expected), fn, 0, unchecked((int)param1), 0, 0, 0, 0, null, null);

            // Missing context still yields Unevaluable.
            Assert.Equal(RuleVerdict.Unevaluable, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagSwapSubjectAndTarget, getDead, 1f)],
                new QuestConditionContext(store, g => store.GlobalValue(g))));
            Assert.Equal(RuleVerdict.Unevaluable, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagUseAliases, getIsId, 1f, 2)],
                new QuestConditionContext(store, g => store.GlobalValue(g), Actor: npcKey.ToString())));

            // SwapSubjectAndTarget (0x10): alive npc swapped with dead target -> True.
            Assert.Equal(RuleVerdict.True, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagSwapSubjectAndTarget, getDead, 1f)],
                new QuestConditionContext(store, g => store.GlobalValue(g), Actor: npcKey.ToString(), Target: targetKey.ToString())));

            // UseAliases (0x02) on ref-param GetIsID(alias=2) -> resolves aliasActorKey/aliasBaseKey -> True.
            Assert.Equal(RuleVerdict.True, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagUseAliases, getIsId, 1f, 2)],
                new QuestConditionContext(store, g => store.GlobalValue(g), Alias: id => id == 2 ? aliasActorKey.ToString() : null, Actor: aliasActorKey.ToString())));

            // UsePackageData (0x08) on scalar param (GetIsSex, uid=7 -> 1) -> True on female targetKey; override returns 0 -> True on male npcKey.
            store.PackageDataValueOf = (actor, uid) => actor == targetKey.ToString() && uid == 7
                ? new CtdaPackageValue(CtdaPackageValueKind.Int, 1, 0f, false)
                : null;
            Assert.Equal(RuleVerdict.True, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagUsePackageData, getIsSex, 1f, 7)],
                new QuestConditionContext(store, g => store.GlobalValue(g), Actor: targetKey.ToString())));
            Assert.Equal(RuleVerdict.True, QuestConditions.Verdict(recEnv, record, questKey,
                [Row(CtdaEvaluator.FlagUsePackageData, getIsSex, 1f, 7)],
                new QuestConditionContext(store, g => store.GlobalValue(g), Actor: npcKey.ToString(),
                    PackageDataValue: uid => uid == 7 ? new CtdaPackageValue(CtdaPackageValueKind.Int, 0, 0f, false) : null)));

            // UseAliases (0x02) on GetGlobalValue must NOT wipe non-ref global FormKey parameter.
            var globalRow = new RadicleCondition(CtdaEvaluator.FlagUseAliases, BitConverter.SingleToUInt32Bits(42f), getGlobal, 0, 0, 0, 0, 0, 0, null, null);
            var globalInput = ConditionFunctionProvider.Input(
                globalRow,
                globalKey,
                null,
                new CtdaContext(SubjectRef: npcKey.ToString(), ScopeQuest: questKey.ToString(), ResolveAlias: (_, _) => null),
                key => store.Actor(key) is { } a ? new ActorConditionFacts(a, store, questKey) : null,
                g => store.GlobalValue(g),
                store.CurrentQuests);
            Assert.True(globalInput.Known);
            Assert.Equal(42.0, globalInput.Value);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void SceneRuntimeSyncsLivePauseReasonsForFreezeDialogueCombatAndObserveCombat()
    {
        var world = new ParitySceneWorld
        {
            TimeFrozen = false,
            ActorInDialogue = false,
            ActorsInCombat = false,
            ActorsObservingCombat = false,
        };
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [new("Dialogue#0", SceneActionKind.Dialogue, 1, 0, 0, false, "T0", 0)], null, null);
        var runtime = new SceneRuntime(k => k == Scene ? def : null, world);
        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        runtime.Tick(0.1);

        world.ActorInDialogue = true;
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.Dialogue, runtime.PauseReasonsOf(Scene));

        world.ActorsInCombat = true;
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.Dialogue | ScenePauseReason.Combat, runtime.PauseReasonsOf(Scene));

        world.ActorsObservingCombat = true;
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.Dialogue | ScenePauseReason.Combat | ScenePauseReason.ObserveCombat, runtime.PauseReasonsOf(Scene));

        world.TimeFrozen = true;
        runtime.Tick(0.1);
        Assert.True((runtime.PauseReasonsOf(Scene) & ScenePauseReason.Freeze) != 0);

        // Freeze does NOT clear while Combat/ObserveCombat/Dialogue remain active.
        world.TimeFrozen = false;
        runtime.Tick(0.1);
        Assert.True((runtime.PauseReasonsOf(Scene) & ScenePauseReason.Freeze) != 0);

        world.ActorsInCombat = false;
        runtime.Tick(0.1);
        Assert.False((runtime.PauseReasonsOf(Scene) & ScenePauseReason.Combat) != 0);

        world.ActorsObservingCombat = false;
        runtime.Tick(0.1);
        Assert.False((runtime.PauseReasonsOf(Scene) & ScenePauseReason.ObserveCombat) != 0);

        world.ActorInDialogue = false;
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.Freeze, runtime.PauseReasonsOf(Scene));
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.None, runtime.PauseReasonsOf(Scene));
        Assert.False(runtime.IsPaused(Scene));
    }

    [Fact]
    public void SwapOnReferenceRowPreservesTargetFactsWithoutOverwriting()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ctda-swap-ref-");
        try
        {
            var path = System.IO.Path.Combine(dir.FullName, "SwapRef.esp");
            using (var file = PluginFile.Create("SwapRef.esp"))
            {
                file.SetNextFormId(0x800);
                file.CreateRawRecord("MISC", 131);
                System.IO.File.WriteAllBytes(path, file.ToBytes());
            }
            using var env = RadicleEnvironment.Load([path]);
            var record = env.Winner(new FormKey("SwapRef.esp", 0x800))!.Value;
            var recEnv = RecordEnvironmentAdapter.Of(env);
            var getDead = RadicleConditionFunctions.Id("GetDead")!.Value;

            var npcRef = new FormKey("SwapRef.esp", 0x901);
            var refC = new FormKey("SwapRef.esp", 0x902);
            var targetD = new FormKey("SwapRef.esp", 0x903);
            var deadC = new ActorFacts(null, null, null, null, 10, Dead: true, Ref: refC);
            var livingD = new ActorFacts(null, null, null, null, 10, Dead: false, Ref: targetD);
            var npc = new ActorFacts(null, null, null, null, 10, Dead: false, Ref: npcRef);

            var source = new DialogueSource(
                Npc: npc,
                HourOfDay: 12.0,
                Player: () => npc,
                PlayerRef: new FormKey("Fallout4.esm", 0x14),
                Global: _ => null,
                NpcRef: npcRef,
                Target: livingD,
                RefLookup: r => r == refC ? deadC : null);

            var store = new LiveStateStore();
            var cond = new InfoCondition(
                new ConditionRule(CtdaEvaluator.FlagSwapSubjectAndTarget, BitConverter.SingleToUInt32Bits(1f), getDead, (uint)ConditionRunOn.Reference, refC.LocalId),
                null,
                null,
                Source: record,
                Row: new RadicleCondition(CtdaEvaluator.FlagSwapSubjectAndTarget, BitConverter.SingleToUInt32Bits(1f), getDead, 0, 0, 0, (uint)ConditionRunOn.Reference, refC.LocalId, 0, null, null),
                Reference: refC);

            // Swapped Reference row must check living target D (Dead == false), so GetDead == 1 is NOT eligible.
            Assert.False(DialogueConditionValues.Verdict(recEnv, store, [cond], false, source).Eligible);
            Assert.Equal(false, store.Actor("ref:" + targetD)?.Dead);
            Assert.Equal(true, store.Actor("ref:" + refC)?.Dead);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void RestoringTimersPreservesShortRemainingDurationsWithoutClamping()
    {
        using var host = (RadicleScriptHost)TestHosts.Create(HostKind.Radicle, TestHosts.Gate(),
            TestHosts.Stub("ScriptObject", null),
            new ScriptSpec("TimerRestoreProbe", "Scriptname TimerRestoreProbe extends ScriptObject\n"));
        var instance = host.Attach("TimerRestoreProbe");

        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        Assert.True(gameTimers.Start(instance, 1.0, 1));
        Assert.Empty(gameTimers.Advance(63.0 / 64.0));
        var savedGame = Assert.Single(gameTimers.Scheduled);
        Assert.Equal(1.0 / 64.0, savedGame.Remaining, 9);

        var restoredGame = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        Assert.True(restoredGame.Restore(instance, savedGame.Remaining, savedGame.Id));
        Assert.Equal(1.0 / 64.0, Assert.Single(restoredGame.Scheduled).Remaining, 9);
        Assert.Single(restoredGame.Advance(1.0 / 64.0 + 1e-6));

        var realTimers = new ScriptTimers(ScriptTimers.HandlerName);
        Assert.True(realTimers.Restore(instance, 0.005, 2));
        Assert.Equal(0.005, Assert.Single(realTimers.Scheduled).Remaining, 9);
        Assert.Single(realTimers.Advance(0.006));
        Assert.False(realTimers.Restore(instance, -0.1, 3));
    }

    [Fact]
    public void PackageDataUnresolvedScalarReturnsUnknownWhileUnusedSlotStillEvaluates()
    {
        var getIsSex = RadicleConditionFunctions.Id("GetIsSex")!.Value;
        var getDead = RadicleConditionFunctions.Id("GetDead")!.Value;
        var context = new CtdaContext(
            SubjectRef: "SUBJ",
            ResolvePackageDataValue: _ => null);
        var facts = new Dictionary<string, IConditionFacts>(StringComparer.Ordinal)
        {
            ["SUBJ"] = new StubActorFacts { Sex = 1, IsDead = true },
        };

        var sexRow = new RadicleCondition(CtdaEvaluator.FlagUsePackageData, BitConverter.SingleToUInt32Bits(1f), getIsSex, 0, 1, 0, 0, 0, 0, null, null);
        Assert.False(ConditionFunctionProvider.Input(sexRow, null, null, context, k => facts.GetValueOrDefault(k)).Known);

        var deadRow = new RadicleCondition(CtdaEvaluator.FlagUsePackageData, BitConverter.SingleToUInt32Bits(1f), getDead, 0, 1, 0, 0, 0, 0, null, null);
        var deadInput = ConditionFunctionProvider.Input(deadRow, null, null, context, k => facts.GetValueOrDefault(k));
        Assert.True(deadInput.Known);
        Assert.Equal(1.0, deadInput.Value);
    }

    [Fact]
    public void QuestConditionsAllowsUseAliasesOnNonReferenceFunctionWithoutAliasCallback()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ctda-quest-alias-nonref-");
        try
        {
            var path = System.IO.Path.Combine(dir.FullName, "AliasNonRef.esp");
            using (var file = PluginFile.Create("AliasNonRef.esp"))
            {
                file.SetNextFormId(0x800);
                file.CreateRawRecord("MISC", 131);
                System.IO.File.WriteAllBytes(path, file.ToBytes());
            }
            using var env = RadicleEnvironment.Load([path]);
            var record = env.Winner(new FormKey("AliasNonRef.esp", 0x800))!.Value;
            var recEnv = RecordEnvironmentAdapter.Of(env);
            var questKey = new FormKey("AliasNonRef.esp", 0x100);
            var npcKey = new FormKey("AliasNonRef.esp", 0x901);
            var getIsSex = RadicleConditionFunctions.Id("GetIsSex")!.Value;

            var store = new LiveStateStore();
            store.PutActor(npcKey.ToString(), new ActorFacts(null, null, null, null, 5, Dead: false, Ref: npcKey, Sex: 1));
            var cond = new QuestStoredCondition(CtdaEvaluator.FlagUseAliases, BitConverter.SingleToUInt32Bits(1f), getIsSex, 0, 1, 0, 0, 0, 0, null, null);

            Assert.Equal(RuleVerdict.True, QuestConditions.Verdict(recEnv, record, questKey, [cond],
                new QuestConditionContext(store, _ => null, Actor: npcKey.ToString())));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void StartFromLineRefusedByParentQuestDoesNotInterruptRunningScene()
    {
        const string OtherScene = "03467F:Test.esm";
        const string OtherQuest = "027412:Test.esm";
        var questEnabled = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            [Quest] = true,
            [OtherQuest] = false,
        };
        var world = new QuestMapSceneWorld(questEnabled);
        var runningDef = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [new("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 10)], null, null);
        var blockedDef = new SceneDef(OtherScene, OtherQuest, [new(0, "p0", null, null)],
            [new("Timer#0", SceneActionKind.Timer, 1, 0, 0, false, null, 10)], null, null);
        var runtime = new SceneRuntime(k => k == Scene ? runningDef : k == OtherScene ? blockedDef : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(Scene).Outcome);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPlaying(Scene));

        runtime.LineStartsScene(OtherScene, null);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPlaying(Scene));
        Assert.False(runtime.IsPlaying(OtherScene));
    }

    private sealed class QuestMapSceneWorld(Dictionary<string, bool> enabled) : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => $"A{alias}:Test.esm";
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 10.0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "", 1);
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
        public bool? IsQuestEnabledForScene(string quest) => enabled.TryGetValue(quest, out var on) ? on : null;
    }

    [Fact]
    public void ClearingDialogueLastStillRestartsIncompleteNonDialogueActions()
    {
        var world = new ParitySceneWorld();
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [
                new("Package#0", SceneActionKind.Package, 1, 0, 0, false, "P0", 0),
                new("Timer#1", SceneActionKind.Timer, -1, 0, 0, false, null, 5),
            ], null, null);
        var runtime = new SceneRuntime(k => k == Scene ? def : null, world);
        runtime.Start(Scene);
        runtime.Tick(0.1);
        world.Calls.Clear();

        runtime.Pause(Scene, ScenePauseReason.Combat, true);
        runtime.Pause(Scene, ScenePauseReason.Dialogue, true);
        runtime.Pause(Scene, ScenePauseReason.Combat, false);
        Assert.True(runtime.IsPaused(Scene));

        world.Calls.Clear();
        runtime.Pause(Scene, ScenePauseReason.Dialogue, false);
        Assert.False(runtime.IsPaused(Scene));
        Assert.Contains("end-pkg:P0:A1:Test.esm#1", world.Calls);
        Assert.Contains("begin-pkg:P0:A1:Test.esm#2", world.Calls);
    }

    [Fact]
    public void HostedSceneIgnoresOwningDialogueButPausesForOtherDialogue()
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var world = new ActorDialogueSceneWorld(active);
        var def = new SceneDef(Scene, Quest, [new(0, "p0", null, null)],
            [
                new("Package#0", SceneActionKind.Package, 1, 0, 0, false, "P0", 0),
                new("Package#1", SceneActionKind.Package, 2, 0, 0, false, "P1", 0),
            ], null, null, HostRefusal: "dialogue-hosted");
        var runtime = new SceneRuntime(k => k == Scene ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene, "A1:Test.esm").Outcome);
        runtime.HostPhase(Scene, 0);
        active.Add("A1:Test.esm");
        runtime.Tick(0.1);
        Assert.False(runtime.IsPaused(Scene));
        Assert.True(runtime.IsHostDialogue(Scene, "A1:Test.esm"));
        Assert.False(runtime.IsHostDialogue(Scene, "A2:Test.esm"));

        active.Clear();
        active.Add("A2:Test.esm");
        runtime.Tick(0.1);
        Assert.True(runtime.IsPaused(Scene));
        Assert.Equal(ScenePauseReason.Dialogue, runtime.PauseReasonsOf(Scene));

        active.Clear();
        active.Add("A1:Test.esm");
        runtime.Tick(0.1);
        Assert.False(runtime.IsPaused(Scene));
    }

    private sealed class ActorDialogueSceneWorld(HashSet<string> inDialogue) : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => $"A{alias}:Test.esm";
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 10.0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "", 1);
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
        public bool? IsQuestEnabledForScene(string quest) => true;
        public bool? IsSceneActorInPlayerDialogue(string scene, IReadOnlyList<string> actors) =>
            actors.Any(actor => inDialogue.Contains(actor));
    }

    [Fact]
    public void PauseSyncUsesAllSceneActorsIncludingLaterPhasesWhileKeepingHostExemption()
    {
        var inDialogue = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inCombat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var observingCombat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var world = new MultiReasonSceneWorld(inDialogue, inCombat, observingCombat);
        var def = new SceneDef(
            Scene,
            Quest,
            [new(0, "p0", null, null), new(1, "p1", null, null)],
            [
                new("Package#0", SceneActionKind.Package, 1, 0, 0, false, "P0", 0),
                new("Package#1", SceneActionKind.Package, 2, 1, 1, false, "P1", 0),
            ],
            null,
            null,
            HostRefusal: "dialogue-hosted");
        var runtime = new SceneRuntime(k => k == Scene ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.StartHosted(Scene, "A1:Test.esm").Outcome);
        runtime.HostPhase(Scene, 0);
        runtime.Tick(0.1); // phase 0 active: run.Actions contains only A1, while A2 is only in phase 1
        Assert.False(runtime.IsPaused(Scene));

        // Owning host dialogue (A1) still stays exempt.
        inDialogue.Add("A1:Test.esm");
        runtime.Tick(0.1);
        Assert.False(runtime.IsPaused(Scene));

        // Dialogue with later-phase actor (A2) pauses and stays paused across ticks.
        inDialogue.Clear();
        inDialogue.Add("A2:Test.esm");
        runtime.Pause(Scene, ScenePauseReason.Dialogue, true);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPaused(Scene));
        Assert.Equal(ScenePauseReason.Dialogue, runtime.PauseReasonsOf(Scene));

        inDialogue.Clear();
        runtime.Tick(0.1);
        Assert.False(runtime.IsPaused(Scene));

        // Combat and ObserveCombat for later-phase actor (A2) stay paused across ticks until cleared.
        inCombat.Add("A2:Test.esm");
        runtime.Pause(Scene, ScenePauseReason.Combat, true);
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.Combat, runtime.PauseReasonsOf(Scene));

        inCombat.Clear();
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.None, runtime.PauseReasonsOf(Scene));

        observingCombat.Add("A2:Test.esm");
        runtime.Pause(Scene, ScenePauseReason.ObserveCombat, true);
        runtime.Tick(0.1);
        Assert.Equal(ScenePauseReason.ObserveCombat, runtime.PauseReasonsOf(Scene));

        observingCombat.Clear();
        runtime.Tick(0.1);
        Assert.False(runtime.IsPaused(Scene));
    }

    private sealed class MultiReasonSceneWorld(
        HashSet<string> inDialogue,
        HashSet<string> inCombat,
        HashSet<string> observingCombat) : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => $"A{alias}:Test.esm";
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 10.0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "", 1);
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
        public bool? IsQuestEnabledForScene(string quest) => true;
        public bool? IsSceneActorInPlayerDialogue(string scene, IReadOnlyList<string> actors) =>
            actors.Any(actor => inDialogue.Contains(actor));
        public bool? AreSceneActorsInCombat(string scene, IReadOnlyList<string> actors) =>
            actors.Any(actor => inCombat.Contains(actor));
        public bool? AreSceneActorsObservingCombat(string scene, IReadOnlyList<string> actors) =>
            actors.Any(actor => observingCombat.Contains(actor));
    }

    [Fact]
    public void RadioTimelinePausesSingleStationAndPreservesOffsetWhileOthersAdvance()
    {
        var timeline = new OpenCommonwealth.Services.Audio.RadioTimeline<string>();
        timeline.Publish("S1", "scene1", "clip1", 5.0, isVoice: true);
        timeline.Publish("S2", "scene2", "clip2", 5.0, isVoice: true);
        timeline.Advance(1.5);

        Assert.True(timeline.SetPaused("S1", "scene1", true));
        timeline.Advance(10.0);

        var s1Paused = timeline.Current("S1");
        Assert.NotNull(s1Paused);
        Assert.True(s1Paused!.Paused);
        Assert.Equal(1.5, s1Paused.Offset, 9);
        Assert.Null(timeline.Current("S2"));

        Assert.True(timeline.SetPaused("S1", "scene1", false));
        var s1Resumed = timeline.Current("S1");
        Assert.NotNull(s1Resumed);
        Assert.False(s1Resumed!.Paused);
        Assert.Equal(1.5, s1Resumed.Offset, 9);

        timeline.Advance(2.0);
        Assert.Equal(3.5, timeline.Current("S1")!.Offset, 9);
        timeline.Advance(1.6);
        Assert.Null(timeline.Current("S1"));
    }
}
