using System;
using System.Collections.Generic;
using System.Numerics;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PairedPapyrusAndSceneGuardsTests
{
    private static EvidenceGate MakeGate() => new(EvidenceRegistry.Load(
        "{\"schema\":\"garden.papyrus.evidence-registry\",\"rows\":[{\"key\":\"test\",\"status\":\"ENGINE_POLICY\"}]}"));

    private sealed class EmptyHost : IScriptHost
    {
        public EvidenceGate Gate { get; } = MakeGate();
        public ScriptOverrideRegistry? Overrides { get; set; }
        public IReadOnlyList<ScriptInstance> Instances => Array.Empty<ScriptInstance>();
        public int WaitingCount => 0;
        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) => throw new NotImplementedException();
        public void Discard(ScriptInstance instance) { }
        public VmResult Initialize(ScriptInstance instance) => throw new NotImplementedException();
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) => throw new NotImplementedException();
        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) { }
        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) => false;
        public bool HasScript(string name) => false;
        public bool HasInvalidParentChain(string name) => false;
        public int RunStep(int budget) => 0;
        public bool CompleteLatent(long token, PapyrusValue value) => false;
    }

    private sealed class MinimalSceneWorld : ISceneWorld
    {
        public string? ResolveActor(string quest, int alias) => null;
        public SpeechResult Speak(string context, string topic, string? actor) => new(SpeechStatus.NoLine, 0, "");
        public void StopSpeech(string context, string actor) { }
        public PackageResult BeginPackage(string context, string package, string? actor) => new(false, "");
        public void EndPackage(string package, string? actor, object? invocation) { }
        public bool SetStage(string quest, int stage) => false;
    }

    [Fact]
    public void PairedAlignment_PlatformRide_and_RootPoseTrack_guard_degenerate_and_non_finite()
    {
        Assert.Equal(new Vector3(0, 0, 1), PairedAlignment.Facing(double.NaN));
        var aligned = PairedAlignment.Align(Vector3.Zero, Vector3.Zero, 1.25, -0.75, 0.0);
        Assert.Equal(1.25, aligned.AttackerYaw, 6);
        Assert.Equal(-0.75, aligned.VictimYaw, 6);
        var badYaws = PairedAlignment.Align(Vector3.Zero, Vector3.Zero, double.NaN, double.PositiveInfinity, 0.0);
        Assert.Equal(0.0, badYaws.AttackerYaw, 6);
        Assert.Equal(0.0, badYaws.VictimYaw, 6);
        var huge = PairedAlignment.Align(new Vector3(1e30f, 0, 0), new Vector3(-1e30f, 0, 0), 0.5, 0.0, double.NaN);
        Assert.True(float.IsFinite(huge.AttackerPosition.X));

        var rest = Matrix4x4.CreateScale(new Vector3(2f, 3f, 4f)) * Matrix4x4.CreateTranslation(new Vector3(10f, 20f, 30f));
        var moved = PlatformRide.Local(rest, new Vector3(-float.MaxValue, 25f, -float.MaxValue), new Vector4(-float.MaxValue), -float.MaxValue);
        Assert.True(Matrix4x4.Decompose(moved, out var scale, out _, out var translation));
        Assert.Equal(new Vector3(2f, 3f, 4f), scale);
        Assert.Equal(new Vector3(10f, 25f, 30f), translation);
        var hidden = new Matrix4x4(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5, 6, 7, 1);
        var keptHidden = PlatformRide.Local(hidden, new Vector3(-float.MaxValue), new Vector4(-float.MaxValue), -float.MaxValue);
        Assert.Equal(0f, keptHidden.M11);
        Assert.Equal(new Vector3(5f, 6f, 7f), keptHidden.Translation);
        var unhidden = PlatformRide.Local(hidden, new Vector3(-float.MaxValue), new Vector4(-float.MaxValue), 1f);
        Assert.True(Matrix4x4.Decompose(unhidden, out var unhiddenScale, out _, out var unhiddenTrans));
        Assert.Equal(Vector3.One, unhiddenScale);
        Assert.Equal(new Vector3(5f, 6f, 7f), unhiddenTrans);
        var badRest = new Matrix4x4(float.NaN, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 5, 6, 7, 1);
        var safe = PlatformRide.Local(badRest, new Vector3(-float.MaxValue), new Vector4(-float.MaxValue), -float.MaxValue);
        Assert.True(Matrix4x4.Decompose(safe, out var safeScale, out _, out var safeTrans));
        Assert.Equal(Vector3.One, safeScale);
        Assert.Equal(new Vector3(5f, 6f, 7f), safeTrans);

        var badNode = new NifNode
        {
            Block = 0, Type = "NiNode", Name = "Root", ParentIndex = -1, ChildBlocks = Array.Empty<int>(),
            Children = Array.Empty<NifNode?>(), Translation = Vector3.Zero, Rotation = new[] { float.NaN, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f }, Scale = 1f,
        };
        Assert.Equal(Quaternion.Identity, NifRoot.From(badNode).Rotation);
        var nifRest = new NifRoot("Root", Vector3.Zero, Quaternion.Identity);
        Assert.Equal(Quaternion.Identity, RootPoseTrack.Delta(nifRest, Vector3.Zero, new Quaternion(0, 0, 0, 0)).Rotation);
        var seq = new NifAnimSequenceInfo
        {
            Block = 0, Name = "Walk", Weight = 1f, TextKeysRef = -1, Cycle = 0, Frequency = 1f,
            StartTime = 0f, StopTime = 1f, ManagerRef = -1, AccumRoot = "", Controlled = Array.Empty<NifAnimControlled>(),
        };
        var rootPose = new[] { new NifAnimPoseInfo { NodeName = "Root", Translation = Vector3.Zero, Rotation = new Vector4(1f, 0f, 0f, 0f), Scale = 1f } };
        Assert.Null(RootPoseTrack.From(seq, nifRest, _ => rootPose, 0f));
        Assert.Null(RootPoseTrack.From(seq, nifRest, _ => rootPose, float.NaN));
        Assert.Equal(RootPoseTrack.MaxSamples, RootPoseTrack.From(seq, nifRest, _ => rootPose, 1e9f)?.Samples);
    }

    [Fact]
    public void StoryQueue_and_QuestFragments_guard_tokens_and_indices()
    {
        var q1 = new FormKey("Test.esm", 1u);
        var q2 = new FormKey("Test.esm", 2u);
        var tree = new StoryManagerTree(
            new[] { StoryTreeNode.Event(1u, new[] { 1 }), StoryTreeNode.Quest(new[] { new StoryQuestEntry(q1, null), new StoryQuestEntry(q2, null) }) },
            new[] { 0 });
        var queue = new StoryEventQueue();
        Assert.True(queue.Enqueue(tree, 1u, "OnStory", Array.Empty<PapyrusValue>(), new StoryDispatchContext((_, _) => RuleVerdict.True, _ => false, () => 0, quest => quest == q2), token: 99));
        var completions = new List<(long Token, bool Started)>();
        queue.Drain(q => q == q2.ToString(), (_, _, _) => { }, (tok, ok) => completions.Add((tok, ok)));
        Assert.Equal((99L, true), Assert.Single(completions));
        Assert.True(queue.Enqueue(tree, 1u, "OnStory", Array.Empty<PapyrusValue>(), new StoryDispatchContext((_, _) => RuleVerdict.True, _ => false, () => 0), token: 77));
        Assert.Equal(new[] { 77L }, queue.Clear());

        var qsm = new QuestStateMachine(MakeGate());
        var frag = new QueuedFragment("q1", 10, 0, "S", "F");
        qsm.PrependQueuedFragments(new[] { frag }, -3);
        qsm.DropFirstQueued(-5);
        Assert.Single(qsm.TakeQueuedFragments());
    }

    [Fact]
    public void FurnitureExit_TimeSkip_SceneResume_and_FaceEmotionBlend_guard_state_and_nan()
    {
        var states = new ActorFurnitureStates();
        Assert.True(states.TryEnter("actor1", new FurniturePlacement("furn1", 0, FurnitureAnimType.Sit, new FurnitureClipSet(null, null, "   ", null))));
        Assert.True(states.TryExit("actor1"));
        Assert.Equal(FurnitureActorState.None, states.StateOf("actor1"));

        var cal = new GameCalendar(new DateOnly(2287, 10, 23), 10.0, 20.0);
        var skip = new TimeSkip(cal, new EventRegistrations(), new EmptyHost());
        cal.Moved += _ => skip.Interrupt();
        Assert.Null(skip.Begin(TimeSkipKind.Wait, 1.0));
        Assert.False(skip.Step(1.0));
        Assert.Null(skip.Active);

        var sceneRuntime = new SceneRuntime(_ => null, new MinimalSceneWorld());
        sceneRuntime.Tick(1.0);
        sceneRuntime.Tick(double.NaN);
        sceneRuntime.Tick(-1.0);
        Assert.Equal(1.0, sceneRuntime.Now);
        var resume = new SceneResumeQueue();
        resume.Enqueue(new[] { new SceneRunState("000001:Test.esm", 0), new SceneRunState("000001:test.esm", 0) });
        Assert.Equal(1, resume.Pending);
        Assert.Equal(0, resume.Tick(double.NaN, sceneRuntime).resumed);
        Assert.Equal(1, resume.Pending);

        Assert.False(FaceEmotionBlend.Matches(null, FaceEmotion.Happy));
        var bad = new FaceEmotionBlend(FaceEmotion.Happy, float.NaN, FaceEmotion.Neutral, 0f);
        Assert.Equal(0f, bad.WeightFor("Smile"));
        Span<float> nanWeights = stackalloc float[] { float.NaN };
        var good = new FaceEmotionBlend(FaceEmotion.Happy, 0.5f, FaceEmotion.Neutral, 0f);
        Assert.Equal(1, good.ApplyTo(new[] { "Smile" }, nanWeights));
        Assert.Equal(0.5f, nanWeights[0], 4);
    }
}
