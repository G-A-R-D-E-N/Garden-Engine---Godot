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
    private int _leftEyeBone = -1;
    private int _rightEyeBone = -1;
    private bool _hasLegs;
    private float _probeUp;
    private float _pelvisDrop;
    private float _pelvisGroundTiltRad;
    private bool _lookAtOutOfLimit;
    private FootLockState _leftFootLock;
    private FootLockState _rightFootLock;
    private Vector3 _prevLeftFootWorld;
    private Vector3 _prevRightFootWorld;
    private bool _hasPrevLeftFoot;
    private bool _hasPrevRightFoot;
    private LookAtBoneState _spineLookState;
    private LookAtBoneState _chestLookState;
    private LookAtBoneState _neckLookState;
    private LookAtBoneState _headLookState;
    private LookAtBoneState _leftEyeLookState;
    private LookAtBoneState _rightEyeLookState;
    private Node3D? _lookTarget;
    private bool _enabledState = true;
    private bool _headTrackingEnabled = true;
    private NpcLocomotion? _cachedLocomotion;
    private FurniturePlayback? _cachedFurniture;
    private ActorDetection? _cachedDetection;
    private string? _cachedRefKey;
    private readonly List<(IkLegChain Chain, IkFootTarget Target)> _targetsBuffer = new(2);
    private readonly List<IkFootTarget> _feetBuffer = new(2);
    private readonly List<FootGroundContact> _groundContacts = new(2);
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
    public float PelvisGroundTiltRad => _pelvisGroundTiltRad;
    public bool HasLegs => _hasLegs;
    public int HeadBone => _headBone;
    public bool LookAtOutOfLimit => _lookAtOutOfLimit;
    public bool LeftFootLocked => _leftFootLock.IsLocked;
    public bool RightFootLocked => _rightFootLock.IsLocked;
    public FootIkUpMode UpMode { get; set; } = FootIkUpMode.WorldUp;
    public bool FootLockEnabled { get; set; } = true;
    public bool QuadrupedNarrowMode { get; set; }
    public bool KeepFootEndAboveGround { get; set; } = true;
    public FootIkGains FootGains { get; set; } = FootIkGains.Default;
    public FootLockConfig FootLock { get; set; } = FootLockConfig.Default;
    public FootIkGroundPlaneConfig GroundPlane { get; set; } = FootIkGroundPlaneConfig.Default;
    public LookAtMode LookMode { get; set; } = LookAtMode.Replace;
    public LookAtBoneConfig? RadicleHeadLookAt { get; private set; }
    public LookAtBoneConfig? RadicleEyeLookAt { get; private set; }

    /// <summary>
    /// Applies actor IK configuration decoded directly from Radicle's <see cref="Radicle.Interop.HkbIkModel"/>.
    /// Falls back cleanly to defaults for any field absent from the actor's behavior graph.
    /// </summary>
    public void ApplyRadicleProfile(RadicleActorIkProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        FootGains = profile.FootGains;
        UpMode = profile.UpMode;
        FootLockEnabled = profile.LockFeetWhenPlanted;
        QuadrupedNarrowMode = profile.QuadrupedNarrowMode;
        KeepFootEndAboveGround = profile.KeepFootEndAboveGround;
        GroundPlane = profile.GroundPlane;
        RadicleHeadLookAt = profile.HeadLookAt;
        RadicleEyeLookAt = profile.EyeLookAt;
        if (profile.HeadLookAt is { } headCfg)
            LookMode = headCfg.Mode;
    }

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

    private const double MaxLookAtDistanceSq = 36.0 * 36.0;
    private static ulong s_camFrame = ulong.MaxValue;
    private static bool s_hasCam;
    private static Vector3 s_camPos;

    private ulong _leftRayPhysFrame = ulong.MaxValue;
    private ulong _rightRayPhysFrame = ulong.MaxValue;
    private Vector3 _leftRayPos;
    private Vector3 _rightRayPos;
    private Vector3 _leftRayUp = Vector3.Up;
    private Vector3 _rightRayUp = Vector3.Up;
    private (Vector3 Pos, Vector3 Normal)? _leftRayHit;
    private (Vector3 Pos, Vector3 Normal)? _rightRayHit;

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
        SyncLoadedSettings();
        bool runFeet = _settings.FootIkDistanceMeters is { } footRange && distSq <= (double)footRange * footRange;
        bool runLookAt = distSq <= MaxLookAtDistanceSq || (_lookTarget != null && GodotObject.IsInstanceValid(_lookTarget));
        if (!runLookAt)
        {
            _spineLookState = default;
            _chestLookState = default;
            _neckLookState = default;
            _headLookState = default;
            _leftEyeLookState = default;
            _rightEyeLookState = default;
            _lookAtOutOfLimit = false;
        }
        if (!runFeet && !runLookAt) return;
        var skelTransform = skeleton.GlobalTransform;
        var skelInvBasis = skelTransform.Basis.Orthonormalized().Inverse();
        if (runFeet)
        {
            bool grounded = ResolveFootTargets(skeleton, skelTransform, skelTransform.AffineInverse(), (float)delta);
            ApplyPelvis(skeleton, skelInvBasis);
            ApplyLegs(skeleton, skelInvBasis, grounded);
        }
        if (runLookAt)
            ApplyLookAt(skeleton, skelTransform, skelInvBasis, (float)delta);
    }

    private double CameraDistanceSq(Node3D puppet)
    {
        ulong frame = Engine.GetProcessFrames();
        if (frame != s_camFrame)
        {
            s_camFrame = frame;
            var cam = GetViewport()?.GetCamera3D();
            s_hasCam = cam != null && GodotObject.IsInstanceValid(cam);
            if (s_hasCam) s_camPos = cam!.GlobalPosition;
        }
        return s_hasCam ? puppet.GlobalPosition.DistanceSquaredTo(s_camPos) : 0.0;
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

    private void ResetFootTrackingState()
    {
        _hasPrevLeftFoot = false;
        _hasPrevRightFoot = false;
        _leftFootLock = default;
        _rightFootLock = default;
    }

    private bool ResolveFootTargets(Skeleton3D skeleton, Transform3D skelTransform, Transform3D skelInv, float dt)
    {
        _targetsBuffer.Clear();
        _groundContacts.Clear();
        bool isBody = _puppet is CharacterBody3D body && GodotObject.IsInstanceValid(body);
        if (isBody && !((CharacterBody3D)_puppet!).IsOnFloor())
        {
            ResetFootTrackingState();
            return false;
        }
        if (!_hasLegs) return true;
        if (_puppet == null || !_puppet.IsInsideTree()) return true;
        var space = _puppet.GetWorld3D()?.DirectSpaceState;
        if (space == null) return true;
        var charUpWorld = _puppet != null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalTransform.Basis.Y
            : skelTransform.Basis.Y;
        var upAxis = ActorIkSolvers.ResolveUpAxis(UpMode, ToNum(charUpWorld));
        float reach = Math.Max(_left.ThighLength + _left.ShinLength, _right.ThighLength + _right.ShinLength);
        float span = Math.Max(0.6f, reach);
        bool grounded = isBody;
        if (ProbeFoot(skeleton, skelTransform, skelInv, space, _left, span, upAxis, dt) is { } leftHit)
        {
            grounded |= leftHit.NearFloor;
            _targetsBuffer.Add((_left, leftHit.Target));
            _groundContacts.Add(new FootGroundContact(ToNum(leftHit.GroundWorld), ToNum(leftHit.GroundNormalWorld), leftHit.Target.ContactWeight));
        }
        if (ProbeFoot(skeleton, skelTransform, skelInv, space, _right, span, upAxis, dt) is { } rightHit)
        {
            grounded |= rightHit.NearFloor;
            _targetsBuffer.Add((_right, rightHit.Target));
            _groundContacts.Add(new FootGroundContact(ToNum(rightHit.GroundWorld), ToNum(rightHit.GroundNormalWorld), rightHit.Target.ContactWeight));
        }
        if (!grounded)
        {
            ResetFootTrackingState();
            _targetsBuffer.Clear();
            _groundContacts.Clear();
            return false;
        }
        if (_targetsBuffer.Count > 0) _probeUp = _targetsBuffer[0].Target.GroundNormal.Y;
        return true;
    }

    private (IkFootTarget Target, bool NearFloor, Vector3 GroundWorld, Vector3 GroundNormalWorld)? ProbeFoot(
        Skeleton3D skeleton,
        Transform3D skelTransform,
        Transform3D skelInv,
        PhysicsDirectSpaceState3D space,
        IkLegChain chain,
        float span,
        System.Numerics.Vector3 upAxis,
        float dt)
    {
        if (chain.Foot < 0) return null;
        bool isLeft = chain.Foot == _left.Foot;
        ref bool hasPrev = ref (isLeft ? ref _hasPrevLeftFoot : ref _hasPrevRightFoot);
        ref Vector3 prevPos = ref (isLeft ? ref _prevLeftFootWorld : ref _prevRightFootWorld);
        ref FootLockState lockState = ref (isLeft ? ref _leftFootLock : ref _rightFootLock);

        float footRestY = isLeft ? _leftFootRestY : _rightFootRestY;
        var footWorld = skelTransform * skeleton.GetBoneGlobalPose(chain.Foot).Origin;
        var ground = RaycastFootCached(space, footWorld, span, ToGodot(upAxis), isLeft);
        if (ground is not { } g)
        {
            hasPrev = false;
            lockState = default;
            return null;
        }

        float deltaAlongUp = System.Numerics.Vector3.Dot(ToNum(g.Pos - footWorld), upAxis);
        bool nearFloor = MathF.Abs(deltaAlongUp) <= 0.6f;

        float footSpeed = 0f;
        if (hasPrev && dt > 1e-5f)
            footSpeed = (float)(footWorld.DistanceTo(prevPos) / dt);
        prevPos = footWorld;
        hasPrev = true;

        var footSys = ToSys(skelInv * footWorld);
        var groundSys = ToSys(skelInv * g.Pos);
        var groundAnkleSys = new IkVec3(groundSys.X, groundSys.Y + footRestY, groundSys.Z);
        var target = ActorIkModel.FootTarget(footSys, groundAnkleSys, ToSys(g.Normal), chain.ThighLength + chain.ShinLength, _settings);

        var lockResult = ActorIkSolvers.UpdateFootLock(
            ref lockState,
            ToNum(footWorld),
            ToNum(g.Pos),
            upAxis,
            footSpeed,
            target.ContactWeight,
            FootLockEnabled,
            dt,
            FootLock,
            FootGains);

        // Apply smoothed offset driven by ascending/descending/planted/raised gains (FootBlend is applied once during merge below).
        var smoothedWorld = ToNum(footWorld) + upAxis * (lockResult.SmoothedOffset * target.ContactWeight);
        var blendedWorld = System.Numerics.Vector3.Lerp(smoothedWorld, lockResult.EffectivePosition, Math.Clamp(lockResult.BlendWeight, 0f, 1f));
        var clampedWorld = KeepFootEndAboveGround
            ? ActorIkSolvers.ClampFootAboveGround(blendedWorld, ToNum(g.Pos), upAxis, footRestY, out _)
            : blendedWorld;

        var clampedLocal = skelInv * ToGodot(clampedWorld);
        float footBlend = Math.Clamp(_settings.FootBlend, 0f, 1f);
        if (footBlend > 1e-4f)
        {
            float lockBlend = Math.Clamp(lockResult.BlendWeight, 0f, 1f) * footBlend;
            float mergedX = footSys.X + ((float)clampedLocal.X - footSys.X) * lockBlend;
            float mergedZ = footSys.Z + ((float)clampedLocal.Z - footSys.Z) * lockBlend;
            float smoothedY = footSys.Y + ((float)clampedLocal.Y - footSys.Y) * footBlend;
            float mergedY = MathF.Max(target.FootPosition.Y, smoothedY);
            float residualY = mergedY - footSys.Y;
            float mergedDrop = Math.Clamp(-residualY, -_settings.MaxPelvisRise, _settings.MaxPelvisDrop);
            target = target with { FootPosition = new IkVec3(mergedX, mergedY, mergedZ), PelvisDrop = mergedDrop };
        }
        return (target, nearFloor, g.Pos, g.Normal);
    }

    private (Vector3 Pos, Vector3 Normal)? RaycastFootCached(PhysicsDirectSpaceState3D space, Vector3 footWorld, float span, Vector3 upWorld, bool isLeft)
    {
        var up = upWorld.LengthSquared() > 1e-6f ? upWorld.Normalized() : Vector3.Up;
        ulong physFrame = Engine.GetPhysicsFrames();
        ref ulong cachedFrame = ref (isLeft ? ref _leftRayPhysFrame : ref _rightRayPhysFrame);
        ref Vector3 cachedPos = ref (isLeft ? ref _leftRayPos : ref _rightRayPos);
        ref Vector3 cachedUp = ref (isLeft ? ref _leftRayUp : ref _rightRayUp);
        ref (Vector3 Pos, Vector3 Normal)? cachedHit = ref (isLeft ? ref _leftRayHit : ref _rightRayHit);
        if (cachedFrame != ulong.MaxValue && up.Dot(cachedUp) > 0.9999f)
        {
            double movedSq = footWorld.DistanceSquaredTo(cachedPos);
            if ((cachedFrame == physFrame && movedSq < 1e-4) || (movedSq < 4e-6 && physFrame - cachedFrame < 15UL))
                return cachedHit;
        }
        cachedHit = RaycastFoot(space, footWorld, span, up);
        cachedFrame = physFrame;
        cachedPos = footWorld;
        cachedUp = up;
        return cachedHit;
    }

    private (Vector3 Pos, Vector3 Normal)? RaycastFoot(PhysicsDirectSpaceState3D space, Vector3 footWorld, float span, Vector3 upWorld)
    {
        var up = upWorld.LengthSquared() > 1e-6f ? upWorld.Normalized() : Vector3.Up;
        _rayQuery ??= new PhysicsRayQueryParameters3D();
        _rayQuery.From = footWorld + up * span;
        _rayQuery.To = footWorld - up * span;
        using var hit = space.IntersectRay(_rayQuery);
        if (hit.Count == 0) return null;
        using var posVar = hit["position"];
        using var nVar = hit["normal"];
        return (posVar.AsVector3(), nVar.AsVector3());
    }

    private void ApplyPelvis(Skeleton3D skeleton, Basis skelInvBasis)
    {
        _pelvisDrop = 0f;
        _pelvisGroundTiltRad = 0f;
        if (_pelvisBone < 0 || _targetsBuffer.Count == 0) return;
        _feetBuffer.Clear();
        for (int i = 0; i < _targetsBuffer.Count; i++) _feetBuffer.Add(_targetsBuffer[i].Target);
        var drop = ActorIkModel.PelvisCompensation(_feetBuffer, _settings).PelvisDrop;
        _pelvisDrop = drop;
        if (MathF.Abs(drop) >= 1e-5f)
        {
            var pose = skeleton.GetBonePosePosition(_pelvisBone);
            var downLocal = (skelInvBasis * Vector3.Down).Normalized();
            int pelvisParent = skeleton.GetBoneParent(_pelvisBone);
            var parentBasisInv = pelvisParent >= 0
                ? skeleton.GetBoneGlobalPose(pelvisParent).Basis.Orthonormalized().Inverse()
                : Basis.Identity;
            var downInParent = (parentBasisInv * downLocal).Normalized();
            skeleton.SetBonePosePosition(_pelvisBone, pose + downInParent * drop);
        }

        if (_groundContacts.Count > 0)
        {
            var charBasis = _puppet != null && GodotObject.IsInstanceValid(_puppet)
                ? _puppet.GlobalTransform.Basis
                : skeleton.GlobalTransform.Basis;
            var upAxis = ActorIkSolvers.ResolveUpAxis(UpMode, ToNum(charBasis.Y));
            var planeCfg = GroundPlane.QuadrupedNarrowMode == QuadrupedNarrowMode
                ? GroundPlane
                : GroundPlane with { QuadrupedNarrowMode = QuadrupedNarrowMode };
            var alignment = ActorIkSolvers.ComputeGroundPlaneAlignment(_groundContacts, upAxis, ToNum(charBasis.X), planeCfg);
            if (alignment.Applied)
            {
                _pelvisGroundTiltRad = alignment.TiltAngleRad;
                var parent = skeleton.GetBoneParent(_pelvisBone);
                var parentRot = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
                var curGlobal = skeleton.GetBoneGlobalPose(_pelvisBone).Basis.GetRotationQuaternion();
                var tiltWorld = ToGodot(alignment.AlignmentRotation);
                var invRot = skelInvBasis.GetRotationQuaternion();
                var tiltLocal = (invRot * tiltWorld * invRot.Inverse()).Normalized();
                skeleton.SetBonePoseRotation(_pelvisBone, (parentRot.Inverse() * tiltLocal * curGlobal).Normalized());
            }
        }
    }

    private void ApplyLegs(Skeleton3D skeleton, Basis skelInvBasis, bool grounded)
    {
        if (!_hasLegs || !grounded) return;
        var charBasis = _puppet != null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalTransform.Basis
            : skeleton.GlobalTransform.Basis;
        var rightAxis = (skelInvBasis * charBasis.X).Normalized();
        var fwdWorld = (-charBasis.Z).Normalized();
        var upWorld = charBasis.Y.Normalized();
        var fwdLocal = ToSys((skelInvBasis * fwdWorld).Normalized());
        var upLocal = ToSys((skelInvBasis * upWorld).Normalized());
        for (int i = 0; i < _targetsBuffer.Count; i++)
        {
            var (chain, target) = _targetsBuffer[i];
            if (target.ContactWeight <= 0f) continue;

            // Ankle slope alignment runs independently of vertical leg delta early-returns, scaled by FootBlend.
            float footBlend = Math.Clamp(_settings.FootBlend, 0f, 1f);
            if (footBlend > 1e-4f)
            {
                var nWorld = ToGodot(new System.Numerics.Vector3(target.GroundNormal.X, target.GroundNormal.Y, target.GroundNormal.Z));
                float nFwd = (float)nWorld.Dot(fwdWorld);
                float nUp = (float)nWorld.Dot(upWorld);
                float slopePitch = MathF.Atan2(-nFwd, MathF.Max(1e-4f, nUp));
                float anklePitch = ActorIkSolvers.ClampAnkleAngle(slopePitch, FootGains) * target.ContactWeight * footBlend;
                if (MathF.Abs(anklePitch) > 1e-5f)
                    ApplyBonePitch(skeleton, chain.Foot, rightAxis, anklePitch);
            }

            var hipLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Hip).Origin);
            var kneeLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Knee).Origin);
            var footLocal = ToSys(skeleton.GetBoneGlobalPose(chain.Foot).Origin);
            float goalY = target.FootPosition.Y;
            if (MathF.Abs(goalY - footLocal.Y) < 1e-5f) continue;
            var delta = ActorIkModel.SolveLegDelta(new IkLegPose(hipLocal, kneeLocal, footLocal), chain.ThighLength, chain.ShinLength, goalY);
            if (!delta.Solved || (MathF.Abs(delta.HipDeltaRad) < 1e-6f && MathF.Abs(delta.KneeDeltaRad) < 1e-6f)) continue;

            var thighVec = kneeLocal - hipLocal;
            var shinVec = footLocal - kneeLocal;
            float curKnee = 0f;
            float curThighFromVertical = 0f;
            if (thighVec.LengthSquared > 1e-6f && shinVec.LengthSquared > 1e-6f)
                curKnee = MathF.Acos(Math.Clamp(IkVec3.Dot(thighVec.Normalized, shinVec.Normalized), -1f, 1f));
            if (thighVec.LengthSquared > 1e-6f)
            {
                var thighDir = thighVec.Normalized;
                curThighFromVertical = MathF.Atan2(IkVec3.Dot(thighDir, fwdLocal), -IkVec3.Dot(thighDir, upLocal));
            }
            float clampedKneeDelta = ActorIkSolvers.ClampKneeDelta(curKnee, delta.KneeDeltaRad, FootGains);
            float goalDrop = hipLocal.Y - goalY;
            float footFwd = IkVec3.Dot(footLocal - hipLocal, fwdLocal);
            float hipDelta = MathF.Abs(clampedKneeDelta - delta.KneeDeltaRad) > 1e-5f
                ? ActorIkSolvers.RecomputeHipDeltaForClampedKnee(chain.ThighLength, chain.ShinLength, curThighFromVertical, curKnee + clampedKneeDelta, goalDrop, footFwd)
                : delta.HipDeltaRad;
            ApplyBonePitch(skeleton, chain.Hip, rightAxis, hipDelta * target.ContactWeight);
            ApplyBonePitch(skeleton, chain.Knee, rightAxis, -clampedKneeDelta * target.ContactWeight);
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

    /// <summary>
    /// Applies per-bone asymmetric look-at with lead-in, gain smoothing, and optional eye-bone clamp.
    /// External callers outside this modifier can invoke <see cref="ActorIkSolvers.SolveHandIk"/>,
    /// <see cref="ActorIkSolvers.SolveDirectAt"/>, <see cref="ActorIkSolvers.SolveDirectAtChain"/>,
    /// and <see cref="ActorIkSolvers.SolveLimbCollisionAvoidance"/> directly.
    /// </summary>
    private void ApplyLookAt(Skeleton3D skeleton, Transform3D skelTransform, Basis skelInvBasis, float dt)
    {
        _lookAtOutOfLimit = false;
        if (_headBone < 0 || _headBone >= skeleton.GetBoneCount()) return;
        var bodyBasis = (_puppet != null && GodotObject.IsInstanceValid(_puppet)
            ? _puppet.GlobalTransform.Basis
            : skelTransform.Basis).Orthonormalized();
        var targetNode = (!_headTrackingEnabled || _settings.HeadTrackingDisabled) ? null : ResolveLookTargetNode();
        bool hasTarget = targetNode != null && GodotObject.IsInstanceValid(targetNode);
        var upLocal = (skelInvBasis * bodyBasis.Y).Normalized();
        var rightLocal = (skelInvBasis * bodyBasis.X).Normalized();
        var fwdNum = ToNum((-bodyBasis.Z).Normalized());
        var rightNum = ToNum(bodyBasis.X.Normalized());
        var upNum = ToNum(bodyBasis.Y.Normalized());
        var targetNum = hasTarget ? ToNum(targetNode!.GlobalPosition) : System.Numerics.Vector3.Zero;
        float spine = _settings.SpineShare;
        var maxUp = MathF.Max(0f, _settings.MaxPitchRad);
        var maxDown = MathF.Max(0f, -_settings.MinPitchRad);

        var baseLimits = new LookAtBoneLimits(_settings.MaxYawRad, _settings.MaxYawRad, maxUp, maxDown);
        float spineShare = spine * 0.5f;
        float headShare = (1f - spine) * 0.5f;
        ApplyLookBone(skeleton, skelTransform, _spineBone, ref _spineLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt,
            new LookAtBoneConfig { Limits = ActorIkSolvers.ScaleLimits(baseLimits, spineShare), Weight = spineShare, Gain = 0.2f, LeadInSeconds = 0.14f, Mode = LookMode });
        ApplyLookBone(skeleton, skelTransform, _chestBone, ref _chestLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt,
            new LookAtBoneConfig { Limits = ActorIkSolvers.ScaleLimits(baseLimits, spineShare), Weight = spineShare, Gain = 0.24f, LeadInSeconds = 0.12f, Mode = LookMode });
        ApplyLookBone(skeleton, skelTransform, _neckBone, ref _neckLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt,
            new LookAtBoneConfig { Limits = ActorIkSolvers.ScaleLimits(baseLimits, headShare), Weight = headShare, Gain = 0.3f, LeadInSeconds = 0.08f, Mode = LookMode });
        var headLimits = ActorIkSolvers.ScaleLimits(RadicleHeadLookAt?.Limits ?? baseLimits, headShare);
        var headGain = RadicleHeadLookAt?.Gain ?? 0.35f;
        var headLeadIn = RadicleHeadLookAt?.LeadInSeconds ?? 0.06f;
        ApplyLookBone(skeleton, skelTransform, _headBone, ref _headLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt,
            new LookAtBoneConfig { Limits = headLimits, Weight = headShare, Gain = headGain, LeadInSeconds = headLeadIn, Mode = LookMode });
        bool hasEyeController = _puppet != null && GodotObject.IsInstanceValid(_puppet)
            && _puppet.GetNodeOrNull<EyeBehaviorController>(nameof(EyeBehaviorController)) != null;
        if (!hasEyeController && (_leftEyeBone >= 0 || _rightEyeBone >= 0))
        {
            var eyeCfg = RadicleEyeLookAt ?? new LookAtBoneConfig { Limits = LookAtBoneLimits.DefaultEye, Weight = 0.5f, Gain = 0.6f, LeadInSeconds = 0.02f, Mode = LookMode, IsEyeBone = true };
            if (_leftEyeBone >= 0)
                ApplyLookBone(skeleton, skelTransform, _leftEyeBone, ref _leftEyeLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt, eyeCfg);
            if (_rightEyeBone >= 0 && _rightEyeBone != _leftEyeBone)
                ApplyLookBone(skeleton, skelTransform, _rightEyeBone, ref _rightEyeLookState, upLocal, rightLocal, fwdNum, rightNum, upNum, targetNum, hasTarget, dt, eyeCfg);
        }
    }

    private void ApplyLookBone(
        Skeleton3D skeleton,
        Transform3D skelTransform,
        int bone,
        ref LookAtBoneState state,
        Vector3 upLocal,
        Vector3 rightLocal,
        System.Numerics.Vector3 fwdNum,
        System.Numerics.Vector3 rightNum,
        System.Numerics.Vector3 upNum,
        System.Numerics.Vector3 targetNum,
        bool hasTarget,
        float dt,
        LookAtBoneConfig config)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount()) return;
        var boneWorldPos = (skelTransform * skeleton.GetBoneGlobalPose(bone).Origin);
        var res = ActorIkSolvers.SolveLookAtBone(
            ref state,
            ToNum(boneWorldPos),
            fwdNum,
            rightNum,
            upNum,
            targetNum,
            hasTarget,
            dt,
            config);
        _lookAtOutOfLimit |= res.OutOfLimit;
        ApplyChain(skeleton, bone, upLocal, rightLocal, res.YawRad, res.PitchRad);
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
        _headBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindHeadBone(_skeleton);
        _neckBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Neck", "NECK");
        _chestBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Chest", "CHEST");
        _spineBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Spine1", "Spine", "SPINE1");
        _pelvisBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "COM", "Pelvis", "Root");
        _leftEyeBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Leye", "Eye_L", "LeftEye");
        _rightEyeBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Reye", "Eye_R", "RightEye");
        if (_leftEyeBone < 0 && _rightEyeBone < 0)
            _leftEyeBone = OpenCommonwealth.Services.Hkx.SkeletonBoneLookup.FindBoneIgnoreCase(_skeleton, "Eye", "EyeBone");
        _probeUp = _headBone >= 0 ? 1f : 0f;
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
                        {
                            _cachedSettings = parsed;
                            WarnUnread(parsed);
                        }
                        else
                            _settingsSessionId = -1;
                        _settingsLoading = false;
                    }
                }
            });
        }
        return current;
    }

    private static void WarnUnread(IkSettings settings)
    {
        if (settings.FootIkDistanceMeters is null)
            GD.PushWarning($"ActorIkModifier: {IkGmsts.FootIkDistanceSetting} is unreadable; foot IK is off.");
        if (settings.HeadTurn is null)
            GD.PushWarning($"ActorIkModifier: the {IkGmsts.TurnSpeedMinSetting}..{IkGmsts.TurnMaxAngleSetting} settings are unreadable; heads turn at once.");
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
    private static System.Numerics.Vector3 ToNum(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static Quaternion ToGodot(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);
}
