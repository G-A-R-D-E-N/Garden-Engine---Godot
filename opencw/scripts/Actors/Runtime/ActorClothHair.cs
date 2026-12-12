using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services.Cloth;

namespace OpenCommonwealth;

public partial class ActorClothHair : Node
{
    public const string NodeName = "ActorClothHair";

    private Skeleton3D? _skeleton;
    private Node3D? _puppet;
    private ClothHairCalibration? _calibration;
    private ClothChain[] _chains = [];
    private ClothChainState[] _states = [];
    private int[][] _boneIndices = [];
    private ClothVec3[][] _previousAnimated = [];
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
        _skeleton = puppet.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();
        ResolveFromServices();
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

    private void StepFrame(double delta)
    {
        if (_skeleton is null || _calibration is null) return;
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (safeDelta <= 0.0) return;
        _wind.AdvanceTime(safeDelta);
        var origin = _puppet is not null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalPosition : Vector3.Zero;
        if (!origin.IsFinite()) return;
        int seed = _puppet is not null ? (int)NpcPuppetMeta.SeedFor(_puppet.Name.ToString()) : 0;
        var windState = _wind.Sample(GetTree(), origin, safeDelta, seed);
        var gravity = ClothVec3.Gravity * _calibration.GravityScale;
        var (steps, stepDt) = OpenCommonwealth.Core.SimulationTickClamp.ComputeSubsteps(safeDelta);
        if (steps <= 0) return;
        float frameDt = (float)safeDelta;
        var animatedChains = new List<ClothVec3>[_states.Length];
        var velocityChains = new List<ClothVec3>[_states.Length];
        for (int c = 0; c < _states.Length; c++)
        {
            animatedChains[c] = AnimatedPositions(_boneIndices[c]);
            velocityChains[c] = ParentVelocities(c, animatedChains[c], frameDt);
        }
        for (int s = 0; s < steps; s++)
            for (int c = 0; c < _states.Length; c++)
                StepChain(c, animatedChains[c], velocityChains[c], windState, gravity, stepDt);
        for (int c = 0; c < _states.Length; c++)
            _previousAnimated[c] = animatedChains[c].ToArray();
        ApplyPoses();
    }

    private void StepChain(int index, List<ClothVec3> animated, List<ClothVec3> velocities, ClothWindState wind, ClothVec3 gravity, float dt)
    {
        if (_calibration is null) return;
        _states[index].Step(animated, velocities, gravity, wind,
            Array.Empty<ClothCapsule>(), dt, _calibration.VelocityDampingPerSecond);
    }

    private List<ClothVec3> ParentVelocities(int chainIndex, List<ClothVec3> animated, float dt)
    {
        var result = new List<ClothVec3>(animated.Count);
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
        return result;
    }

    private List<ClothVec3> AnimatedPositions(int[] bones)
    {
        var result = new List<ClothVec3>(bones.Length);
        foreach (int bone in bones)
            result.Add(ToCloth(GlobalBonePosition(bone)));
        return result;
    }

    private Vector3 GlobalBonePosition(int bone)
    {
        if (_skeleton is null) return Vector3.Zero;
        return _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(bone).Origin;
    }

    private void ApplyPoses()
    {
        for (int c = 0; c < _states.Length; c++)
            ApplyChain(c);
    }

    private void ApplyChain(int index)
    {
        if (_skeleton is null) return;
        var bones = _boneIndices[index];
        var state = _states[index];
        for (int i = 1; i < bones.Length && i < state.Positions.Length; i++)
            ApplyBone(index, bones, i, state.Positions[i]);
    }

    private void ApplyBone(int chainIndex, int[] bones, int index, ClothVec3 targetWorld)
    {
        if (_skeleton is null || index <= 0 || index >= bones.Length) return;
        if (chainIndex < 0 || chainIndex >= _states.Length) return;
        int bone = bones[index - 1];
        int child = bones[index];
        var parentGlobal = _skeleton.GetBoneGlobalPose(bone);
        if (Math.Abs(parentGlobal.Basis.Determinant()) < 1e-6) return;
        Vector3 childOrigin = _skeleton.GetBoneGlobalPose(child).Origin;
        Vector3 currentDirection = childOrigin - parentGlobal.Origin;
        Vector3 targetSkeleton = _skeleton.GlobalTransform.AffineInverse() * ToGodot(targetWorld);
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
