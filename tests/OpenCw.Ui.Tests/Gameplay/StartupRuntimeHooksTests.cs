using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

namespace OpenCommonwealth.Ui.Tests;

public sealed class StartupRuntimeHooksTests
{
    [Fact]
    public void ChangeImageSpaceAppliesCrossFadeRemovesSpecificAndRemovesCrossFade()
    {
        var blender = new ImageSpaceModifierBlender();

        StartupImageSpaceDispatch.Change(blender, "00010001:Fallout4.esm", active: true, seconds: 2.0);
        Assert.Equal("00010001:Fallout4.esm", blender.CurrentCrossFade);
        Assert.True(blender.IsActive("00010001:Fallout4.esm"));

        blender.Tick(1.0);
        Assert.Equal(0.5, blender.CrossFadeWeight, 6);

        StartupImageSpaceDispatch.Change(blender, null, active: false, seconds: 2.0);
        Assert.True(blender.IsCrossFadeRemoving);
        blender.Tick(2.0);
        Assert.False(blender.IsActive("00010001:Fallout4.esm"));

        blender.Apply("00010002:Fallout4.esm", 1.0);
        Assert.True(blender.IsActive("00010002:Fallout4.esm"));
        StartupImageSpaceDispatch.Change(blender, "00010002:Fallout4.esm", active: false, seconds: 0.0);
        Assert.False(blender.IsActive("00010002:Fallout4.esm"));
    }

    [Fact]
    public void ChangeImageSpaceIgnoresBlankKeysAndSanitizesDuration()
    {
        var blender = new ImageSpaceModifierBlender();
        StartupImageSpaceDispatch.Change(blender, "   ", active: true, seconds: 1.0);
        StartupImageSpaceDispatch.Change(blender, "", active: false, seconds: 1.0);
        Assert.Equal(0, blender.ActiveCount);

        StartupImageSpaceDispatch.Change(blender, "00010003:Fallout4.esm", active: true, seconds: double.NaN);
        Assert.Equal("00010003:Fallout4.esm", blender.CurrentCrossFade);
        Assert.Equal(1.0, blender.CrossFadeWeight, 6);
    }

    [Fact]
    public void PopImageSpaceReplacesOrRemovesModifierWithStrength()
    {
        var blender = new ImageSpaceModifierBlender();
        blender.Apply("00020001:Fallout4.esm", 1.0);

        StartupImageSpaceDispatch.Pop(blender, "00020001:Fallout4.esm", "00020002:Fallout4.esm", 0.75);
        Assert.False(blender.IsActive("00020001:Fallout4.esm"));
        Assert.True(blender.IsActive("00020002:Fallout4.esm"));
        Assert.Equal(0.75, blender.WeightOf("00020002:Fallout4.esm"), 6);

        StartupImageSpaceDispatch.Pop(blender, "00020002:Fallout4.esm", null, 1.0);
        Assert.False(blender.IsActive("00020002:Fallout4.esm"));
        Assert.Equal(0, blender.ActiveCount);

        StartupImageSpaceDispatch.Pop(blender, "  ", "00020003:Fallout4.esm", 1.0);
        Assert.Equal(0, blender.ActiveCount);
    }

    [Fact]
    public void PreloadPlannerBuildsInteriorAndExteriorPlansAndOrdersExteriorRingCenterFirst()
    {
        var interior = StartupPreloadPlanner.Plan("000012ab:Fallout4.esm", "0001A2B3:Fallout4.esm", isInterior: true, null);
        Assert.Equal("000012AB:Fallout4.esm", interior.ReferenceKey);
        Assert.Equal("0001A2B3:Fallout4.esm", interior.CellKey);
        Assert.True(interior.IsInterior);
        Assert.False(interior.HasCoordinates);

        var exterior = StartupPreloadPlanner.Plan("000012ab:Fallout4.esm", "0000DD00:Fallout4.esm", isInterior: false, (10.0, 2.0, -20.0));
        Assert.False(exterior.IsInterior);
        Assert.True(exterior.HasCoordinates);
        Assert.Equal(10.0, exterior.X);

        var ring = StartupPreloadPlanner.ExteriorRing(-3, 5, radius: 1);
        Assert.Equal(9, ring.Count);
        Assert.Equal((-3, 5), ring[0]);
        Assert.Equal(9, ring.Distinct().Count());
        Assert.All(ring.Skip(1).Take(4), c => Assert.Equal(1, Math.Abs(c.X + 3) + Math.Abs(c.Y - 5)));

        var single = StartupPreloadPlanner.ExteriorRing(2, -4, radius: 0);
        Assert.Equal([(2, -4)], single);
    }

    [Fact]
    public void PreloadExecuteNotifiesWorldMutationAndDispatchesScenePreload()
    {
        var world = new WorldQueryService();
        world.RegisterCell("00050000:Fallout4.esm");
        world.RegisterReference("00050001:Fallout4.esm", new WorldQueryService.ReferenceState(
            "00050000:Fallout4.esm", "00050010:Fallout4.esm", EngineTransform.Identity, true, IsLoaded: false));
        world.RegisterReference("00050002:Fallout4.esm", new WorldQueryService.ReferenceState(
            "00050000:Fallout4.esm", "00050011:Fallout4.esm", EngineTransform.Identity, true, IsLoaded: false));
        var mutation = new WorldMutationService(world);
        var preloaded = new List<PreloadTargetPlan>();

        Assert.False(StartupPreloadPlanner.Execute("  ", mutation.PreloadTargetArea, _ => null, preloaded.Add));

        bool ok = StartupPreloadPlanner.Execute(
            "00050001:Fallout4.esm",
            mutation.PreloadTargetArea,
            key => StartupPreloadPlanner.Plan(key, "00050000:Fallout4.esm", false, (1.0, 2.0, 3.0)),
            preloaded.Add);

        Assert.True(ok);
        Assert.Single(preloaded);
        Assert.True(world.IsReferenceLoaded("00050001:Fallout4.esm"));
        Assert.True(world.IsReferenceLoaded("00050002:Fallout4.esm"));

        Assert.False(StartupPreloadPlanner.Execute("00059999:Fallout4.esm", mutation.PreloadTargetArea, _ => null, preloaded.Add));
        Assert.Single(preloaded);
    }

    [Fact]
    public void DirectLosEvaluatorHandlesClearTargetObstructionUnloadedAndSelf()
    {
        var viewer = new LosSubject("00000014:Fallout4.esm", new LosPoint(0, 0, 0), IsActor: true, IsInMemory: true);
        var target = new LosSubject("00030001:Fallout4.esm", new LosPoint(10, 0, 0), IsActor: true, IsInMemory: true);
        var unloaded = target with { IsInMemory = false };

        Assert.False(DirectLosEvaluator.Evaluate(null, target, "", "", (_, _) => null, (_, _) => LosHitKind.Clear));
        Assert.False(DirectLosEvaluator.Evaluate(viewer, null, "", "", (_, _) => null, (_, _) => LosHitKind.Clear));
        Assert.False(DirectLosEvaluator.Evaluate(viewer, unloaded, "", "", (_, _) => null, (_, _) => LosHitKind.Clear));

        bool rayCalled = false;
        Assert.True(DirectLosEvaluator.Evaluate(viewer, viewer, "", "", (_, _) => null, (_, _) =>
        {
            rayCalled = true;
            return LosHitKind.Obstruction;
        }));
        Assert.False(rayCalled);

        Assert.True(DirectLosEvaluator.Evaluate(viewer, target, "", "", (_, _) => null, (_, _) => LosHitKind.Clear));
        Assert.True(DirectLosEvaluator.Evaluate(viewer, target, "", "", (_, _) => null, (_, _) => LosHitKind.Target));
        Assert.False(DirectLosEvaluator.Evaluate(viewer, target, "", "", (_, _) => null, (_, _) => LosHitKind.Obstruction));
    }

    [Fact]
    public void DirectLosEvaluatorAppliesActorOffsetsNamedNodesAndCoincidentShortCircuit()
    {
        var actorViewer = new LosSubject("00000014:Fallout4.esm", new LosPoint(0, 1, 0), IsActor: true, IsInMemory: true);
        var propTarget = new LosSubject("00040001:Fallout4.esm", new LosPoint(5, 2, 0), IsActor: false, IsInMemory: true);
        LosPoint capturedFrom = default;
        LosPoint capturedTo = default;

        bool seen = DirectLosEvaluator.Evaluate(actorViewer, propTarget, "", "", (_, _) => null, (from, to) =>
        {
            capturedFrom = from;
            capturedTo = to;
            return LosHitKind.Clear;
        });

        Assert.True(seen);
        Assert.Equal(1.0 + DirectLosEvaluator.ActorEyeHeight, capturedFrom.Y, 6);
        Assert.Equal(2.0, capturedTo.Y, 6);

        DirectLosEvaluator.Evaluate(
            actorViewer,
            propTarget,
            "HEAD",
            "TargetNode",
            (key, node) => (key, node) switch
            {
                ("00000014:Fallout4.esm", "HEAD") => new LosPoint(0, 2.75, 0),
                ("00040001:Fallout4.esm", "TargetNode") => new LosPoint(5, 3.5, 0),
                _ => null,
            },
            (from, to) =>
            {
                capturedFrom = from;
                capturedTo = to;
                return LosHitKind.Target;
            });

        Assert.Equal(2.75, capturedFrom.Y, 6);
        Assert.Equal(3.5, capturedTo.Y, 6);

        var overlapping = new LosSubject("00040002:Fallout4.esm", new LosPoint(0, 2.6, 0), IsActor: false, IsInMemory: true);
        bool cast = false;
        Assert.True(DirectLosEvaluator.Evaluate(actorViewer, overlapping, "", "", (_, _) => null, (_, _) =>
        {
            cast = true;
            return LosHitKind.Obstruction;
        }));
        Assert.False(cast);
    }

    [Fact]
    public void StartupNativeAdaptersBindAndDispatchAllFourHooksEndToEnd()
    {
        var host = new StubScriptHost();
        var blender = new ImageSpaceModifierBlender();
        var preloaded = new List<string>();
        var losCalls = new List<(string Viewer, string Target, string Src, string Dst)>();
        var callbacks = new FakeStartupNativeHost(
            (key, active, seconds) => StartupImageSpaceDispatch.Change(blender, key, active, seconds),
            (from, to, strength) => StartupImageSpaceDispatch.Pop(blender, from, to, strength),
            reference => preloaded.Add(reference),
            (viewer, target, src, dst) =>
            {
                losCalls.Add((viewer, target, src, dst));
                return src != "BlockedNode";
            });

        var gate = new EvidenceGate(EvidenceRegistry.Load(
            $"{{\"schema\":\"{EvidenceRegistry.SchemaName}\",\"rows\":[{{\"key\":\"{StartupNativeAdapters.SystemKey}\",\"status\":\"ENGINE_POLICY\"}}]}}"));
        var report = new StartupNativeAdapters(host, gate, callbacks).Bind(presentationOwnsImageSpace: false);
        var expectedBound = new HashSet<NativeId>
        {
            new("ObjectReference", "PreloadTargetArea"),
            new("ObjectReference", "HasDirectLOS"),
        };
        foreach (var nativeId in expectedBound)
        {
            var outcome = Assert.Single(report.Natives, n => n.Family.Native == nativeId);
            Assert.Equal(AdapterState.Bound, outcome.State);
        }

        var marker = PapyrusValue.FromObject(new EngineObjectReference("00070001:Fallout4.esm"));
        host.Invoke(new NativeId("ObjectReference", "PreloadTargetArea"), marker, Array.Empty<PapyrusValue>());
        Assert.Equal(["00070001:Fallout4.esm"], preloaded);

        var viewer = PapyrusValue.FromObject(new EngineObjectReference("00000014:Fallout4.esm"));
        var target = PapyrusValue.FromObject(new EngineObjectReference("00070002:Fallout4.esm"));
        var clear = host.Invoke(new NativeId("ObjectReference", "HasDirectLOS"), viewer, [target, PapyrusValue.FromString("HEAD"), PapyrusValue.FromString("TORSO")]);
        Assert.True(clear.Flag);
        var blocked = host.Invoke(new NativeId("ObjectReference", "HasDirectLOS"), viewer, [target, PapyrusValue.FromString("BlockedNode")]);
        Assert.False(blocked.Flag);
        Assert.Equal(2, losCalls.Count);
        Assert.Equal(("00000014:Fallout4.esm", "00070002:Fallout4.esm", "HEAD", "TORSO"), losCalls[0]);
        Assert.Equal(("00000014:Fallout4.esm", "00070002:Fallout4.esm", "BlockedNode", ""), losCalls[1]);
    }

    [Fact]
    public void StampedResourceCacheRefreshesOnStampChangeAndCachesFailuresWithoutRetryStorm()
    {
        var cache = new StampedResourceCache<string>();
        int loadCalls = 0;
        var errors = new List<string>();

        var missing = cache.GetOrLoad(
            "res://world/worldspace.json",
            new PathStamp(false, 0, 0),
            _ => { loadCalls++; return (null, "file not found"); },
            errors.Add);
        Assert.Null(missing);
        Assert.Equal(1, loadCalls);
        Assert.Equal(["file not found"], errors);

        var repeatedMissing = cache.GetOrLoad(
            "res://world/worldspace.json",
            new PathStamp(false, 0, 0),
            _ => { loadCalls++; return (null, "file not found"); },
            errors.Add);
        Assert.Null(repeatedMissing);
        Assert.Equal(1, loadCalls);
        Assert.Single(errors);

        var firstGood = cache.GetOrLoad(
            "res://world/worldspace.json",
            new PathStamp(true, 100, 512),
            _ => { loadCalls++; return ("manifest-v1", null); },
            errors.Add);
        Assert.Equal("manifest-v1", firstGood);
        Assert.Equal(2, loadCalls);

        var hit = cache.GetOrLoad(
            "res://world/worldspace.json",
            new PathStamp(true, 100, 512),
            _ => { loadCalls++; return ("manifest-stale", null); },
            errors.Add);
        Assert.Equal("manifest-v1", hit);
        Assert.Equal(2, loadCalls);

        var regenerated = cache.GetOrLoad(
            "res://world/worldspace.json",
            new PathStamp(true, 200, 640),
            _ => { loadCalls++; return ("manifest-v2", null); },
            errors.Add);
        Assert.Equal("manifest-v2", regenerated);
        Assert.Equal(3, loadCalls);
    }

    private sealed class StubScriptHost : IScriptHost
    {
        private readonly Dictionary<NativeId, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue>> _handlers = new();

        public EvidenceGate Gate => throw new NotSupportedException();
        public ScriptOverrideRegistry? Overrides { get; set; }
        public IReadOnlyList<ScriptInstance> Instances { get; } = [];
        public int WaitingCount => 0;

        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers.TryAdd(native, (_, args) => body(args));

        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers.TryAdd(native, body);

        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers[native] = (_, args) => body(args);

        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers[native] = body;

        public PapyrusValue Invoke(NativeId id, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
            _handlers[id](receiver, arguments);

        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) =>
            throw new NotSupportedException();

        public void Discard(ScriptInstance instance) { }
        public VmResult Initialize(ScriptInstance instance) => throw new NotSupportedException();
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) => throw new NotSupportedException();
        public bool HasScript(string name) => false;
        public bool HasInvalidParentChain(string name) => false;
        public int RunStep(int budget) => 0;
        public bool CompleteLatent(long token, PapyrusValue value) => false;
    }

    private sealed class FakeStartupNativeHost(
        Action<string?, bool, double> changeImageSpace,
        Action<string, string?, double> popImageSpace,
        Action<string> preloadTargetArea,
        Func<string, string, string, string, bool> hasDirectLos) : IStartupNativeHost
    {
        public void Log(string message) { }
        public bool HasDifficulty => false;
        public int Difficulty() => throw new InvalidOperationException();
        public bool HasIsPluginInstalled => false;
        public bool IsPluginInstalled(string name) => throw new InvalidOperationException();
        public bool HasSetPlayerAiDriven => false;
        public void SetPlayerAiDriven(bool driven) => throw new InvalidOperationException();
        public bool HasRequestAutoSave => false;
        public void RequestAutoSave() => throw new InvalidOperationException();
        public bool HasRequestSave => false;
        public void RequestSave() => throw new InvalidOperationException();
        public bool HasIsInMenuMode => false;
        public bool IsInMenuMode() => throw new InvalidOperationException();
        public bool HasStopSoundInstance => false;
        public void StopSoundInstance(int instance) => throw new InvalidOperationException();
        public bool HasSetCamSwitch => false;
        public void SetCamSwitch(string layer, bool enabled) => throw new InvalidOperationException();
        public bool HasSetMusicType => false;
        public void SetMusicType(string music, bool active) => throw new InvalidOperationException();
        public bool HasChangeImageSpace => true;
        public void ChangeImageSpace(string? modifier, bool active, double seconds) => changeImageSpace(modifier, active, seconds);
        public bool HasPopImageSpace => true;
        public void PopImageSpace(string modifier, string? target, double strength) => popImageSpace(modifier, target, strength);
        public bool HasPreloadTargetArea => true;
        public void PreloadTargetArea(string reference) => preloadTargetArea(reference);
        public bool HasSetRadioOn => false;
        public void SetRadioOn(string reference, bool on) => throw new InvalidOperationException();
        public bool HasIsRadioOn => false;
        public bool IsRadioOn(string reference) => throw new InvalidOperationException();
        public bool HasHasDirectLos => true;
        public bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode) => hasDirectLos(viewer, target, sourceNode, targetNode);
        public bool HasIsTalking => false;
        public bool IsTalking(string reference) => throw new InvalidOperationException();
        public bool HasMergeNamingRules => false;
        public void MergeNamingRules(string target, string source) => throw new InvalidOperationException();
    }
}
