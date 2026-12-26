namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;

public sealed class CryoPodTests : HostFixture
{
    private const string Pod = "0CA2A8:Fallout4.esm";

    private sealed class PodClips : IAnimationClips
    {
        private static readonly Dictionary<string, (float Seconds, string? Key)> Sequences = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Unoccupied"] = (1f, null),
            ["Enter"] = (10f, "enterStop"),
            ["Occupied"] = (1f, null),
            ["Freezing"] = (8f, "TransitionComplete"),
            ["FrozenCryo"] = (1f, null),
            ["Exit"] = (5f, "exitStop"),
        };

        public readonly List<string> Played = [];

        public AnimationClip? Find(string refKey, string animation) =>
            Sequences.TryGetValue(animation, out var sequence)
                ? new AnimationClip(animation, sequence.Seconds, sequence.Key is { } key ? [new AnimationKey(sequence.Seconds, key)] : [])
                : null;

        public ReferenceBehaviourGraph? Graph(string refKey) => new(10,
            new Dictionary<int, string> { [10] = "Unoccupied", [9] = "Enter", [11] = "Occupied", [13] = "Freezing", [7] = "FrozenCryo", [12] = "Exit" },
            [
                new(10, "sitStartFromStand", 9),
                new(9, "enterStop", 11),
                new(11, "standStart", 12),
                new(11, "Freeze", 13),
                new(13, "TransitionComplete", 7),
                new(12, "exitStop", 10),
            ]);
    }

    private sealed class Watcher : IAnimationSink
    {
        public readonly List<string> Started_ = [];

        public void Started(string refKey, AnimationClip clip) => Started_.Add(clip.Name);

        public void Ended(string refKey, AnimationClip clip, bool completed)
        {
        }
    }

    private IScriptHost NewHost() => Track(TestHosts.Create(HostKind.Radicle, TestHosts.Gate(("system.event_registrations", "APPROXIMATED")),
        TestHosts.Stub("ScriptObject", null)));

    [Fact]
    public void ThePodPlaysEnterThenFreezeThenStaysFrozen()
    {
        var host = NewHost();
        var watcher = new Watcher();
        var pod = new ReferenceAnimations(new PodClips(), watcher);
        var seated = 0;

        Assert.True(pod.PlayThen(Pod, "sitStartFromStand", "enterStop", () => seated++));
        pod.Deliver(host, 9);
        Assert.False(pod.Play(Pod, "Freeze"));
        Assert.Equal(0, seated);
        pod.Deliver(host, 1);
        Assert.Equal(1, seated);
        Assert.True(pod.Play(Pod, "Freeze"));
        pod.Deliver(host, 8);

        Assert.Equal(new[] { "Enter", "Occupied", "Freezing", "FrozenCryo" }, watcher.Started_);
        Assert.Equal(1, seated);
    }

    [Fact]
    public void AContinuationStillRunsWhenTheClipsEndWithoutItsEvent()
    {
        var host = NewHost();
        var pod = new ReferenceAnimations(new PodClips());
        var seated = 0;

        Assert.True(pod.PlayThen(Pod, "sitStartFromStand", "neverRaised", () => seated++));
        pod.Deliver(host, 10);
        Assert.Equal(0, seated);
        pod.Deliver(host, 1);

        Assert.Equal(1, seated);
    }

    [Fact]
    public void AnEventTheCurrentStateDoesNotTakeIsRefused()
    {
        var pod = new ReferenceAnimations(new PodClips());
        Assert.True(pod.Play(Pod, "sitStartFromStand"));

        Assert.False(pod.Play(Pod, "Freeze"));
        Assert.False(pod.PlayThen(Pod, "Freeze", "TransitionComplete", () => { }));
    }

    [Fact]
    public void ASequenceNamedDirectlyStillPlays()
    {
        var watcher = new Watcher();
        var pod = new ReferenceAnimations(new PodClips(), watcher);

        Assert.True(pod.Play(Pod, "FrozenCryo"));

        Assert.Equal(new[] { "FrozenCryo" }, watcher.Started_);
    }

    [Fact]
    public void ClearingForgetsWhereTheGraphWas()
    {
        var pod = new ReferenceAnimations(new PodClips());
        Assert.True(pod.Play(Pod, "sitStartFromStand"));

        pod.Clear();

        Assert.True(pod.Play(Pod, "sitStartFromStand"));
    }

    [Fact]
    public void TheGraphReadsSequencesAndSkipsConditionalTransitions()
    {
        var interval = new HkbTimeInterval(-1, -1, 0, 0);
        HkbTransition Row(int state, int eventId, int to, HkbConditionKind condition = HkbConditionKind.None) =>
            new(0, state, eventId, to, -1, -1, 0, 0, interval, interval, -1, condition, "", "");
        var graph = new HkbGraph
        {
            Name = "pod",
            RootNode = 0,
            Events = [new HkbEvent("sitStartFromStand", 0), new HkbEvent("Reset", 0), new HkbEvent("Maybe", 0)],
            Variables = [],
            Nodes =
            [
                new HkbNode(0, "hkbStateMachine", "root", HkbNodeKind.StateMachine, 0),
                new HkbNode(1, "BGSGamebryoSequenceGenerator", "idle", HkbNodeKind.GamebryoSequence, 0),
                new HkbNode(2, "BGSGamebryoSequenceGenerator", "enter", HkbNodeKind.GamebryoSequence, 1),
            ],
            StateMachines = [new HkbStateMachine(0, 10, -1, -1, -1, -1, -1, -1, 0, 0, 0, 2, 2, 1)],
            States = [new HkbState(0, "idle", 10, 1, true, 1, 0, 2), new HkbState(0, "enter", 9, 1, true, 2, 2, 0)],
            Transitions = [Row(0, 0, 9), Row(0, 2, 9, HkbConditionKind.Expression), Row(-1, 1, 10)],
            Blenders = [],
            BlendChildren = [],
            Clips = [],
            Bindings = [],
            Edges = [],
            Effects = [],
            Sequences = [new HkbGamebryoSequence(1, "Unoccupied", 0, 0, 0, 0), new HkbGamebryoSequence(2, "Enter", 0, 0, 0, 0)],
            Diagnostics = [],
        };

        var read = ReferenceBehaviourGraph.From(graph)!;

        Assert.Equal(10, read.Start);
        Assert.Equal(new BehaviourMove(9, "Enter"), read.Next(10, "SITSTARTFROMSTAND"));
        Assert.Equal(new BehaviourMove(10, "Unoccupied"), read.Next(9, "Reset"));
        Assert.Null(read.Next(10, "Maybe"));
    }

    [Fact]
    public void UsingSittingAndLeavingReachThePodAliasThePlayerAliasAndTheFurniture()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("ReferenceAlias", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("PodScript",
                "Scriptname PodScript extends ObjectReference\n" +
                "Event OnExitFurniture(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"pod-exit\")\n" +
                "EndEvent\n"),
            new ScriptSpec("PodAliasScript",
                "Scriptname PodAliasScript extends ReferenceAlias\n" +
                "Event OnActivate(ObjectReference akActionRef)\n" +
                "  Probe.Hit(\"use\")\n" +
                "EndEvent\n"),
            new ScriptSpec("SitterAliasScript",
                "Scriptname SitterAliasScript extends ReferenceAlias\n" +
                "Event OnSit(ObjectReference akFurniture)\n" +
                "  Probe.Hit(\"sit\")\n" +
                "EndEvent\n" +
                "Event OnGetUp(ObjectReference akFurniture)\n" +
                "  Probe.Hit(\"getup\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        const string quest = "01ED86:Fallout4.esm";
        const string playerKey = "000014:Fallout4.esm";
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(),
            new[] { 46, 80 }, new[] { new QuestStartupAliasScript(46, "PodAliasScript"), new QuestStartupAliasScript(80, "SitterAliasScript") },
            Array.Empty<QuestStartupProperty>());
        using var session = new GameSession(host, gate, new[] { new QuestStartupInput(quest, true, Array.Empty<string>(), 0, 2, "Fallout4.esm", Metadata: metadata) });
        AliasFillDef[] fills = [new(quest, 46, true, Pod), new(quest, 80, false, "000007:Fallout4.esm")];
        session.ResolveQuestAlias = new QuestAliasResolver(_ => fills, fill => fill.Specific ? fill.Target : null).Resolve;
        session.BindQuestNatives(new[] { quest });
        Assert.True(session.StartNewGame().Applied);
        var player = PapyrusOwnerId.ForPlacedReference("00000007:Fallout4.esm", playerKey);
        var pod = PapyrusOwnerId.ForPlacedReference("14CC8F:Fallout4.esm", Pod);
        var script = host.Attach("PodScript", owner: pod);
        Assert.True(host.Initialize(script).Completed);
        session.Events.Register(pod, script);

        session.Activate(pod, player, "Actor");
        host.RunStep(PapyrusHostDefaults.StepBudget);
        Assert.Equal(1, session.Sit(player, pod).Delivered);
        session.LeftFurniture(player, pod, "Actor");

        Assert.Equal(new[] { "use", "sit", "getup", "pod-exit" }, hits);
    }

    [Fact]
    public void AnActorLeavingFurnitureReachesAnAliasHandlerDeclaredInItsAutoState()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", null),
            TestHosts.Stub("ReferenceAlias", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("StatefulSitterScript",
                "Scriptname StatefulSitterScript extends ReferenceAlias\n" +
                "Auto State WaitingState\n" +
                "Event OnGetUp(ObjectReference akFurniture)\n" +
                "  If akFurniture != None\n" +
                "    Probe.Hit(\"getup\")\n" +
                "  EndIf\n" +
                "EndEvent\n" +
                "EndState\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });

        const string quest = "01ED86:Fallout4.esm";
        const string npcKey = "0A7D38:Fallout4.esm";
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(),
            new[] { 12 }, new[] { new QuestStartupAliasScript(12, "StatefulSitterScript") },
            Array.Empty<QuestStartupProperty>());
        using var session = new GameSession(host, gate, new[] { new QuestStartupInput(quest, true, Array.Empty<string>(), 0, 1, "Fallout4.esm", Metadata: metadata) });
        AliasFillDef[] fills = [new(quest, 12, true, npcKey)];
        session.ResolveQuestAlias = new QuestAliasResolver(_ => fills, fill => fill.Specific ? fill.Target : null).Resolve;
        session.BindQuestNatives(new[] { quest });
        Assert.True(session.StartNewGame().Applied);
        var npc = PapyrusOwnerId.ForPlacedReference("0A7D37:Fallout4.esm", npcKey);
        var pod = PapyrusOwnerId.ForPlacedReference("14CC8F:Fallout4.esm", Pod);

        session.LeftFurniture(npc, pod);
        host.RunStep(PapyrusHostDefaults.StepBudget);

        Assert.Equal(new[] { "getup" }, hits);
    }

    [Fact]
    public void SetInCharGenAfterTheCharacterExistsOnlySetsTheFlag()
    {
        var host = NewHost();
        var chargen = new ChargenNativeAdapters(host, TestHosts.Gate(), (_, _, _) => false, _ => { });
        var changes = new List<bool>();
        chargen.CharGenChanged += changes.Add;
        chargen.ApplyInCharGen(true);
        chargen.RecordCharGenResult(new CharGenResult("Female", "Nora", "", true));

        chargen.ApplyInCharGen(true);
        chargen.ApplyInCharGen(false);

        Assert.Equal(new[] { true, false }, changes);
        Assert.False(chargen.InCharGen);
    }

    [Fact]
    public void SetInCharGenAfterALoadedSaveDoesNotReopenTheCreator()
    {
        var chargen = new ChargenNativeAdapters(NewHost(), TestHosts.Gate(),
            new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { }, HasCharacter = true });
        var changes = new List<bool>();
        chargen.CharGenChanged += changes.Add;
        chargen.Clear();

        chargen.ApplyInCharGen(true);
        Assert.True(chargen.InCharGen);
        chargen.ApplyInCharGen(false);
        chargen.ApplyInCharGen(true);
        chargen.Clear();

        Assert.Empty(changes);
    }
}
}
