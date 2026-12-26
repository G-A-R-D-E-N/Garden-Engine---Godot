namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core.Hkx;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

public sealed class BehaviourGraphDispatchTests : HostFixture
{
    private const string Actor = "000100:Test.esm";
    private const string Pod = "0CA2A8:Fallout4.esm";

    private sealed class Recorder : IAnimationSink
    {
        public readonly List<string> Started_ = [];

        public void Started(string refKey, AnimationClip clip) => Started_.Add(clip.Name);

        public void Ended(string refKey, AnimationClip clip, bool completed)
        {
        }
    }

    private sealed class GraphClips(ReferenceBehaviourGraph graph, IReadOnlyDictionary<string, AnimationClip> clips) : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) =>
            clips.TryGetValue(animation, out var clip) ? clip : null;

        public ReferenceBehaviourGraph? Graph(string refKey) => graph;
    }

    private sealed class VariableHost : IActorPresentationHost
    {
        private readonly BehaviourVariableStore _store = new();

        public List<string> Calls { get; } = [];

        public BehaviourGraphEvaluator Evaluator() => _store.GraphOf(Actor)!;

        public void Register(BehaviourGraphEvaluator evaluator) => _store.Register(Actor, evaluator);

        public bool ChangeAnimArchetype(string actor, string? keyword) => false;

        public bool ChangeAnimFaceArchetype(string actor, string? keyword) => false;

        public bool ChangeAnimFlavor(string actor, string? keyword) => false;

        public bool SnapIntoInteraction(string actor, string target) => false;

        public bool SetOutfit(string actor, string? outfit, bool sleep) => false;

        public bool SendAnimationEvent(string actor, string eventName)
        {
            Calls.Add($"send|{eventName}");
            return _store.SendAnimationEvent(actor, eventName);
        }

        public bool SetAnimationVariableFloat(string actor, string name, double value)
        {
            Calls.Add($"setF|{name}|{value}");
            return _store.SetAnimationVariableFloat(actor, name, value);
        }

        public bool SetAnimationVariableInt(string actor, string name, int value)
        {
            Calls.Add($"setI|{name}|{value}");
            return _store.SetAnimationVariableInt(actor, name, value);
        }

        public bool SetAnimationVariableBool(string actor, string name, bool value)
        {
            Calls.Add($"setB|{name}|{value}");
            return _store.SetAnimationVariableBool(actor, name, value);
        }

        public bool TryGetAnimationVariable(string actor, string name, out double value) =>
            _store.TryGetAnimationVariable(actor, name, out value);

        public string? ActiveBehaviourClip(string actor) => _store.ActiveBehaviourClip(actor);
    }

    private static BehaviourGraphEvaluator Evaluator(params BehaviourVariableDefinition[] variables) =>
        new(new BehaviourGraphDefinition(
            variables.ToList(),
            ["Go"],
            [new BehaviourMachineDefinition("m", 1,
                [new BehaviourStateDefinition(1, "Idle"), new BehaviourStateDefinition(2, "Run")],
                [new BehaviourTransitionDefinition(1, 2, "Go", "ready", 0.25f)])]));

    private static ReferenceBehaviourGraph PodGraph() => new(10,
        new Dictionary<int, string> { [10] = "Unoccupied", [9] = "Enter" },
        [new BehaviourEdge(10, "sitStartFromStand", 9)],
        VariablesState: ReferenceBehaviourGraphVariables.From(
            [new BehaviourVariableInfo("armed", "Bool", 0)],
            ["sitStartFromStand"],
            [new BehaviourTransitionInfo(10, 9, "sitStartFromStand", "armed", 0f)]));

    private static ReferenceAnimations PodAnimations(Recorder sink) => new(new GraphClips(PodGraph(),
        new Dictionary<string, AnimationClip>
        {
            ["Unoccupied"] = new("Unoccupied", 1f, []),
            ["Enter"] = new("Enter", 10f, []),
        }), sink);

    private static HkbGraph VariableGraph() => new()
    {
        Name = "pod",
        RootNode = 0,
        Events = [new HkbEvent("Go", 0)],
        Variables =
        [
            new HkbVariable("ready", (int)HkbVariableType.Bool, 0, 0, 0, 0, 0f, null),
            new HkbVariable("speed", (int)HkbVariableType.Real, 0, 0, 1065353216u, 1065353216, 1.0f, null),
            new HkbVariable("count", (int)HkbVariableType.Int32, 0, 0, 3, 3, 0f, null),
            new HkbVariable("bad", (int)HkbVariableType.Real, 0, 0, 2143289344u, unchecked((int)2143289344u), BitConverter.UInt32BitsToSingle(2143289344u), null),
        ],
        Nodes =
        [
            new HkbNode(0, "hkbStateMachine", "root", HkbNodeKind.StateMachine, 0),
            new HkbNode(1, "BGSGamebryoSequenceGenerator", "idle", HkbNodeKind.GamebryoSequence, 0),
            new HkbNode(2, "BGSGamebryoSequenceGenerator", "enter", HkbNodeKind.GamebryoSequence, 1),
        ],
        StateMachines = [new HkbStateMachine(0, 10, -1, -1, -1, -1, -1, -1, 0, 0, 0, 2, 2, 1)],
        States = [new HkbState(0, "idle", 10, 1, true, 1, 0, 2), new HkbState(0, "enter", 9, 1, true, 2, 2, 0)],
        Transitions =
        [
            new HkbTransition(0, 10, 0, 9, -1, -1, 0, 0, new HkbTimeInterval(-1, -1, 0, 0), new HkbTimeInterval(-1, -1, 0, 0), -1, HkbConditionKind.Expression, "ready", "hkbExpressionCondition"),
        ],
        Blenders = [],
        BlendChildren = [],
        Clips = [],
        Bindings = [],
        Edges = [],
        Effects = [],
        Sequences = [new HkbGamebryoSequence(1, "Unoccupied", 0, 0, 0, 0), new HkbGamebryoSequence(2, "Enter", 0, 0, 0, 0)],
        Diagnostics = [],
    };

    [Fact]
    public void EvaluatorCoercesVariablesByKindAndRejectsUnknownAndNonFinite()
    {
        var graph = Evaluator(
            new BehaviourVariableDefinition("ready", BehaviourVariableKind.Bool, 0),
            new BehaviourVariableDefinition("count", BehaviourVariableKind.Int32, 1),
            new BehaviourVariableDefinition("speed", BehaviourVariableKind.Real, 1.5),
            new BehaviourVariableDefinition("raw", BehaviourVariableKind.Unsupported, 0));
        Assert.True(graph.TrySetVariable("ready", 7));
        Assert.True(graph.TrySetVariable("count", 3.9));
        Assert.True(graph.TrySetVariable("speed", -2.25));
        Assert.True(graph.TryGetVariable("ready", out var ready));
        Assert.Equal(1, ready);
        Assert.True(graph.TryGetVariable("count", out var count));
        Assert.Equal(3, count);
        Assert.True(graph.TryGetVariable("speed", out var speed));
        Assert.Equal(-2.25, speed);
        Assert.False(graph.TrySetVariable("raw", 1));
        Assert.False(graph.TryGetVariable("raw", out _));
        Assert.False(graph.TrySetVariable("missing", 1));
        Assert.False(graph.TrySetVariable("speed", double.NaN));
        Assert.False(graph.TrySetVariable("speed", double.PositiveInfinity));
    }

    [Fact]
    public void EvaluatorTransitionsOnlyOnEventAndConditionAndResolvesClip()
    {
        var graph = Evaluator(new BehaviourVariableDefinition("ready", BehaviourVariableKind.Bool, 0));
        var raised = new List<BehaviourTransitionRaised>();
        graph.TransitionRaised += raised.Add;
        Assert.Equal("Idle", graph.ActiveClip(0));
        Assert.True(graph.SendEvent("Go"));
        Assert.Empty(graph.Evaluate());
        Assert.Equal("Idle", graph.ActiveClip(0));
        Assert.True(graph.TrySetVariable("ready", 1));
        var transitions = graph.Evaluate();
        Assert.Single(transitions);
        Assert.Equal((0, 1, 2, "Go"), (transitions[0].MachineIndex, transitions[0].From, transitions[0].To, transitions[0].Event));
        Assert.Equal(0.25f, transitions[0].Duration);
        Assert.Equal("Run", graph.ActiveClip(0));
        Assert.Equal(2, graph.CurrentState(0));
        Assert.Single(raised);
        Assert.Empty(graph.PendingEvents);
        Assert.False(graph.SendEvent("Unknown"));
    }

    [Fact]
    public void EvaluatorReportsMalformedGraphWithoutThrowing()
    {
        var graph = new BehaviourGraphEvaluator(new BehaviourGraphDefinition(
            [new BehaviourVariableDefinition("x", BehaviourVariableKind.Real, double.NaN)],
            ["Go", "Go"],
            [new BehaviourMachineDefinition("m", 99,
                [new BehaviourStateDefinition(1, "Idle")],
                [new BehaviourTransitionDefinition(1, 7, "Missing", "x >> 1", -1f)])]));
        Assert.False(graph.IsValid);
        Assert.Contains(graph.Issues, issue => issue.Contains("more than once"));
        Assert.Contains(graph.Issues, issue => issue.Contains("non-finite"));
        Assert.Contains(graph.Issues, issue => issue.Contains("does not declare"));
        Assert.Contains(graph.Issues, issue => issue.Contains("undeclared event"));
        Assert.Contains(graph.Issues, issue => issue.Contains("malformed"));
        Assert.Equal("Idle", graph.ActiveClip(0));
        Assert.True(graph.TryGetVariable("x", out var value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void EvaluatorResetRestoresInitialValuesAndStartState()
    {
        var graph = Evaluator(new BehaviourVariableDefinition("ready", BehaviourVariableKind.Bool, 1));
        Assert.True(graph.TrySetVariable("ready", 0));
        Assert.True(graph.SendEvent("Go"));
        graph.Reset();
        Assert.True(graph.TryGetVariable("ready", out var ready));
        Assert.Equal(1, ready);
        Assert.Empty(graph.PendingEvents);
        Assert.Equal(1, graph.CurrentState(0));
        Assert.Empty(graph.Evaluate());
    }

    [Fact]
    public void VariableStoreDispatchesByReferenceKeyAndResilienceIsSafe()
    {
        var store = new BehaviourVariableStore();
        Assert.False(store.SetAnimationVariableFloat(Actor, "ready", 1));
        Assert.False(store.TryGetAnimationVariable(Actor, "ready", out _));
        Assert.Null(store.ActiveBehaviourClip(Actor));
        store.Register(Actor, Evaluator(new BehaviourVariableDefinition("ready", BehaviourVariableKind.Bool, 0)));
        Assert.True(store.SetAnimationVariableBool(Actor, "ready", true));
        Assert.True(store.TryGetAnimationVariable(Actor, "ready", out var value));
        Assert.Equal(1, value);
        Assert.True(store.SendAnimationEvent(Actor, "Go"));
        Assert.Single(store.GraphOf(Actor)!.Evaluate());
        Assert.False(store.SendAnimationEvent(Actor, "Nope"));
        Assert.False(store.SetAnimationVariableFloat(Actor, "ready", double.NaN));
        store.Unregister(Actor);
        Assert.False(store.TryGetAnimationVariable(Actor, "ready", out _));
    }

    [Fact]
    public void ReferenceAnimationsGateEventTransitionsOnVariablesAndPlayDestinationClip()
    {
        var sink = new Recorder();
        var animations = PodAnimations(sink);
        Assert.Equal("Unoccupied", animations.ActiveGraphClip(Pod));
        Assert.True(animations.SendGraphEvent(Pod, "sitStartFromStand"));
        Assert.Empty(sink.Started_);
        Assert.Equal("Unoccupied", animations.ActiveGraphClip(Pod));
        Assert.True(animations.SetVariable(Pod, "armed", 1));
        Assert.Equal(new[] { "Enter" }, sink.Started_);
        Assert.Equal("Enter", animations.ActiveGraphClip(Pod));
        Assert.True(animations.TryGetVariable(Pod, "armed", out var armed));
        Assert.Equal(1, armed);
        Assert.False(animations.SetVariable(Pod, "armed", double.NaN));
        Assert.False(animations.SetVariable(Pod, "missing", 1));
        Assert.False(animations.SendGraphEvent(Pod, "unknownEvent"));
    }

    [Fact]
    public void ReferenceAnimationsDoNotConsumeEventWhenDestinationClipCannotPlay()
    {
        var graph = PodGraph();
        var animations = new ReferenceAnimations(new GraphClips(graph,
            new Dictionary<string, AnimationClip> { ["Unoccupied"] = new("Unoccupied", 1f, []) }));
        Assert.True(animations.SetVariable(Pod, "armed", 1));
        Assert.False(animations.SendGraphEvent(Pod, "sitStartFromStand"));
        Assert.Equal("Unoccupied", animations.ActiveGraphClip(Pod));
        var playable = new ReferenceAnimations(new GraphClips(graph,
            new Dictionary<string, AnimationClip>
            {
                ["Unoccupied"] = new("Unoccupied", 1f, []),
                ["Enter"] = new("Enter", 10f, []),
            }));
        Assert.True(playable.SetVariable(Pod, "armed", 1));
        Assert.Equal("Unoccupied", playable.ActiveGraphClip(Pod));
        Assert.True(playable.SendGraphEvent(Pod, "sitStartFromStand"));
        Assert.Equal("Enter", playable.ActiveGraphClip(Pod));
    }

    [Fact]
    public void ReferenceGraphReadsTypedVariablesAndConditionalTransitionsFromHkb()
    {
        var graph = ReferenceBehaviourGraph.From(VariableGraph())!;
        Assert.True(graph.HasVariable("ready"));
        Assert.True(graph.HasEvent("Go"));
        Assert.NotNull(graph.VariablesState);
        Assert.Equal("Bool", graph.VariablesState!.KindOf("ready"));
        Assert.Equal("Real", graph.VariablesState.KindOf("speed"));
        Assert.Equal("Int32", graph.VariablesState.KindOf("count"));
        Assert.True(graph.VariablesState.TryGetVariable("speed", out var speed));
        Assert.Equal(1.0, speed);
        Assert.True(graph.VariablesState.TryGetVariable("count", out var count));
        Assert.Equal(3, count);
        Assert.True(graph.VariablesState.TryGetVariable("bad", out var bad));
        Assert.Equal(0, bad);
        var transition = Assert.Single(graph.VariablesState.Transitions);
        Assert.Equal((10, 9, "Go", "ready"), (transition.From, transition.To, transition.Event, transition.Condition));
        Assert.Null(graph.Next(10, "Go"));
    }

    [Fact]
    public void UnsupportedGraphVariablesAreIndexedButHoldNoValue()
    {
        var variables = ReferenceBehaviourGraphVariables.From(
            [new BehaviourVariableInfo("raw", "Unsupported", 0)],
            [],
            []);
        Assert.True(variables.HasVariable("raw"));
        Assert.False(variables.TryGetVariable("raw", out _));
        Assert.False(variables.TrySetVariable("raw", 1));
        Assert.Equal(BehaviourVariableKind.Unsupported, variables.ToEvaluator(0, new Dictionary<int, string>()).KindOf("raw"));
    }

    [Fact]
    public void PapyrusAnimationVariableNativesDriveTheLiveBehaviourHost()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function SetAnimationVariableFloat(String asVariableName, Float afValue) native",
                "Function SetAnimationVariableInt(String asVariableName, Int aiValue) native",
                "Function SetAnimationVariableBool(String asVariableName, Bool abValue) native",
                "Float Function GetAnimationVariableFloat(String asVariableName) native",
                "Int Function GetAnimationVariableInt(String asVariableName) native",
                "Bool Function GetAnimationVariableBool(String asVariableName) native"),
            TestHosts.Stub("Actor", "ObjectReference",
                "Function SendAnimationEvent(String asEventName) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Subject() global native"),
            new ScriptSpec("AnimCaller",
                "Scriptname AnimCaller\n" +
                "Float Property Speed Auto\n" +
                "Int Property Count Auto\n" +
                "Bool Property Ready Auto\n" +
                "Float Property Missing Auto\n" +
                "Function Run()\n" +
                "  ObjectReference subject = Probe.Subject()\n" +
                "  subject.SetAnimationVariableFloat(\"speed\", 2.5)\n" +
                "  subject.SetAnimationVariableInt(\"count\", 3)\n" +
                "  subject.SetAnimationVariableBool(\"ready\", true)\n" +
                "  Speed = subject.GetAnimationVariableFloat(\"speed\")\n" +
                "  Count = subject.GetAnimationVariableInt(\"count\")\n" +
                "  Ready = subject.GetAnimationVariableBool(\"ready\")\n" +
                "  (subject as Actor).SendAnimationEvent(\"Go\")\n" +
                "  Missing = subject.GetAnimationVariableFloat(\"missing\")\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Subject"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "Actor" }));
        var logged = new List<string>();
        var presentation = new VariableHost();
        presentation.Register(Evaluator(
            new BehaviourVariableDefinition("ready", BehaviourVariableKind.Bool, 0),
            new BehaviourVariableDefinition("count", BehaviourVariableKind.Int32, 0),
            new BehaviourVariableDefinition("speed", BehaviourVariableKind.Real, 0)));
        var context = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = logged.Add, Presentation = presentation };
        var report = new ChargenNativeAdapters(host, gate, context).Bind();
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "SetAnimationVariableFloat" && outcome.State == AdapterState.Bound);
        Assert.Contains(report.Natives, outcome => outcome.Family.Native.Function == "SendAnimationEvent" && outcome.State == AdapterState.Bound);
        var instance = host.Attach("AnimCaller");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Speed", out var speed));
        Assert.True(MathF.Abs((float)speed - 2.5f) < 0.001f,
            $"Expected Speed=2.5, got {speed}; calls=[{string.Join(", ", presentation.Calls)}]; log=[{string.Join("; ", logged)}]");
        Assert.True(host.TryReadScalarProperty(instance, "Count", out var count));
        Assert.Equal(3, (int)count);
        Assert.True(host.TryReadScalarProperty(instance, "Ready", out var ready));
        Assert.Equal(true, (bool)ready);
        Assert.True(host.TryReadScalarProperty(instance, "Missing", out var missing));
        Assert.Equal(0f, (float)missing);
        Assert.Contains("send|Go", presentation.Calls);
        presentation.Evaluator().Evaluate();
        Assert.Equal("Run", presentation.Evaluator().ActiveClip(0));
    }

    [Fact]
    public void PapyrusAnimationVariableNativesWithoutHostKeepDefaults()
    {
        var gate = TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"));
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ObjectReference", "Form",
                "Float Function GetAnimationVariableFloat(String asVariableName) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Subject() global native"),
            new ScriptSpec("AnimNoHost",
                "Scriptname AnimNoHost\n" +
                "Function Run()\n" +
                "  Value = Probe.Subject().GetAnimationVariableFloat(\"speed\")\n" +
                "EndFunction\n" +
                "Float Property Value Auto\n")));
        host.RegisterNative(new NativeId("Probe", "Subject"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Actor) { ScriptType = "ObjectReference" }));
        var context = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = _ => { } };
        new ChargenNativeAdapters(host, gate, context).Bind();
        var instance = host.Attach("AnimNoHost");
        Assert.True(host.Initialize(instance).Completed);
        var result = host.RunEvent(instance, "Run");
        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Value", out var value));
        Assert.Equal(0f, (float)value);
    }

    [Fact]
    public void DirectClipFallbackSyncsGraphStateSoStagedConsoleReachesStage4()
    {
        var graph = new ReferenceBehaviourGraph(0,
            new Dictionary<int, string>
            {
                [0] = "Stage1",
                [1] = "Stage2",
                [2] = "Stage3",
                [3] = "Stage4",
                [4] = "Stage2Loop",
                [5] = "Stage3Loop",
                [6] = "Stage4Loop",
                [7] = "Stage1Loop",
            },
            [
                new BehaviourEdge(0, "end", 7),
                new BehaviourEdge(7, "Stage2", 1),
                new BehaviourEdge(1, "end", 4),
                new BehaviourEdge(4, "Stage3", 2),
                new BehaviourEdge(2, "end", 5),
                new BehaviourEdge(5, "Stage4", 3),
                new BehaviourEdge(3, "end", 6),
            ]);
        var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase)
        {
            ["Stage1"] = new("Stage1", 0.03f, [new AnimationKey(0.03f, "end")]),
            ["Stage1Loop"] = new("Stage1Loop", 0.03f, [new AnimationKey(0.03f, "end")]),
            ["Stage2"] = new("Stage2", 0.5f, [new AnimationKey(0.5f, "end")]),
            ["Stage2Loop"] = new("Stage2Loop", 0.5f, [new AnimationKey(0.5f, "end")]),
            ["Stage3"] = new("Stage3", 0.5f, [new AnimationKey(0.5f, "end")]),
            ["Stage3Loop"] = new("Stage3Loop", 0.03f, [new AnimationKey(0.03f, "Stage4"), new AnimationKey(0.03f, "end")]),
            ["Stage4"] = new("Stage4", 0.03f, [new AnimationKey(0.03f, "end")]),
            ["Stage4Loop"] = new("Stage4Loop", 0.03f, [new AnimationKey(0.03f, "end")]),
        };
        var sink = new Recorder();
        var anims = new ReferenceAnimations(new GraphClips(graph, clips), sink);

        Assert.True(anims.Play(Pod, "Stage2"));
        var afterStage2 = anims.Advance(0.6);
        Assert.Equal("Stage2Loop", anims.ActiveGraphClip(Pod));

        Assert.True(anims.Play(Pod, "Stage3"));
        var afterStage3 = anims.Advance(0.6);
        Assert.Equal("Stage3Loop", anims.ActiveGraphClip(Pod));

        var afterLoop = anims.Advance(0.05);
        Assert.Contains(afterStage2.Events.Concat(afterStage3.Events).Concat(afterLoop.Events), e => e.Name == "Stage4");
        Assert.Equal(["Stage2", "Stage2Loop", "Stage3", "Stage3Loop", "Stage4"], sink.Started_);
    }

    [Fact]
    public void DirectClipFallbackSkipsAmbiguousSharedSequenceStates()
    {
        var graph = new ReferenceBehaviourGraph(0,
            new Dictionary<int, string>
            {
                [0] = "Idle",
                [1] = "Shared",
                [2] = "Shared",
            },
            []);
        var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase)
        {
            ["Idle"] = new("Idle", 0.5f, []),
            ["Shared"] = new("Shared", 0.5f, []),
        };
        var anims = new ReferenceAnimations(new GraphClips(graph, clips));

        Assert.True(anims.Play(Pod, "Shared"));
        Assert.Equal("Idle", anims.ActiveGraphClip(Pod));
    }

    [Fact]
    public void ReferenceAnimationsAdvanceSkipsAllocationsWhenIdleAndDeliversActiveEvents()
    {
        var clip = new AnimationClip("Open", 0.5f, [new AnimationKey(0.25f, "Hit")]);
        var anims = new ReferenceAnimations(new SingleClipSource(clip));
        var idleA = anims.Advance(0.016);
        var idleB = anims.Advance(0.016);
        Assert.Same(idleA, idleB);
        Assert.Empty(idleA.Events);
        Assert.Empty(idleA.Wakes);

        Assert.True(anims.Play(Actor, "Open"));
        var active = anims.Advance(0.3);
        Assert.Single(active.Events, e => e.Name == "Hit");
        var done = anims.Advance(0.3);
        Assert.Single(done.Events, e => e.Name == ReferenceAnimations.DoneEvent);
        Assert.Same(idleA, anims.Advance(0.016));
    }

    private sealed class SingleClipSource(AnimationClip clip) : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) =>
            string.Equals(animation, clip.Name, StringComparison.OrdinalIgnoreCase) ? clip : null;
    }
}
}
