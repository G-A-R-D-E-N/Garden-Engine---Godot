namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using Radicle.Interop;
using Xunit;

public sealed class ObjectClipGraphTests
{
    private const string Baby = "0E27BE:Fallout4.esm";
    private const int Idle = 1;
    private const int Crying = 2;
    private const int Giggle = 3;
    private const int Frozen = 4;
    private const int ClipBase = 1;
    private const int ModifierNode = 4;

    private static readonly HkbTimeInterval Interval = new(-1, -1, 0, 0);

    private static HkbTransition Row(int state, int eventId, int to, HkbConditionKind condition = HkbConditionKind.None) =>
        new(0, state, eventId, to, -1, -1, 0, 0, Interval, Interval, -1, condition, "", "");

    private static HkbGraph ClipGraph() => new()
    {
        Name = "baby",
        RootNode = 0,
        Events = [new HkbEvent("To_Crying", 0), new HkbEvent("To_Giggle", 0), new HkbEvent("To_Idle", 0), new HkbEvent("To_FrozenIdle", 0), new HkbEvent("To_Maybe", 0), new HkbEvent("cry", 0)],
        Variables = [],
        Nodes =
        [
            new HkbNode(0, "hkbStateMachine", "root", HkbNodeKind.StateMachine, 0),
            new HkbNode(ClipBase, "hkbClipGenerator", "Idle", HkbNodeKind.Clip, 0),
            new HkbNode(ClipBase + 1, "hkbClipGenerator", "Crying", HkbNodeKind.Clip, 1),
            new HkbNode(ClipBase + 2, "hkbClipGenerator", "Giggle", HkbNodeKind.Clip, 2),
            new HkbNode(ModifierNode, "hkbModifierGenerator", "Frozen", HkbNodeKind.ModifierGenerator, 0),
        ],
        StateMachines = [new HkbStateMachine(0, Idle, -1, -1, -1, -1, -1, -1, 0, 0, 0, 4, 1, 4)],
        States =
        [
            new HkbState(0, "IdleState", Idle, 1, true, ClipBase, 0, 1),
            new HkbState(0, "CryingState", Crying, 1, true, ClipBase + 1, 1, 0),
            new HkbState(0, "GiggleState", Giggle, 1, true, ClipBase + 2, 1, 0),
            new HkbState(0, "IdleStateFrozen", Frozen, 1, true, ModifierNode, 1, 0),
        ],
        Transitions =
        [
            Row(Idle, 4, Giggle, HkbConditionKind.Expression),
            Row(-1, 0, Crying), Row(-1, 1, Giggle), Row(-1, 2, Idle), Row(-1, 3, Frozen),
        ],
        Blenders = [],
        BlendChildren = [],
        Clips =
        [
            new HkbClip(ClipBase, "Animations\\Idle.hkt", "", 1, 0u, 0f, 1f, 0f, 0f, 0f, []),
            new HkbClip(ClipBase + 1, "Animations\\Crying.hkt", "", 1, 0u, 0f, 1f, 0f, 0f, 0f, []),
            new HkbClip(ClipBase + 2, "Animations\\Giggle.hkt", "", 0, 0u, 0f, 1f, 0f, 0f, 0f, []),
        ],
        Bindings = [],
        Edges = [new HkbEdge(ModifierNode, ClipBase, HkbEdgeRole.Wrapped, 0, 0f, false)],
        Effects = [],
        Diagnostics = [],
    };

    private sealed class FileClips(ReferenceBehaviourGraph graph) : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) => animation switch
        {
            "Baby\\Animations\\Idle.hkx" => new AnimationClip(animation, 4f, [], Loops: true),
            "Baby\\Animations\\Crying.hkx" => new AnimationClip(animation, 3f, [new AnimationKey(1f, "cry")], Loops: true),
            "Baby\\Animations\\Giggle.hkx" => new AnimationClip(animation, 2f, []),
            _ => null,
        };

        public ReferenceBehaviourGraph? Graph(string refKey) => graph;
    }

    private sealed class Recorder : IAnimationSink
    {
        public readonly List<string> Started_ = [];
        public readonly List<(string Clip, bool Completed)> Ended_ = [];
        public readonly List<double> Steps = [];

        public void Started(string refKey, AnimationClip clip) => Started_.Add(clip.Name);

        public void Ended(string refKey, AnimationClip clip, bool completed) => Ended_.Add((clip.Name, completed));

        public void Stepped(string refKey, AnimationClip clip, double seconds) => Steps.Add(seconds);
    }

    private static ReferenceBehaviourGraph BabyGraph() =>
        ReferenceBehaviourGraph.From(ClipGraph(), "Baby\\", "CharacterAssets\\skeleton.hkt")!;

    [Fact]
    public void AnEventMapsToTheClipFileOfTheStateItEnters()
    {
        var graph = BabyGraph();

        Assert.Equal(Idle, graph.Start);
        Assert.Equal(new BehaviourMove(Crying, "Baby\\Animations\\Crying.hkx"), graph.Next(Idle, "to_crying"));
        Assert.Equal(new BehaviourMove(Giggle, "Baby\\Animations\\Giggle.hkx"), graph.Next(Idle, "To_Giggle"));
        Assert.Equal(new BehaviourMove(Idle, "Baby\\Animations\\Idle.hkx"), graph.Next(Crying, "To_Idle"));
        Assert.Null(graph.Next(Idle, "To_Maybe"));
        Assert.Equal("Baby\\CharacterAssets\\skeleton.hkx", graph.Skeleton);
    }

    [Fact]
    public void AStateWrappedInAModifierGeneratorUsesTheClipInside()
    {
        Assert.Equal(new BehaviourMove(Frozen, "Baby\\Animations\\Idle.hkx"), BabyGraph().Next(Idle, "To_FrozenIdle"));
    }

    [Fact]
    public void OnlyLoopingClipsAreMarkedLooping()
    {
        var graph = BabyGraph();

        Assert.True(graph.Looping!.Contains("Baby\\Animations\\Idle.hkx"));
        Assert.True(graph.Looping.Contains("baby\\animations\\crying.hkx"));
        Assert.False(graph.Looping.Contains("Baby\\Animations\\Giggle.hkx"));
    }

    [Fact]
    public void AGraphWithNeitherClipsNorSequencesIsNotKept()
    {
        var graph = ClipGraph();
        graph = new HkbGraph
        {
            Name = graph.Name, RootNode = 0, Events = graph.Events, Variables = [], Nodes = graph.Nodes, StateMachines = graph.StateMachines,
            States = graph.States, Transitions = graph.Transitions, Blenders = [], BlendChildren = [], Clips = [], Bindings = [], Edges = [],
            Effects = [], Diagnostics = [],
        };

        Assert.Null(ReferenceBehaviourGraph.From(graph, "Baby\\", "CharacterAssets\\skeleton.hkt"));
    }

    [Fact]
    public void AGamebryoSequenceGraphStillMapsItsSequenceNames()
    {
        var graph = new HkbGraph
        {
            Name = "pod",
            RootNode = 0,
            Events = [new HkbEvent("Enter", 0)],
            Variables = [],
            Nodes =
            [
                new HkbNode(0, "hkbStateMachine", "root", HkbNodeKind.StateMachine, 0),
                new HkbNode(1, "BGSGamebryoSequenceGenerator", "idle", HkbNodeKind.GamebryoSequence, 0),
                new HkbNode(2, "BGSGamebryoSequenceGenerator", "enter", HkbNodeKind.GamebryoSequence, 1),
            ],
            StateMachines = [new HkbStateMachine(0, 10, -1, -1, -1, -1, -1, -1, 0, 0, 0, 2, 2, 0)],
            States = [new HkbState(0, "idle", 10, 1, true, 1, 0, 1), new HkbState(0, "enter", 9, 1, true, 2, 1, 0)],
            Transitions = [Row(10, 0, 9)],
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

        Assert.Equal(new BehaviourMove(9, "Enter"), read.Next(10, "Enter"));
        Assert.Null(read.Skeleton);
        Assert.Empty(read.Looping!);
    }

    [Fact]
    public void ScriptEventsPlayTheClipFilesOfTheGraph()
    {
        var sink = new Recorder();
        var animations = new ReferenceAnimations(new FileClips(BabyGraph()), sink);

        Assert.True(animations.Play(Baby, "To_Crying"));
        Assert.True(animations.Play(Baby, "To_Giggle"));
        Assert.False(animations.Play(Baby, "To_Unknown"));

        Assert.Equal(new[] { "Baby\\Animations\\Crying.hkx", "Baby\\Animations\\Giggle.hkx" }, sink.Started_);
        Assert.Equal(new[] { ("Baby\\Animations\\Crying.hkx", false) }, sink.Ended_);
    }

    [Fact]
    public void ALoopingClipKeepsPlayingPastItsLengthAndRepeatsItsKeys()
    {
        var sink = new Recorder();
        var animations = new ReferenceAnimations(new FileClips(BabyGraph()), sink);
        Assert.True(animations.Play(Baby, "To_Crying"));

        var events = new List<ReferenceAnimationEvent>();
        for (var second = 0; second < 7; second++) events.AddRange(animations.Advance(1).Events);

        Assert.Equal(1, animations.Playing);
        Assert.Empty(sink.Ended_);
        Assert.Equal(3, events.Count(item => item.Name == "cry"));
        Assert.DoesNotContain(events, item => item.Name == ReferenceAnimations.DoneEvent);
        Assert.All(sink.Steps, seconds => Assert.InRange(seconds, 0, 3));
    }

    [Fact]
    public void ASinglePlayClipEndsAndRaisesDone()
    {
        var sink = new Recorder();
        var animations = new ReferenceAnimations(new FileClips(BabyGraph()), sink);
        Assert.True(animations.Play(Baby, "To_Giggle"));

        var events = animations.Advance(2.5).Events;

        Assert.Equal(0, animations.Playing);
        Assert.Contains(events, item => item.Name == ReferenceAnimations.DoneEvent);
        Assert.Equal(new[] { ("Baby\\Animations\\Giggle.hkx", true) }, sink.Ended_);
    }

    [Fact]
    public void ASecondEventReplacesALoopingClip()
    {
        var sink = new Recorder();
        var animations = new ReferenceAnimations(new FileClips(BabyGraph()), sink);
        Assert.True(animations.Play(Baby, "To_Crying"));
        animations.Advance(10);

        Assert.True(animations.Play(Baby, "To_Idle"));

        Assert.Equal(new[] { "Baby\\Animations\\Crying.hkx", "Baby\\Animations\\Idle.hkx" }, sink.Started_);
        Assert.Equal(new[] { ("Baby\\Animations\\Crying.hkx", false) }, sink.Ended_);
    }
}
}
