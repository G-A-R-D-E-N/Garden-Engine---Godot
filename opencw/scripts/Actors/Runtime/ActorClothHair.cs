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
    private int[][] _boneIndices = [];
    private ClothVec3[][] _previousAnimated = [];
    private List<ClothVec3>[] _animatedScratch = [];
    private List<ClothVec3>[] _velocityScratch = [];
    private int _puppetSeed;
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

    public void Configure(ClothHairCalibration? calibration, ClothChain[]? chains)
    {
        _calibration = calibration;
        _chains = chains ?? [];
        _states = [];
        _boneIndices = [];
        _previousAnimated = [];
        _animatedScratch = [];
        _velocityScratch = [];
        if (_skeleton is null || calibration is null || _chains.Length == 0)
        {
            SetProcessActive(false);
            return;
        }
        BuildStates();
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
        _boneIndices = indices.ToArray();
        _previousAnimated = previous.ToArray();
        _animatedScratch = new List<ClothVec3>[_states.Length];
        _velocityScratch = new List<ClothVec3>[_states.Length];
        for (int c = 0; c < _states.Length; c++)
        {
            int len = _boneIndices[c].Length;
            _animatedScratch[c] = new List<ClothVec3>(len);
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
        if (_skeleton is null || _calibration is null || _states.Length == 0) return;
        if (!GodotObject.IsInstanceValid(_skeleton)) return;
        StepFrame(delta);
    }

    private bool _skippedLastFrame;

    private bool ShouldSkipFrame()
    {
        if (_puppet is null || !GodotObject.IsInstanceValid(_puppet)) return false;
        if (!_puppet.IsVisibleInTree() || NpcCrowdBudget.TierOf(_puppet) != CrowdTier.Animated) return true;
        var cam = GetViewport()?.GetCamera3D();
        return cam is not null && GodotObject.IsInstanceValid(cam)
            && _puppet.GlobalPosition.DistanceSquaredTo(cam.GlobalPosition) > MaxActiveDistanceSq;
    }

    private void StepFrame(double delta)
    {
        if (_skeleton is null || _calibration is null) return;
        if (ShouldSkipFrame())
        {
            _skippedLastFrame = true;
            return;
        }
        if (_skippedLastFrame)
        {
            _skippedLastFrame = false;
            for (int c = 0; c < _previousAnimated.Length; c++)
                _previousAnimated[c] = Array.Empty<ClothVec3>();
        }
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (safeDelta <= 0.0) return;
        _wind.AdvanceTime(safeDelta);
        var origin = _puppet is not null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalPosition : Vector3.Zero;
        if (!origin.IsFinite()) return;
        var windState = _wind.Sample(GetTree(), safeDelta, _puppetSeed);
        var gravity = ClothVec3.Gravity * _calibration.GravityScale;
        var (steps, stepDt) = OpenCommonwealth.Core.SimulationTickClamp.ComputeSubsteps(safeDelta);
        if (steps <= 0) return;
        float frameDt = (float)safeDelta;
        Transform3D skeletonWorld = _skeleton.GlobalTransform;
        for (int c = 0; c < _states.Length; c++)
        {
            FillAnimatedPositions(skeletonWorld, _boneIndices[c], _animatedScratch[c]);
            FillParentVelocities(c, _animatedScratch[c], frameDt, _velocityScratch[c]);
        }
        for (int s = 0; s < steps; s++)
            for (int c = 0; c < _states.Length; c++)
                StepChain(c, _animatedScratch[c], _velocityScratch[c], windState, gravity, stepDt);
        for (int c = 0; c < _states.Length; c++)
        {
            var anim = _animatedScratch[c];
            var prev = _previousAnimated[c];
            if (prev.Length != anim.Count)
                _previousAnimated[c] = prev = new ClothVec3[anim.Count];
            for (int i = 0; i < anim.Count; i++)
                prev[i] = anim[i];
        }
        ApplyPoses(skeletonWorld.AffineInverse());
    }

    private void StepChain(int index, List<ClothVec3> animated, List<ClothVec3> velocities, ClothWindState wind, ClothVec3 gravity, float dt)
    {
        if (_calibration is null) return;
        _states[index].Step(animated, velocities, gravity, wind,
            Array.Empty<ClothCapsule>(), dt, _calibration.VelocityDampingPerSecond);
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
        _skeleton.SetBonePoseRotation(bone, composed);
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
