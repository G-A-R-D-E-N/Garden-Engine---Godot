using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestSceneDialogueParityTests
{
    private const string QuestKey = "000900:Test.esm";
    private const string SceneKey = "000901:Test.esm";

    private static QuestStateMachine NewMachine(QuestStageRules rules)
    {
        var machine = new QuestStateMachine(TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY")));
        machine.StageRules = _ => rules;
        return machine;
    }

    [Fact]
    public void SetStageGuardsStoppedQuestStageExistenceMonotonicStageAndKeepInstance()
    {
        var rules = new QuestStageRules(
            new HashSet<int> { 10, 20, 30 },
            RepeatableStages: false,
            KeepInstanceStages: new HashSet<int> { 20 });
        var machine = NewMachine(rules);
        Assert.True(machine.Apply(QuestKey, QuestNative.Start));
        Assert.False(machine.Apply(QuestKey, QuestNative.SetStage, 999));

        Assert.True(machine.Apply(QuestKey, QuestNative.SetStage, 20));
        Assert.Equal(20, machine.StageOf(QuestKey));
        Assert.True(machine.IsKeepingInstance(QuestKey));

        Assert.True(machine.Apply(QuestKey, QuestNative.SetStage, 10));
        Assert.Equal(20, machine.StageOf(QuestKey));
        Assert.True(machine.StageDone(QuestKey, 10));

        Assert.True(machine.Apply(QuestKey, QuestNative.Stop));
        Assert.False(machine.Apply(QuestKey, QuestNative.SetStage, 30));
        Assert.False(machine.StageDone(QuestKey, 30));
    }

    [Fact]
    public void CompleteQuestKeepsIsRunningTrueAndResetClearsSaidOnceInfos()
    {
        var rules = new QuestStageRules(new HashSet<int> { 10 }, RepeatableStages: false);
        var machine = NewMachine(rules);
        var cleared = new List<string>();
        machine.ClearSaidOnceInfos = cleared.Add;

        var questForm = new FormKey("Test.esm", 0x900);
        var infoForm = new FormKey("Test.esm", 0x910);
        SaidLines.Current.Mark(infoForm, 1.0, questForm);
        machine.ClearSaidOnceInfos += quest =>
        {
            if (RadicleSceneSource.TryParseKey(quest, out var form)) SaidLines.Current.ForgetQuest(form);
        };

        Assert.True(machine.Apply(QuestKey, QuestNative.Start));
        Assert.True(machine.Apply(QuestKey, QuestNative.CompleteQuest));
        Assert.Equal(QuestState.Running, machine.StateOf(QuestKey));
        Assert.True(machine.IsCompleted(QuestKey));
        Assert.Contains(QuestKey, machine.RunningQuests());

        Assert.True(machine.Apply(QuestKey, QuestNative.Reset));
        Assert.Contains(QuestKey, cleared);
        Assert.False(SaidLines.Current.Said(infoForm));
    }

    [Fact]
    public void RepeatableStagesRequeueAndRunFragmentsMultipleTimes()
    {
        var rules = new QuestStageRules(new HashSet<int> { 10 }, RepeatableStages: true);
        var machine = NewMachine(rules);
        machine.BindFragments(QuestKey, new[] { new QuestStartupFragment(10, 0, "QF_Repeat", "Fragment_Stage_0010_Item_00") });
        Assert.True(machine.Apply(QuestKey, QuestNative.Start));

        Assert.True(machine.Apply(QuestKey, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(QuestKey, QuestNative.SetStage, 10));

        var queued = machine.TakeQueuedFragments(QuestKey);
        Assert.Equal(2, queued.Count);
    }

    private sealed class ActionProbeWorld : ISceneWorld
    {
        public List<string> Calls { get; } = new();
        public string? Actor { get; set; } = "000100:Test.esm";

        public string? ResolveActor(string quest, int alias) => Actor;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1.0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor)
        {
            Calls.Add($"package {package}");
            return new(true, "");
        }
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
    }

    [Fact]
    public void UnknownActionKindDoesNotRouteToBeginPackageAndPlayerDialogueDoesNotAutoComplete()
    {
        var world = new ActionProbeWorld();
        var unknownAction = new SceneActionDef("Unknown#1", (SceneActionKind)99, 1, 0, 0, false, "000500:Test.esm", 0);
        var playerDialogue = new SceneActionDef("PlayerDialogue#2", SceneActionKind.PlayerDialogue, 1, 0, 0, false, null, 0);
        var def = new SceneDef(SceneKey, QuestKey, [new(0, "p0", null, null)], [unknownAction, playerDialogue], null, null);
        var runtime = new SceneRuntime(k => k == SceneKey ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(SceneKey).Outcome);
        runtime.Tick(1.0);
        runtime.Tick(5.0);

        Assert.DoesNotContain(world.Calls, call => call.StartsWith("package ", StringComparison.Ordinal));
        Assert.Contains(runtime.Trace, e => e.Kind == "action-unsupported");
        Assert.True(runtime.IsPlaying(SceneKey));
    }

    private sealed class LiveDialogueProbe : IDialogueConditionState
    {
        public string? ActiveNpc { get; set; }
        public bool Talking { get; set; }
        public double TargetDistance { get; set; } = 120.0;

        public bool IsTalking(string actorKey) => Talking && string.Equals(actorKey, ActiveNpc, StringComparison.OrdinalIgnoreCase);
        public bool IsInDialogueWithPlayer(string actorKey) => ActiveNpc is not null && string.Equals(actorKey, ActiveNpc, StringComparison.OrdinalIgnoreCase);
        public bool IsPlayerInConversation(string actorKey) => ActiveNpc is not null;
        public string? DialogueTargetOf(string actorKey) =>
            ActiveNpc is not null && string.Equals(actorKey, ActiveNpc, StringComparison.OrdinalIgnoreCase)
                ? SceneRuntime.PlayerRefKey
                : null;
        public bool IsActorReference(string refKey) => string.Equals(refKey, ActiveNpc, StringComparison.OrdinalIgnoreCase);
        public double? Distance(string fromKey, string toKey) => TargetDistance;
        public bool IsPlayerListening(double radius) => ActiveNpc is not null && (radius <= 0 || TargetDistance <= radius);
    }

    [Fact]
    public void DialogueConditionValuesUsesLiveDialogueStateAndDefaultsFalseWhenIdle()
    {
        var npcBase = new FormKey("Test.esm", 0x10);
        var npcRef = new FormKey("Test.esm", 0x11);
        var playerRef = new FormKey("Fallout4.esm", 0x14);
        var probe = new LiveDialogueProbe();
        var store = new LiveStateStore { Dialogue = probe };
        var source = new DialogueSource(
            new ActorFacts(npcBase, null, null, null, 1, false, Ref: npcRef),
            12.0,
            () => new ActorFacts(null, null, null, null, 1, false, Ref: playerRef),
            playerRef,
            _ => null,
            NpcRef: npcRef);

        static InfoCondition Cond(ushort fn, int rawParam1 = 0) =>
            new(new ConditionRule(0, 0x3F800000, fn, (uint)ConditionRunOn.Subject, 0), null, null, RawParam1: rawParam1);

        var conditions = new List<InfoCondition>
        {
            Cond(ConditionFunctions.IsTalking!.Value),
            Cond(ConditionFunctions.IsInDialogueWithPlayer!.Value),
            Cond(ConditionFunctions.IsPlayerInConversation!.Value),
            Cond(ConditionFunctions.IsMyDialogueTargetPlayer!.Value),
            Cond(ConditionFunctions.IsMyDialogueTargetActor!.Value),
            Cond(ConditionFunctions.GetMyDialogueTargetDistance!.Value),
            Cond(ConditionFunctions.IsPlayerListening!.Value, BitConverter.SingleToInt32Bits(200f)),
        };

        var idleValues = DialogueConditionValues.ValuesFrom((_, _, _) => Array.Empty<ConditionInput>(), store, conditions, false, source);
        Assert.All(idleValues, v => { Assert.True(v.Known); Assert.Equal(0.0, v.Value); });

        probe.ActiveNpc = npcRef.ToString();
        probe.Talking = true;
        probe.TargetDistance = 150.0;

        var activeValues = DialogueConditionValues.ValuesFrom((_, _, _) => Array.Empty<ConditionInput>(), store, conditions, false, source);
        Assert.Equal(1.0, activeValues[0].Value);
        Assert.Equal(1.0, activeValues[1].Value);
        Assert.Equal(1.0, activeValues[2].Value);
        Assert.Equal(1.0, activeValues[3].Value);
        Assert.Equal(1.0, activeValues[4].Value);
        Assert.Equal(150.0, activeValues[5].Value);
        Assert.Equal(1.0, activeValues[6].Value);
    }

    [Fact]
    public void DialogueConditionValuesKeepsUnresolvedSubjectUnknownAndUsesCommandTargetRef()
    {
        var npcBase = new FormKey("Test.esm", 0x10);
        var npcRef = new FormKey("Test.esm", 0x11);
        var targetRef = new FormKey("Test.esm", 0x22);
        var playerRef = new FormKey("Fallout4.esm", 0x14);
        var probe = new LiveDialogueProbe { ActiveNpc = targetRef.ToString(), Talking = true };
        var store = new LiveStateStore { Dialogue = probe };
        var source = new DialogueSource(
            new ActorFacts(npcBase, null, null, null, 1, false, Ref: npcRef),
            12.0,
            () => new ActorFacts(null, null, null, null, 1, false, Ref: playerRef),
            playerRef,
            _ => null,
            NpcRef: npcRef,
            CommandTarget: new ActorFacts(null, null, null, null, 1, false, Ref: targetRef));

        var conditions = new List<InfoCondition>
        {
            new(new ConditionRule(0, 0x3F800000, ConditionFunctions.IsTalking!.Value, (uint)ConditionRunOn.QuestAlias, 0), null, null),
            new(new ConditionRule(0, 0x3F800000, ConditionFunctions.IsTalking!.Value, (uint)ConditionRunOn.CommandTarget, 0), null, null),
        };

        var values = DialogueConditionValues.ValuesFrom((_, _, _) => Array.Empty<ConditionInput>(), store, conditions, false, source);
        Assert.False(values[0].Known);
        Assert.True(values[1].Known);
        Assert.Equal(1.0, values[1].Value);
    }

    [Fact]
    public void QuestStateSaveRoundTripsKeepInstanceAndDefaultsFalseForOlderSaves()
    {
        var rules = new QuestStageRules(
            new HashSet<int> { 10, 20 },
            RepeatableStages: false,
            KeepInstanceStages: new HashSet<int> { 20 });
        var machine = NewMachine(rules);
        Assert.True(machine.Apply(QuestKey, QuestNative.Start));
        Assert.True(machine.Apply(QuestKey, QuestNative.SetStage, 20));
        Assert.True(machine.IsKeepingInstance(QuestKey));

        var json = OpenCommonwealth.Services.Papyrus.Save.QuestStateSave.Serialize(machine.Capture());
        var restored = NewMachine(rules);
        restored.Restore(OpenCommonwealth.Services.Papyrus.Save.QuestStateSave.Deserialize(json));
        Assert.True(restored.IsKeepingInstance(QuestKey));

        var legacyJson = json.Replace("\"keepInstance\": true,\n", "", StringComparison.Ordinal)
            .Replace(",\n      \"keepInstance\": true", "", StringComparison.Ordinal);
        var legacy = NewMachine(rules);
        legacy.Restore(OpenCommonwealth.Services.Papyrus.Save.QuestStateSave.Deserialize(legacyJson));
        Assert.False(legacy.IsKeepingInstance(QuestKey));
    }

    private sealed class RetryingPromptWorld : ISceneWorld
    {
        public string? Actor { get; set; } = "000100:Test.esm";
        public SpeechCompletion? NextReply { get; set; }
        public int AskCount { get; private set; }

        public string? ResolveActor(string quest, int alias) => Actor;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.Spoken, 1.0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(true, "");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => true;
        public SpeechCompletion? AskPlayer(string scene, int phase, string? actor)
        {
            AskCount++;
            return NextReply;
        }
    }

    [Fact]
    public void PlayerDialogueRetriesPromptWhenInitiallyUnavailableAndCompletesPhase()
    {
        var world = new RetryingPromptWorld();
        var playerDialogue = new SceneActionDef("PlayerDialogue#1", SceneActionKind.PlayerDialogue, 1, 0, 0, false, null, 0);
        var def = new SceneDef(SceneKey, QuestKey, [new(0, "p0", null, null)], [playerDialogue], null, null);
        var runtime = new SceneRuntime(k => k == SceneKey ? def : null, world);

        Assert.Equal(SceneStartOutcome.Started, runtime.Start(SceneKey).Outcome);
        runtime.Tick(0.1);
        Assert.True(runtime.IsPlaying(SceneKey));
        Assert.Equal(1, world.AskCount);

        var reply = new SpeechCompletion();
        world.NextReply = reply;
        runtime.Tick(0.1);
        Assert.Equal(2, world.AskCount);
        Assert.True(runtime.IsPlaying(SceneKey));

        reply.Complete();
        runtime.Tick(0.1);
        Assert.False(runtime.IsPlaying(SceneKey));
    }

    [Fact]
    public void StopQuestAfterFragmentsPreservesOverflowFragmentsAndDefersStop()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("QF_Overflow"));
        using var session = new OpenCommonwealth.Services.Papyrus.Session.GameSession(host, gate);
        session.QuestStages.StageRules = _ => new QuestStageRules(new HashSet<int> { 10 }, RepeatableStages: true);
        Assert.True(session.QuestStages.Apply(QuestKey, QuestNative.Start));
        var overflow = Enumerable.Range(0, 513)
            .Select(i => new QueuedFragment(QuestKey, 10, i, "QF_Overflow", $"Fragment_{i}"))
            .ToArray();
        session.QuestStages.RestoreQueuedFragments(overflow);

        Assert.False(session.StopQuestAfterFragments(QuestKey));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(QuestKey));
        var remaining = session.QuestStages.TakeQueuedFragments(QuestKey);
        Assert.Single(remaining);
        Assert.Equal("Fragment_512", remaining[0].Function);
    }
}
