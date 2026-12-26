using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services.Cloth;

namespace OpenCommonwealth;

public partial class ActorClothHair : Node
{
    public const string NodeName = "ActorClothHair";

    private const double MaxActiveDistanceSq = 35.0 * 35.0;

    private Skeleton3D? _skeleton;
    private Node3D? _puppet;
    private ClothHairCalibration? _calibration;
    private ClothChain[] _chains = [];
    private ClothChainState[] _states = [];
    private ClothChainBatchBridge? _nativeBatch;
    private int[][] _boneIndices = [];
    private ClothVec3[][] _previousAnimated = [];
    private Quaternion?[][] _lastAppliedLocalRotations = [];
    private Quaternion?[][] _lastAnimatedLocalRotations = [];
    private List<ClothVec3>[] _animatedScratch = [];
    private List<Vector3>[] _animatedLocalScratch = [];
    private List<ClothVec3>[] _velocityScratch = [];
    private readonly List<ClothCapsule> _capsuleScratch = [];
    private ulong _lastIdleAdvanceCount = ulong.MaxValue;
    private int _puppetSeed;
    private bool _awaitingRecords;
    private readonly ClothWindBridge _wind = new();

    public bool IsActive => _calibration is not null && _states.Length > 0;

    public static ActorClothHair? Attach(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        if (puppet.GetNodeOrNull<ActorClothHair>(NodeName) is { } existing) return existing;
        var node = new ActorClothHair { Name = NodeName };
        puppet.AddChild(node);
        node.Capture(puppet);
        return node;
    }

    public static ActorClothHair? Of(Node puppet) =>
        GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<ActorClothHair>(NodeName) : null;

    public static void RefreshFor(Node? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        Of(puppet)?.Refresh();
    }

    public void Refresh()
    {
        if (_puppet is null || !GodotObject.IsInstanceValid(_puppet)) return;
        _skeleton = FindFirstSkeleton(_puppet);
        ResolveFromServices();
    }

    public void Configure(ClothHairCalibration? calibration, ClothChain[]? chains)
    {
        _nativeBatch?.Dispose();
        _calibration = calibration;
        _chains = chains ?? [];
        _states = [];
        _nativeBatch = null;
        _boneIndices = [];
        _previousAnimated = [];
        _lastAppliedLocalRotations = [];
        _lastAnimatedLocalRotations = [];
        _animatedScratch = [];
        _animatedLocalScratch = [];
        _velocityScratch = [];
        _capsuleScratch.Clear();
        _lastIdleAdvanceCount = ulong.MaxValue;
        if (_skeleton is null || calibration is null || _chains.Length == 0)
        {
            SetProcessActive(false);
            return;
        }
        BuildStates();
    }

    public override void _EnterTree()
    {
        _nativeBatch ??= ClothChainBatchBridge.Create(_states);
        SetProcess(_awaitingRecords || _states.Length > 0);
    }

    public override void _Ready() => SetProcess(_awaitingRecords || _states.Length > 0);

    public override void _ExitTree()
    {
        _nativeBatch?.Dispose();
        _nativeBatch = null;
    }

    private void Capture(Node3D puppet)
    {
        _puppet = puppet;
        _puppetSeed = (int)NpcPuppetMeta.SeedFor(puppet.Name.ToString());
        _skeleton = FindFirstSkeleton(puppet);
        ResolveFromServices();
    }

    private static Skeleton3D? FindFirstSkeleton(Node node)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is Skeleton3D skel) return skel;
            if (child is MeshInstance3D or StaticBody3D or CollisionShape3D or Light3D or Marker3D) continue;
            if (FindFirstSkeleton(child) is { } nested) return nested;
        }
        return null;
    }

    private void ResolveFromServices()
    {
        if (_puppet is null || _skeleton is null) return;
        if (_puppet.HasMeta(PlayerRigBakerMain.PartsMeta))
        {
            _awaitingRecords = !PlaySessionServices.ClothRecordsReady;
            if (_awaitingRecords)
            {
                SetProcessActive(true);
                return;
            }
            var parts = _puppet.GetMeta(PlayerRigBakerMain.PartsMeta).AsString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var (calibration, chains) = PlaySessionServices.PlayerCloth(parts);
            Configure(calibration, chains);
            return;
        }
        var presentation = ScriptRuntimeAccess.Of(_puppet)?.Session?.Services?.ActorPresentation;
        if (presentation is null) return;
        string refKey = _puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        string baseKey = NpcPuppetMeta.BaseKeyOf(_puppet);
        string npcKey = _puppet.HasMeta(NpcPuppetMeta.ResolvedMeta)
            ? _puppet.GetMeta(NpcPuppetMeta.ResolvedMeta).AsString()
            : baseKey;
        Configure(presentation.ClothHairFor(refKey, npcKey, refKey),
            presentation.ChainsFor(refKey, npcKey, refKey));
    }

    private void BuildStates()
    {
        if (_skeleton is null || _calibration is null) return;
        var states = new List<ClothChainState>();
        var indices = new List<int[]>();
        var previous = new List<ClothVec3[]>();
        foreach (var chain in _chains)
        {
            var bones = ResolveBones(chain);
            if (bones is null) continue;
            var positions = AnimatedPositions(bones);
            states.Add(new ClothChainState(chain, positions));
            indices.Add(bones);
            previous.Add(positions.ToArray());
        }
        _states = states.ToArray();
        _nativeBatch = IsInsideTree() ? ClothChainBatchBridge.Create(_states) : null;
        _boneIndices = indices.ToArray();
        _previousAnimated = previous.ToArray();
        _lastAppliedLocalRotations = new Quaternion?[_states.Length][];
        _lastAnimatedLocalRotations = new Quaternion?[_states.Length][];
        _animatedScratch = new List<ClothVec3>[_states.Length];
        _animatedLocalScratch = new List<Vector3>[_states.Length];
        _velocityScratch = new List<ClothVec3>[_states.Length];
        _lastIdleAdvanceCount = ulong.MaxValue;
        for (int c = 0; c < _states.Length; c++)
        {
            int len = _boneIndices[c].Length;
            _lastAppliedLocalRotations[c] = new Quaternion?[len];
            _lastAnimatedLocalRotations[c] = new Quaternion?[len];
            _animatedScratch[c] = new List<ClothVec3>(len);
            _animatedLocalScratch[c] = new List<Vector3>(len);
            _velocityScratch[c] = new List<ClothVec3>(len);
        }
        SetProcessActive(_states.Length > 0);
    }

    private void SetProcessActive(bool active)
    {
        if (IsInsideTree()) SetProcess(active);
    }

    private int[]? ResolveBones(ClothChain chain)
    {
        if (_skeleton is null) return null;
        var result = new int[chain.BoneNames.Length];
        for (int i = 0; i < result.Length; i++)
        {
            int bone = _skeleton.FindBone(chain.BoneNames[i]);
            if (bone < 0) return null;
            result[i] = bone;
        }
        return result;
    }

    public override void _Process(double delta)
    {
        if (_awaitingRecords)
        {
            if (PlaySessionServices.ClothRecordsReady) ResolveFromServices();
            return;
        }
        if (_skeleton is null || _calibration is null || _states.Length == 0) return;
        if (!GodotObject.IsInstanceValid(_skeleton)) return;
        StepFrame(delta);
    }

    private const double MinStepInterval = 1.0 / 60.0;
    private double _stepAccum;
    private double _sampleElapsed;
    private bool _skippedLastFrame;

    private bool ShouldSkipFrame()
    {
        if (_puppet is null || !GodotObject.IsInstanceValid(_puppet)) return false;
        if (!_puppet.IsVisibleInTree() || NpcCrowdBudget.TierOf(_puppet) != CrowdTier.Animated) return true;
        var cam = GetViewport()?.GetCamera3D();
        return cam is not null && GodotObject.IsInstanceValid(cam)
            && _puppet.GlobalPosition.DistanceSquaredTo(cam.GlobalPosition) > MaxActiveDistanceSq;
    }

    private bool TryConsumeStepInterval(double delta, out double safeDelta, out double sampleDelta)
    {
        safeDelta = 0.0;
        sampleDelta = 0.0;
        double clampedFrame = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (clampedFrame <= 0.0) return false;
        _stepAccum += clampedFrame;
        _sampleElapsed += double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;
        if (_stepAccum < MinStepInterval) return false;
        safeDelta = _stepAccum >= 2.0 * MinStepInterval
            ? OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(_stepAccum)
            : MinStepInterval;
        _stepAccum = Math.Max(0.0, _stepAccum - safeDelta);
        sampleDelta = _sampleElapsed;
        _sampleElapsed = 0.0;
        return safeDelta > 0.0;
    }

    private void StepFrame(double delta)
    {
        if (_skeleton is null || _calibration is null) return;
        if (ShouldSkipFrame())
        {
            _skippedLastFrame = true;
            _stepAccum = 0.0;
            _sampleElapsed = 0.0;
            return;
        }
        if (!TryConsumeStepInterval(delta, out double safeDelta, out double sampleDelta)) return;
        if (_skippedLastFrame)
        {
            _skippedLastFrame = false;
            _lastIdleAdvanceCount = ulong.MaxValue;
            for (int c = 0; c < _previousAnimated.Length; c++)
                _previousAnimated[c] = Array.Empty<ClothVec3>();
        }
        _wind.AdvanceTime(safeDelta);
        var origin = _puppet is not null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalPosition : Vector3.Zero;
        if (!origin.IsFinite()) return;
        var (steps, stepDt) = OpenCommonwealth.Core.SimulationTickClamp.ComputeSubsteps(safeDelta);
        if (steps <= 0) return;
        Transform3D skeletonWorld = _skeleton.GlobalTransform;
        SampleAndSimulateChains(skeletonWorld, safeDelta, sampleDelta, steps, stepDt);
        ApplyPoses(skeletonWorld.AffineInverse());
    }

    private void SampleAndSimulateChains(in Transform3D skeletonWorld, double safeDelta, double sampleDelta, int steps, float stepDt)
    {
        if (_calibration is null) return;
        var windState = _wind.Sample(GetTree(), safeDelta, _puppetSeed);
        var gravity = ClothVec3.Gravity * _calibration.GravityScale;
        float frameDt = (float)(sampleDelta > 0.0 ? sampleDelta : safeDelta);
        bool resamplePose = ShouldResampleAnimatedPose();
        for (int c = 0; c < _states.Length; c++)
        {
            FillAnimatedPositions(c, skeletonWorld, _boneIndices[c], _animatedScratch[c], resamplePose);
            FillParentVelocities(c, _animatedScratch[c], frameDt, _velocityScratch[c]);
        }
        FillBodyCapsules(skeletonWorld, _capsuleScratch);
        float damping = _calibration.VelocityDampingPerSecond;
        bool useNative = _nativeBatch is not null && (_capsuleScratch.Count == 0 || _nativeBatch.SupportsCapsules);
        if (useNative && _nativeBatch!.TryStep(_states, _animatedScratch, _velocityScratch, gravity, windState, (steps, stepDt, damping), _capsuleScratch) == false)
        {
            GD.PushWarning("Native cloth batch rejected its output; using managed simulation.");
            _nativeBatch.Dispose();
            _nativeBatch = null;
            useNative = false;
        }
        if (!useNative)
        {
            for (int s = 0; s < steps; s++)
                for (int c = 0; c < _states.Length; c++)
                    _states[c].Step(_animatedScratch[c], _velocityScratch[c], gravity, windState,
                        _capsuleScratch, stepDt, damping);
        }
        StorePreviousAnimated();
    }

    private void FillBodyCapsules(in Transform3D skeletonWorld, List<ClothCapsule> result)
    {
        result.Clear();
        if (_skeleton is null) return;
        TryAddBoneCapsule(skeletonWorld, "HEAD", "Head_skin", 0.115f, 0.15f, result);
        TryAddSegmentCapsule(skeletonWorld, "Neck", "HEAD", 0.065f, 0.2f, result);
        TryAddSegmentCapsule(skeletonWorld, "SPINE2", "Neck", 0.145f, 0.25f, result);
        TryAddSegmentCapsule(skeletonWorld, "Pelvis", "SPINE2", 0.135f, 0.25f, result);
        TryAddSegmentCapsule(skeletonWorld, "LArm_UpperArm", "LArm_ForeArm1", 0.055f, 0.2f, result);
        TryAddSegmentCapsule(skeletonWorld, "RArm_UpperArm", "RArm_ForeArm1", 0.055f, 0.2f, result);
        TryAddSegmentCapsule(skeletonWorld, "LLeg_Thigh", "LLeg_Calf", 0.075f, 0.2f, result);
        TryAddSegmentCapsule(skeletonWorld, "RLeg_Thigh", "RLeg_Calf", 0.075f, 0.2f, result);
    }

    private void TryAddBoneCapsule(in Transform3D skeletonWorld, string boneName, string altBoneName, float radius, float friction, List<ClothCapsule> result)
    {
        if (_skeleton is null) return;
        int bone = _skeleton.FindBone(boneName);
        if (bone < 0) bone = _skeleton.FindBone(altBoneName);
        if (bone < 0) return;
        var origin = skeletonWorld * _skeleton.GetBoneGlobalPose(bone).Origin;
        var up = (skeletonWorld.Basis * _skeleton.GetBoneGlobalPose(bone).Basis.Y).Normalized();
        if (!origin.IsFinite() || !up.IsFinite()) return;
        result.Add(new ClothCapsule(ToCloth(origin), ToCloth(origin + up * 0.10f), radius, friction));
    }

    private void TryAddSegmentCapsule(in Transform3D skeletonWorld, string startBone, string endBone, float radius, float friction, List<ClothCapsule> result)
    {
        if (_skeleton is null) return;
        int aIdx = _skeleton.FindBone(startBone);
        int bIdx = _skeleton.FindBone(endBone);
        if (aIdx < 0 || bIdx < 0) return;
        var a = skeletonWorld * _skeleton.GetBoneGlobalPose(aIdx).Origin;
        var b = skeletonWorld * _skeleton.GetBoneGlobalPose(bIdx).Origin;
        if (!a.IsFinite() || !b.IsFinite()) return;
        result.Add(new ClothCapsule(ToCloth(a), ToCloth(b), radius, friction));
    }

    private void StorePreviousAnimated()
    {
        for (int c = 0; c < _states.Length; c++)
        {
            var anim = _animatedScratch[c];
            var prev = _previousAnimated[c];
            if (prev.Length != anim.Count)
                _previousAnimated[c] = prev = new ClothVec3[anim.Count];
            for (int i = 0; i < anim.Count; i++)
                prev[i] = anim[i];
        }
    }

    private void FillParentVelocities(int chainIndex, List<ClothVec3> animated, float dt, List<ClothVec3> result)
    {
        result.Clear();
        var previous = chainIndex < _previousAnimated.Length ? _previousAnimated[chainIndex] : [];
        float invDt = OpenCommonwealth.Core.SimulationTickClamp.SafeInverseDelta(dt);
        for (int i = 0; i < animated.Count; i++)
        {
            if (i >= previous.Length)
            {
                result.Add(ClothVec3.Zero);
                continue;
            }
            result.Add((animated[i] - previous[i]) * invDt);
        }
    }

    private bool ShouldResampleAnimatedPose()
    {
        if (_puppet is null || !GodotObject.IsInstanceValid(_puppet)) return true;
        if (_puppet.GetNodeOrNull<ActorIdlePlayback>(ActorIdlePlayback.NodeName) is { Active: true }
            || _puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { State: not OpenCommonwealth.Services.FurnitureState.None })
        {
            _lastIdleAdvanceCount = ulong.MaxValue;
            return true;
        }
        if (!NpcTickDispatcher.TryGetIdleAdvanceCount(_puppet.GetInstanceId(), out ulong count))
        {
            _lastIdleAdvanceCount = ulong.MaxValue;
            return true;
        }
        if (count == _lastIdleAdvanceCount) return false;
        _lastIdleAdvanceCount = count;
        return true;
    }

    private void FillAnimatedPositions(int chainIndex, in Transform3D skeletonWorld, int[] bones, List<ClothVec3> result, bool resamplePose)
    {
        result.Clear();
        if (_skeleton is null) return;
        var localCache = _animatedLocalScratch[chainIndex];
        var lastApplied = chainIndex < _lastAppliedLocalRotations.Length ? _lastAppliedLocalRotations[chainIndex] : [];
        var lastAnimated = chainIndex < _lastAnimatedLocalRotations.Length ? _lastAnimatedLocalRotations[chainIndex] : [];
        bool canReuseAll = localCache.Count == bones.Length;
        if (resamplePose || !canReuseAll)
        {
            if (localCache.Count != bones.Length)
            {
                localCache.Clear();
                for (int i = 0; i < bones.Length; i++)
                    localCache.Add(Vector3.Zero);
            }
            Transform3D unclothedGlobal = Transform3D.Identity;
            bool ancestorOverwritten = false;
            for (int i = 0; i < bones.Length; i++)
            {
                int bone = bones[i];
                var currentLocalRot = _skeleton.GetBonePoseRotation(bone);
                bool selfOverwritten = i < lastApplied.Length
                    && lastApplied[i] is { } written
                    && Math.Abs(currentLocalRot.Dot(written)) > 0.9999f;
                Quaternion animLocalRot;
                if (!selfOverwritten)
                {
                    animLocalRot = currentLocalRot;
                    if (i < lastAnimated.Length) lastAnimated[i] = currentLocalRot;
                }
                else
                {
                    animLocalRot = (i < lastAnimated.Length ? lastAnimated[i] : null)
                        ?? _skeleton.GetBoneRest(bone).Basis.GetRotationQuaternion();
                }

                var localPose = _skeleton.GetBonePose(bone);
                var animLocal = new Transform3D(new Basis(animLocalRot).ScaledLocal(localPose.Basis.Scale), localPose.Origin);
                bool followsChainParent = i > 0 && _skeleton.GetBoneParent(bone) == bones[i - 1];
                if (ancestorOverwritten && followsChainParent)
                {
                    unclothedGlobal *= animLocal;
                }
                else
                {
                    int parentIdx = _skeleton.GetBoneParent(bone);
                    var parentGlobal = parentIdx < 0 ? Transform3D.Identity : _skeleton.GetBoneGlobalPose(parentIdx);
                    unclothedGlobal = parentGlobal * animLocal;
                    ancestorOverwritten = false;
                }
                localCache[i] = unclothedGlobal.Origin;
                ancestorOverwritten |= selfOverwritten;
            }
        }
        for (int i = 0; i < localCache.Count; i++)
            result.Add(ToCloth(skeletonWorld * localCache[i]));
    }

    private void FillAnimatedPositions(in Transform3D skeletonWorld, int[] bones, List<ClothVec3> result)
    {
        result.Clear();
        if (_skeleton is null) return;
        for (int i = 0; i < bones.Length; i++)
            result.Add(ToCloth(skeletonWorld * _skeleton.GetBoneGlobalPose(bones[i]).Origin));
    }

    private List<ClothVec3> AnimatedPositions(int[] bones)
    {
        var result = new List<ClothVec3>(bones.Length);
        if (_skeleton is null) return result;
        FillAnimatedPositions(_skeleton.GlobalTransform, bones, result);
        return result;
    }

    private void ApplyPoses(in Transform3D skeletonInv)
    {
        for (int c = 0; c < _states.Length; c++)
            ApplyChain(c, skeletonInv);
    }

    private void ApplyChain(int index, in Transform3D skeletonInv)
    {
        if (_skeleton is null) return;
        var bones = _boneIndices[index];
        var state = _states[index];
        for (int i = 1; i < bones.Length && i < state.Positions.Length; i++)
            ApplyBone(index, bones, i, state.Positions[i], skeletonInv);
    }

    private void ApplyBone(int chainIndex, int[] bones, int index, ClothVec3 targetWorld, in Transform3D skeletonInv)
    {
        if (_skeleton is null || index <= 0 || index >= bones.Length) return;
        if (chainIndex < 0 || chainIndex >= _states.Length) return;
        int bone = bones[index - 1];
        int child = bones[index];
        var parentGlobal = _skeleton.GetBoneGlobalPose(bone);
        if (Math.Abs(parentGlobal.Basis.Determinant()) < 1e-6) return;
        Vector3 childOrigin = _skeleton.GetBoneGlobalPose(child).Origin;
        Vector3 currentDirection = childOrigin - parentGlobal.Origin;
        Vector3 targetSkeleton = skeletonInv * ToGodot(targetWorld);
        Vector3 desiredDirection = targetSkeleton - parentGlobal.Origin;
        if (!double.IsFinite(desiredDirection.X) || !double.IsFinite(desiredDirection.Y) || !double.IsFinite(desiredDirection.Z)) return;
        if (desiredDirection.LengthSquared() < 1e-10) return;
        if (currentDirection.LengthSquared() < 1e-10) return;
        Quaternion delta = RotationFromTo(currentDirection.Normalized(), desiredDirection.Normalized());
        float blend = BlendFor(_states[chainIndex].Chain, index);
        Quaternion blendedDelta = Quaternion.Identity.Slerp(delta, blend);
        int grandparent = _skeleton.GetBoneParent(bone);
        var grandparentRotation = grandparent < 0
            ? Quaternion.Identity
            : _skeleton.GetBoneGlobalPose(grandparent).Basis.GetRotationQuaternion();
        var boneRotation = parentGlobal.Basis.GetRotationQuaternion();
        var composed = (grandparentRotation.Inverse() * blendedDelta * boneRotation).Normalized();
        var currentLocal = _skeleton.GetBonePoseRotation(bone);
        if (Math.Abs(currentLocal.Dot(composed)) > 0.99999f) return;
        if (chainIndex < _lastAnimatedLocalRotations.Length && index - 1 < _lastAnimatedLocalRotations[chainIndex].Length)
        {
            var prevApplied = chainIndex < _lastAppliedLocalRotations.Length && index - 1 < _lastAppliedLocalRotations[chainIndex].Length
                ? _lastAppliedLocalRotations[chainIndex][index - 1]
                : null;
            if (prevApplied is not { } written || Math.Abs(currentLocal.Dot(written)) <= 0.9999f)
                _lastAnimatedLocalRotations[chainIndex][index - 1] = currentLocal;
        }
        _skeleton.SetBonePoseRotation(bone, composed);
        if (chainIndex < _lastAppliedLocalRotations.Length && index - 1 < _lastAppliedLocalRotations[chainIndex].Length)
            _lastAppliedLocalRotations[chainIndex][index - 1] = composed;
    }

    private float BlendFor(ClothChain chain, int index)
    {
        if (index <= 0 || index - 1 >= chain.Links.Length) return 1f;
        float blend = chain.Links[index - 1].BlendWeight;
        return float.IsFinite(blend) ? Math.Clamp(blend, 0f, 1f) : 0f;
    }

    private static Quaternion RotationFromTo(Vector3 from, Vector3 to)
    {
        float dot = (float)Math.Clamp(from.Dot(to), -1f, 1f);
        if (dot > 0.9995f) return Quaternion.Identity;
        if (dot < -0.9995f)
        {
            Vector3 axis = Math.Abs(from.Y) < 0.9f
                ? from.Cross(Vector3.Up).Normalized()
                : from.Cross(Vector3.Right).Normalized();
            return axis.LengthSquared() < 0.5f ? Quaternion.Identity : new Quaternion(axis, MathF.PI);
        }
        Vector3 cross = from.Cross(to);
        return new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot).Normalized();
    }

    private static ClothVec3 ToCloth(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Vector3 ToGodot(ClothVec3 v) => new(v.X, v.Y, v.Z);
}
