using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorIkModifier : SkeletonModifier3D
{
    public const string NodeName = "ActorIkModifier";

    private Node3D? _puppet;
    private Skeleton3D? _skeleton;
    private Skeleton3D? _cachedSkeleton;
    private IkSettings _settings = IkSettings.Default;
    private IkLegChain _left;
    private IkLegChain _right;
    private int _headBone = -1;
    private int _neckBone = -1;
    private int _chestBone = -1;
    private int _spineBone = -1;
    private int _pelvisBone = -1;
    private bool _hasLegs;
    private float _probeUp;
    private float _pelvisDrop;
    private Node3D? _lookTarget;
    private bool _enabledState = true;
    private bool _headTrackingEnabled = true;

    public Node3D? LookTarget
    {
        get => _lookTarget;
        set => _lookTarget = value;
    }

    public bool IkEnabled
    {
        get => _enabledState;
        set => _enabledState = value;
    }

    public bool HeadTrackingEnabled
    {
        get => _headTrackingEnabled;
        set
        {
            _headTrackingEnabled = value;
            if (!value) _lookTarget = null;
        }
    }

    public float ProbeUp => _probeUp;
    public float PelvisDrop => _pelvisDrop;
    public bool HasLegs => _hasLegs;
    public int HeadBone => _headBone;

    public static ActorIkModifier? Attach(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        var skeleton = FindSkeleton(puppet);
        if (skeleton == null) return null;
        if (skeleton.GetNodeOrNull<ActorIkModifier>(NodeName) is { } existing)
        {
            existing._puppet = puppet;
            return existing;
        }
        var modifier = new ActorIkModifier { Name = NodeName, _puppet = puppet, _skeleton = skeleton, _cachedSkeleton = skeleton };
        skeleton.AddChild(modifier);
        modifier.ResolveBones();
        modifier._settings = ReadSettings();
        return modifier;
    }

    public static ActorIkModifier? Of(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        return FindSkeleton(puppet)?.GetNodeOrNull<ActorIkModifier>(NodeName);
    }

    public static bool SetLookAt(Node3D puppet, Node3D? target)
    {
        var modifier = Of(puppet);
        if (modifier == null) return false;
        modifier._lookTarget = target;
        return true;
    }

    public static bool SetHeadTrackingEnabled(Node3D puppet, bool enabled)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        var modifier = Of(puppet);
        if (modifier == null) return false;
        modifier.HeadTrackingEnabled = enabled;
        return true;
    }

    public static bool IsHeadTrackingEnabled(Node3D puppet) =>
        Of(puppet) is { } modifier && modifier.HeadTrackingEnabled;

    public override void _ProcessModificationWithDelta(double delta)
    {
        var skeleton = GetSkeleton() ?? _skeleton;
        if (skeleton == null || !GodotObject.IsInstanceValid(skeleton)) return;
        if (!ReferenceEquals(_cachedSkeleton, skeleton))
        {
            _cachedSkeleton = skeleton;
            _skeleton = skeleton;
            ResolveBones();
        }
        if (_puppet == null || !GodotObject.IsInstanceValid(_puppet))
            _puppet = GetParent()?.GetParent() as Node3D;
        if (_puppet == null || !_enabledState || IsFurniturePosed(_puppet)) return;
        if (!NpcPuppetMeta.IsAlive(_puppet)) return;
        bool grounded = IsGrounded();
        var targets = ResolveFootTargets(skeleton, grounded);
        ApplyPelvis(skeleton, targets);
        ApplyLegs(skeleton, targets, grounded);
        ApplyLookAt(skeleton);
    }

    private bool IsFurniturePosed(Node3D puppet)
    {
        var locomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        if (locomotion != null && NpcLocomotionStates.IsPose(locomotion.State)) return true;
        return puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { State: not FurnitureState.None };
    }

    private bool IsGrounded()
    {
        if (_puppet is CharacterBody3D body && GodotObject.IsInstanceValid(body)) return body.IsOnFloor();
        if (_puppet == null || !_puppet.IsInsideTree()) return true;
        var space = _puppet.GetWorld3D()?.DirectSpaceState;
        if (space == null || !_hasLegs) return true;
        foreach (var chain in new[] { _left, _right })
        {
            var footWorld = FootWorld(chain);
            if (footWorld is { } fw && FloorNear(space, fw)) return true;
        }
        return false;
    }

    private static bool FloorNear(PhysicsDirectSpaceState3D space, Vector3 footWorld)
    {
        using var query = PhysicsRayQueryParameters3D.Create(footWorld + Vector3.Up * 0.6f, footWorld + Vector3.Down * 0.6f);
        using var hit = space.IntersectRay(query);
        return hit.Count > 0;
    }

    private List<(IkLegChain Chain, IkFootTarget Target)> ResolveFootTargets(Skeleton3D skeleton, bool grounded)
    {
        var results = new List<(IkLegChain Chain, IkFootTarget Target)>();
        if (!_hasLegs || !grounded) return results;
        var space = _puppet?.GetWorld3D()?.DirectSpaceState;
        if (space == null) return results;
        foreach (var chain in new[] { _left, _right })
        {
            var footWorld = FootWorld(chain);
            if (footWorld is not { } fw) continue;
            var ground = RaycastFoot(space, fw);
            if (ground is not { } g) continue;
            var inv = skeleton.GlobalTransform.AffineInverse();
            var footSys = ToSys(inv * fw);
            var groundSys = ToSys(inv * g.Pos);
            var normalSys = ToSys(g.Normal);
            var target = ActorIkModel.FootTarget(footSys, groundSys, normalSys, chain.ThighLength + chain.ShinLength, _settings);
            results.Add((chain, target));
        }
        if (results.Count > 0) _probeUp = results[0].Target.GroundNormal.Y;
        return results;
    }

    private (Vector3 Pos, Vector3 Normal)? RaycastFoot(PhysicsDirectSpaceState3D space, Vector3 footWorld)
    {
        float reach = Math.Max(_left.ThighLength + _left.ShinLength, _right.ThighLength + _right.ShinLength);
        float span = Math.Max(0.6f, reach);
        using var query = PhysicsRayQueryParameters3D.Create(footWorld + Vector3.Up * span, footWorld + Vector3.Down * span);
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        using var posVar = hit["position"];
        using var nVar = hit["normal"];
        return (posVar.AsVector3(), nVar.AsVector3());
    }

    private Vector3? FootWorld(IkLegChain chain)
    {
        if (_skeleton == null || !GodotObject.IsInstanceValid(_skeleton) || chain.Foot < 0) return null;
        return _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(chain.Foot).Origin;
    }

    private void ApplyPelvis(Skeleton3D skeleton, List<(IkLegChain Chain, IkFootTarget Target)> targets)
    {
        _pelvisDrop = 0f;
        if (_pelvisBone < 0 || targets.Count == 0) return;
        var feet = new List<IkFootTarget>(targets.Count);
        foreach (var t in targets) feet.Add(t.Target);
        var drop = ActorIkModel.PelvisCompensation(feet, _settings).PelvisDrop;
        _pelvisDrop = drop;
        if (MathF.Abs(drop) < 1e-5f) return;
        var pose = skeleton.GetBonePosePosition(_pelvisBone);
        var invBasis = skeleton.GlobalTransform.Basis.Orthonormalized().Inverse();
        var downLocal = (invBasis * Vector3.Down).Normalized();
        skeleton.SetBonePosePosition(_pelvisBone, pose + downLocal * drop);
    }

    private void ApplyLegs(Skeleton3D skeleton, List<(IkLegChain Chain, IkFootTarget Target)> targets, bool grounded)
    {
        if (!_hasLegs || !grounded) return;
        foreach (var (chain, target) in targets)
        {
            if (target.ContactWeight <= 0f) continue;
            var hipLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Hip).Origin);
            var kneeLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Knee).Origin);
            var footLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Foot).Origin);
            float goalY = target.FootPosition.Y;
            if (MathF.Abs(goalY - footLocal.Y) < 1e-5f) continue;
            var delta = ActorIkModel.SolveLegDelta(new IkLegPose(hipLocal, kneeLocal, footLocal), chain.ThighLength, chain.ShinLength, goalY);
            if (!delta.Solved || (MathF.Abs(delta.HipDeltaRad) < 1e-6f && MathF.Abs(delta.KneeDeltaRad) < 1e-6f)) continue;
            ApplyBonePitch(skeleton, chain.Hip, delta.HipDeltaRad * target.ContactWeight);
            ApplyBonePitch(skeleton, chain.Knee, -delta.KneeDeltaRad * target.ContactWeight);
        }
    }

    private void ApplyBonePitch(Skeleton3D skeleton, int bone, float radians)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount() || MathF.Abs(radians) < 1e-6f) return;
        var parent = skeleton.GetBoneParent(bone);
        var parentRot = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
        var curGlobal = skeleton.GetBoneGlobalPose(bone).Basis.GetRotationQuaternion();
        var axis = (skeleton.GlobalTransform.Basis.Orthonormalized().Inverse() * Vector3.Right).Normalized();
        var delta = new Quaternion(axis, radians);
        skeleton.SetBonePoseRotation(bone, (parentRot.Inverse() * delta * curGlobal).Normalized());
    }

    private void ApplyLookAt(Skeleton3D skeleton)
    {
        if (!_headTrackingEnabled) return;
        if (_headBone < 0 || _headBone >= skeleton.GetBoneCount()) return;
        var targetNode = ResolveLookTargetNode();
        if (targetNode == null || !GodotObject.IsInstanceValid(targetNode)) return;
        var headWorld = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(_headBone);
        var to = targetNode.GlobalPosition - headWorld.Origin;
        if (to.LengthSquared() < 1e-6f) return;
        var headPos = ToSys(headWorld.Origin);
        var fwd = ToSys((-headWorld.Basis.Z).Normalized());
        var right = ToSys((headWorld.Basis.X).Normalized());
        var up = ToSys((headWorld.Basis.Y).Normalized());
        var angles = ActorIkModel.LookAt(headPos, fwd, right, up, ToSys(targetNode.GlobalPosition), _settings);
        ApplyChain(skeleton, _spineBone, angles.SpineYawRad * 0.5f, angles.SpinePitchRad * 0.5f);
        ApplyChain(skeleton, _chestBone, angles.SpineYawRad * 0.5f, angles.SpinePitchRad * 0.5f);
        ApplyChain(skeleton, _neckBone, angles.YawRad * 0.5f, angles.PitchRad * 0.5f);
        ApplyChain(skeleton, _headBone, angles.YawRad * 0.5f, angles.PitchRad * 0.5f);
    }

    private void ApplyChain(Skeleton3D skeleton, int bone, float yawRad, float pitchRad)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount()) return;
        if (MathF.Abs(yawRad) < 1e-6f && MathF.Abs(pitchRad) < 1e-6f) return;
        var parent = skeleton.GetBoneParent(bone);
        var parentRot = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
        var curGlobal = skeleton.GetBoneGlobalPose(bone).Basis.GetRotationQuaternion();
        var skelInv = skeleton.GlobalTransform.Basis.Orthonormalized().Inverse();
        var up = (skelInv * Vector3.Up).Normalized();
        var right = (skelInv * Vector3.Right).Normalized();
        var delta = new Quaternion(up, yawRad) * new Quaternion(right, pitchRad);
        skeleton.SetBonePoseRotation(bone, (parentRot.Inverse() * delta * curGlobal).Normalized());
    }

    private Node3D? ResolveLookTargetNode()
    {
        if (_lookTarget != null && GodotObject.IsInstanceValid(_lookTarget)) return _lookTarget;
        if (_puppet == null || !GodotObject.IsInstanceValid(_puppet)) return null;
        if (NpcDialogue.ActiveRefKey is { } dialogueKey
            && string.Equals(dialogueKey, RefKeyOf(_puppet), StringComparison.OrdinalIgnoreCase)
            && ActorRegistry.Player?.Node is { } playerNode && GodotObject.IsInstanceValid(playerNode))
            return playerNode;
        var detection = _puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
        string? aggro = detection?.AggroTarget ?? detection?.ForcedTarget;
        if (aggro is { } key && ActorRegistry.Find(key)?.Node is { } targetNode && GodotObject.IsInstanceValid(targetNode))
            return targetNode;
        return null;
    }

    private static string RefKeyOf(Node3D puppet) =>
        puppet.HasMeta(NpcPuppetMeta.RefKeyMeta) ? puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, string.Empty).AsString() : string.Empty;

    private void ResolveBones()
    {
        _skeleton ??= GetSkeleton();
        if (_skeleton == null) return;
        var names = new List<string>();
        var parents = new List<int>();
        var rest = new List<IkVec3>();
        int count = _skeleton.GetBoneCount();
        for (int i = 0; i < count; i++)
        {
            names.Add(_skeleton.GetBoneName(i));
            parents.Add(_skeleton.GetBoneParent(i));
            rest.Add(ToSys(_skeleton.GetBoneGlobalRest(i).Origin));
        }
        _hasLegs = IkBoneResolver.TryLegs(names, parents, rest, out _left, out _right);
        _headBone = FindAny(_skeleton, "HEAD", "Head");
        _neckBone = FindAny(_skeleton, "Neck", "NECK");
        _chestBone = FindAny(_skeleton, "Chest", "CHEST");
        _spineBone = FindAny(_skeleton, "Spine1", "Spine", "SPINE1");
        _pelvisBone = FindAny(_skeleton, "Pelvis", "COM", "Root");
        _probeUp = _headBone >= 0 ? 1f : 0f;
    }

    private static int FindAny(Skeleton3D skeleton, params string[] candidates)
    {
        foreach (var c in candidates)
        {
            int idx = skeleton.FindBone(c);
            if (idx >= 0) return idx;
        }
        return -1;
    }

    private static Skeleton3D? FindSkeleton(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<Skeleton3D>(PlainRigBuilder.SkeletonNodeName) is { } direct) return direct;
        foreach (var child in puppet.FindChildren("*", "Skeleton3D", true, false))
            if (child is Skeleton3D skel) return skel;
        return null;
    }

    private static IkSettings ReadSettings()
    {
        var sources = UiRecordSources.Current();
        return sources != null ? IkGmsts.Read(sources.Records) : IkSettings.Default;
    }

    private static IkVec3 ToSys(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
