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
    private int _appliedSettingsSession = -1;
    private IkLegChain _left;
    private IkLegChain _right;
    private float _leftFootRestY;
    private float _rightFootRestY;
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
    private NpcLocomotion? _cachedLocomotion;
    private FurniturePlayback? _cachedFurniture;
    private ActorDetection? _cachedDetection;
    private string? _cachedRefKey;
    private readonly List<(IkLegChain Chain, IkFootTarget Target)> _targetsBuffer = new(2);
    private readonly List<IkFootTarget> _feetBuffer = new(2);
    private PhysicsRayQueryParameters3D? _rayQuery;
    private static readonly StringName RefKeyMetaName = new(NpcPuppetMeta.RefKeyMeta);
    private static readonly object SettingsGate = new();
    private static int _settingsSessionId = -1;
    private static bool _settingsLoading;
    private static IkSettings _cachedSettings = IkSettings.Default;

    public override void _ExitTree()
    {
        ReleaseRayQuery();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) ReleaseRayQuery();
        base._Notification(what);
    }

    private void ReleaseRayQuery()
    {
        _rayQuery?.Dispose();
        _rayQuery = null;
    }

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

    private const double MaxFootIkDistanceSq = 28.0 * 28.0;
    private const double MaxLookAtDistanceSq = 36.0 * 36.0;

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
        if (_puppet == null || !_enabledState || !_puppet.IsVisibleInTree() || NpcCrowdBudget.TierOf(_puppet) != CrowdTier.Animated) return;
        if (IsFurniturePosed(_puppet) || !NpcPuppetMeta.IsAlive(_puppet)) return;
        double distSq = CameraDistanceSq(_puppet);
        bool runFeet = distSq <= MaxFootIkDistanceSq;
        bool runLookAt = distSq <= MaxLookAtDistanceSq || (_lookTarget != null && GodotObject.IsInstanceValid(_lookTarget));
        if (!runFeet && !runLookAt) return;
        SyncLoadedSettings();
        var skelTransform = skeleton.GlobalTransform;
        var skelInvBasis = skelTransform.Basis.Orthonormalized().Inverse();
        if (runFeet)
        {
            bool grounded = ResolveFootTargets(skeleton, skelTransform, skelTransform.AffineInverse());
            ApplyPelvis(skeleton, skelInvBasis);
            ApplyLegs(skeleton, skelInvBasis, grounded);
        }
        if (runLookAt)
            ApplyLookAt(skeleton, skelTransform, skelInvBasis);
    }

    private double CameraDistanceSq(Node3D puppet)
    {
        var cam = GetViewport()?.GetCamera3D();
        if (cam == null || !GodotObject.IsInstanceValid(cam)) return 0.0;
        return puppet.GlobalPosition.DistanceSquaredTo(cam.GlobalPosition);
    }

    private bool IsFurniturePosed(Node3D puppet)
    {
        if (_cachedLocomotion is null || !GodotObject.IsInstanceValid(_cachedLocomotion))
            _cachedLocomotion = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        if (_cachedLocomotion != null && NpcLocomotionStates.IsPose(_cachedLocomotion.State)) return true;
        if (_cachedFurniture is null || !GodotObject.IsInstanceValid(_cachedFurniture))
            _cachedFurniture = puppet.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName);
        return _cachedFurniture is { State: not FurnitureState.None };
    }

    private bool ResolveFootTargets(Skeleton3D skeleton, Transform3D skelTransform, Transform3D skelInv)
    {
        _targetsBuffer.Clear();
        bool isBody = _puppet is CharacterBody3D body && GodotObject.IsInstanceValid(body);
        if (isBody && !((CharacterBody3D)_puppet!).IsOnFloor()) return false;
        if (!_hasLegs) return true;
        if (_puppet == null || !_puppet.IsInsideTree()) return true;
        var space = _puppet.GetWorld3D()?.DirectSpaceState;
        if (space == null) return true;
        float reach = Math.Max(_left.ThighLength + _left.ShinLength, _right.ThighLength + _right.ShinLength);
        float span = Math.Max(0.6f, reach);
        bool grounded = isBody;
        if (ProbeFoot(skeleton, skelTransform, skelInv, space, _left, span) is { } leftHit)
        {
            grounded |= leftHit.NearFloor;
            _targetsBuffer.Add((_left, leftHit.Target));
        }
        if (ProbeFoot(skeleton, skelTransform, skelInv, space, _right, span) is { } rightHit)
        {
            grounded |= rightHit.NearFloor;
            _targetsBuffer.Add((_right, rightHit.Target));
        }
        if (!grounded)
        {
            _targetsBuffer.Clear();
            return false;
        }
        if (_targetsBuffer.Count > 0) _probeUp = _targetsBuffer[0].Target.GroundNormal.Y;
        return true;
    }

    private (IkFootTarget Target, bool NearFloor)? ProbeFoot(
        Skeleton3D skeleton,
        Transform3D skelTransform,
        Transform3D skelInv,
        PhysicsDirectSpaceState3D space,
        IkLegChain chain,
        float span)
    {
        if (chain.Foot < 0) return null;
        float footRestY = chain.Foot == _left.Foot ? _leftFootRestY : _rightFootRestY;
        var footWorld = skelTransform * skeleton.GetBoneGlobalPose(chain.Foot).Origin;
        var ground = RaycastFoot(space, footWorld, span);
        if (ground is not { } g) return null;
        bool nearFloor = MathF.Abs((float)(g.Pos.Y - footWorld.Y)) <= 0.6f;
        var footSys = ToSys(skelInv * footWorld);
        var groundSys = ToSys(skelInv * g.Pos);
        var groundAnkleSys = new IkVec3(groundSys.X, groundSys.Y + footRestY, groundSys.Z);
        var target = ActorIkModel.FootTarget(footSys, groundAnkleSys, ToSys(g.Normal), chain.ThighLength + chain.ShinLength, _settings);
        return (target, nearFloor);
    }

    private (Vector3 Pos, Vector3 Normal)? RaycastFoot(PhysicsDirectSpaceState3D space, Vector3 footWorld, float span)
    {
        _rayQuery ??= new PhysicsRayQueryParameters3D();
        _rayQuery.From = footWorld + Vector3.Up * span;
        _rayQuery.To = footWorld + Vector3.Down * span;
        using var hit = space.IntersectRay(_rayQuery);
        if (hit.Count == 0) return null;
        using var posVar = hit["position"];
        using var nVar = hit["normal"];
        return (posVar.AsVector3(), nVar.AsVector3());
    }

    private void ApplyPelvis(Skeleton3D skeleton, Basis skelInvBasis)
    {
        _pelvisDrop = 0f;
        if (_pelvisBone < 0 || _targetsBuffer.Count == 0) return;
        _feetBuffer.Clear();
        for (int i = 0; i < _targetsBuffer.Count; i++) _feetBuffer.Add(_targetsBuffer[i].Target);
        var drop = ActorIkModel.PelvisCompensation(_feetBuffer, _settings).PelvisDrop;
        _pelvisDrop = drop;
        if (MathF.Abs(drop) < 1e-5f) return;
        var pose = skeleton.GetBonePosePosition(_pelvisBone);
        var downLocal = (skelInvBasis * Vector3.Down).Normalized();
        int pelvisParent = skeleton.GetBoneParent(_pelvisBone);
        var parentBasisInv = pelvisParent >= 0
            ? skeleton.GetBoneGlobalPose(pelvisParent).Basis.Orthonormalized().Inverse()
            : Basis.Identity;
        var downInParent = (parentBasisInv * downLocal).Normalized();
        skeleton.SetBonePosePosition(_pelvisBone, pose + downInParent * drop);
    }

    private void ApplyLegs(Skeleton3D skeleton, Basis skelInvBasis, bool grounded)
    {
        if (!_hasLegs || !grounded) return;
        var charRightWorld = _puppet != null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalTransform.Basis.X
            : skeleton.GlobalTransform.Basis.X;
        var rightAxis = (skelInvBasis * charRightWorld).Normalized();
        for (int i = 0; i < _targetsBuffer.Count; i++)
        {
            var (chain, target) = _targetsBuffer[i];
            if (target.ContactWeight <= 0f) continue;
            var hipLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Hip).Origin);
            var kneeLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Knee).Origin);
            var footLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Foot).Origin);
            float goalY = target.FootPosition.Y;
            if (MathF.Abs(goalY - footLocal.Y) < 1e-5f) continue;
            var delta = ActorIkModel.SolveLegDelta(new IkLegPose(hipLocal, kneeLocal, footLocal), chain.ThighLength, chain.ShinLength, goalY);
            if (!delta.Solved || (MathF.Abs(delta.HipDeltaRad) < 1e-6f && MathF.Abs(delta.KneeDeltaRad) < 1e-6f)) continue;
            ApplyBonePitch(skeleton, chain.Hip, rightAxis, delta.HipDeltaRad * target.ContactWeight);
            ApplyBonePitch(skeleton, chain.Knee, rightAxis, -delta.KneeDeltaRad * target.ContactWeight);
        }
    }

    private static void ApplyBonePitch(Skeleton3D skeleton, int bone, Vector3 axis, float radians)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount() || MathF.Abs(radians) < 1e-6f) return;
        var parent = skeleton.GetBoneParent(bone);
        var parentRot = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
        var curGlobal = skeleton.GetBoneGlobalPose(bone).Basis.GetRotationQuaternion();
        var delta = new Quaternion(axis, radians);
        skeleton.SetBonePoseRotation(bone, (parentRot.Inverse() * delta * curGlobal).Normalized());
    }

    private void ApplyLookAt(Skeleton3D skeleton, Transform3D skelTransform, Basis skelInvBasis)
    {
        if (!_headTrackingEnabled) return;
        if (_headBone < 0 || _headBone >= skeleton.GetBoneCount()) return;
        var targetNode = ResolveLookTargetNode();
        if (targetNode == null || !GodotObject.IsInstanceValid(targetNode)) return;
        var headWorld = skelTransform * skeleton.GetBoneGlobalPose(_headBone);
        var to = targetNode.GlobalPosition - headWorld.Origin;
        if (to.LengthSquared() < 1e-6f) return;
        var headPos = ToSys(headWorld.Origin);
        var bodyBasis = (_puppet != null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalTransform.Basis
            : skelTransform.Basis).Orthonormalized();
        var fwd = ToSys((-bodyBasis.Z).Normalized());
        var right = ToSys(bodyBasis.X.Normalized());
        var up = ToSys(bodyBasis.Y.Normalized());
        var angles = ActorIkModel.LookAt(headPos, fwd, right, up, ToSys(targetNode.GlobalPosition), _settings);
        var upLocal = (skelInvBasis * bodyBasis.Y).Normalized();
        var rightLocal = (skelInvBasis * bodyBasis.X).Normalized();
        ApplyChain(skeleton, _spineBone, upLocal, rightLocal, angles.SpineYawRad * 0.5f, angles.SpinePitchRad * 0.5f);
        ApplyChain(skeleton, _chestBone, upLocal, rightLocal, angles.SpineYawRad * 0.5f, angles.SpinePitchRad * 0.5f);
        ApplyChain(skeleton, _neckBone, upLocal, rightLocal, angles.YawRad * 0.5f, angles.PitchRad * 0.5f);
        ApplyChain(skeleton, _headBone, upLocal, rightLocal, angles.YawRad * 0.5f, angles.PitchRad * 0.5f);
    }

    private static void ApplyChain(Skeleton3D skeleton, int bone, Vector3 up, Vector3 right, float yawRad, float pitchRad)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount()) return;
        if (MathF.Abs(yawRad) < 1e-6f && MathF.Abs(pitchRad) < 1e-6f) return;
        var parent = skeleton.GetBoneParent(bone);
        var parentRot = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
        var curGlobal = skeleton.GetBoneGlobalPose(bone).Basis.GetRotationQuaternion();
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
        if (_cachedDetection is null || !GodotObject.IsInstanceValid(_cachedDetection))
            _cachedDetection = _puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName);
        string? aggro = _cachedDetection?.AggroTarget ?? _cachedDetection?.ForcedTarget;
        if (aggro is { } key && ActorRegistry.Find(key)?.Node is { } targetNode && GodotObject.IsInstanceValid(targetNode))
            return targetNode;
        return null;
    }

    private string RefKeyOf(Node3D puppet)
    {
        if (_cachedRefKey is not null) return _cachedRefKey;
        if (!puppet.HasMeta(RefKeyMetaName)) return string.Empty;
        using var meta = puppet.GetMeta(RefKeyMetaName);
        _cachedRefKey = meta.AsString();
        return _cachedRefKey;
    }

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
        _leftFootRestY = _hasLegs && _left.Foot >= 0 && _left.Foot < count
            ? (float)_skeleton.GetBoneGlobalRest(_left.Foot).Origin.Y
            : 0f;
        _rightFootRestY = _hasLegs && _right.Foot >= 0 && _right.Foot < count
            ? (float)_skeleton.GetBoneGlobalRest(_right.Foot).Origin.Y
            : 0f;
        _headBone = FindAny(_skeleton, "HEAD", "Head");
        _neckBone = FindAny(_skeleton, "Neck", "NECK");
        _chestBone = FindAny(_skeleton, "Chest", "CHEST");
        _spineBone = FindAny(_skeleton, "Spine1", "Spine", "SPINE1");
        _pelvisBone = FindAny(_skeleton, "COM", "Pelvis", "Root");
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
        return FindFirstSkeleton(puppet);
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

    private static IkSettings ReadSettings()
    {
        int sessionId = PlayRecordAccess.RecordSessionId;
        if (sessionId <= 0 || !GameLoader.HasLoadOrder)
            return IkSettings.Default;
        bool shouldLoad = false;
        IkSettings current;
        lock (SettingsGate)
        {
            if (_settingsSessionId != sessionId)
            {
                _settingsSessionId = sessionId;
                _cachedSettings = IkSettings.Default;
                _settingsLoading = true;
                shouldLoad = true;
            }
            current = _cachedSettings;
        }
        if (shouldLoad)
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                bool readOk = PlayRecordAccess.TryReadRecords(
                    records => IkGmsts.Read(new RadicleRecordReader(records)),
                    out var parsed,
                    ex => GD.PushWarning($"ActorIkModifier.ReadSettings record read failed: {ex.Message}"));
                lock (SettingsGate)
                {
                    if (_settingsSessionId == sessionId)
                    {
                        if (readOk)
                            _cachedSettings = parsed;
                        else
                            _settingsSessionId = -1;
                        _settingsLoading = false;
                    }
                }
            });
        }
        return current;
    }

    private void SyncLoadedSettings()
    {
        if (_appliedSettingsSession == _settingsSessionId) return;
        lock (SettingsGate)
        {
            if (_settingsLoading || _settingsSessionId <= 0) return;
            _settings = _cachedSettings;
            _appliedSettingsSession = _settingsSessionId;
        }
    }

    private static IkVec3 ToSys(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}
