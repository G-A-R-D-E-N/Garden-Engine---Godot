using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class ActorRagdoll : Node
{
    public const string NodeName = "ActorRagdoll";
    public const string SimulatorName = "RagdollSimulator";
    public const float MinBoneLength = 0.05f;
    public const float LeafBodyLength = 0.12f;
    public const float BodyRadiusRatio = 0.2f;
    public const float MinBodyRadius = 0.03f;
    public const float MaxBodyRadius = 0.12f;
    public const float MassPerMetre = 8f;
    public const float MinBodyMass = 0.5f;
    public const float SwingSpanDegrees = 45f;
    public const float TwistSpanDegrees = 30f;
    public const double SimulationSeconds = 8.0;
    private const double StartsDeadSimulationSeconds = 2.0;
    private const double MinRestCheckSeconds = 2.0;
    private const double StartsDeadMinRestCheckSeconds = 0.5;
    private const double RestPollInterval = 0.25;
    private const float RestLinearVelSq = 0.04f;
    private const float RestAngularVelSq = 0.09f;
    private const int RestPollMaxContactsReported = 4;
    private const ulong AutoReleaseSpacingFrames = 2UL;

    private static ulong s_lastAutoReleaseFrame = ulong.MaxValue;
    private static readonly ConditionalWeakTable<RagdollShapeSpec, Shape3D> CachedShapes = new();
    private static class JointPropNames
    {
        internal static readonly StringName BoneName = new("bone_name");
        internal static readonly StringName HingeLimitEnabled = new("joint_constraints/angular_limit_enabled");
        internal static readonly StringName HingeLimitLower = new("joint_constraints/angular_limit_lower");
        internal static readonly StringName HingeLimitUpper = new("joint_constraints/angular_limit_upper");
        internal static readonly StringName SwingSpan = new("joint_constraints/swing_span");
        internal static readonly StringName TwistSpan = new("joint_constraints/twist_span");
    }

    private Skeleton3D _skeleton = null!;
    private PhysicalBoneSimulator3D _simulator = null!;
    private RagdollRigSpec? _rigSpec;
    private double _age;
    private double _nextRestCheck = MinRestCheckSeconds;
    private double _nextPickRefit;
    private bool _pendingPickRefit;
    private bool _modifierHooked;
    private int _consecutiveRestPolls;
    private bool _startsDead;
    private bool _blasted;
    private bool _held;
    private bool _dragged;
    private bool _penetrationRecoveryPending;
    private float _maxWorldBoneSeparation = RagdollSafety.MinBoneSeparationMeters;
    private float _maxSkeletonBoneSeparation = RagdollSafety.MinBoneSeparationMeters;
    private float _maxStartsDeadDrift = RagdollSafety.StartsDeadMinCorpseDriftMeters;

    public bool Released { get; private set; }
    public bool PenetrationRecoveryPending => _penetrationRecoveryPending;
    public event Action<RagdollContactEvent>? ContactReported;
    internal (int Bone, Transform3D World)? RestedHips { get; private set; }
    public FrozenRagdollPose? LastFrozenPose { get; private set; }
    public bool Simulating => !Released && IsInstanceValid(_simulator) && _simulator.IsSimulatingPhysics();

    public void RequestPenetrationRecovery()
    {
        if (!Released)
            _penetrationRecoveryPending = true;
    }

    public static ActorRagdoll? Of(Node puppet) => GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<ActorRagdoll>(NodeName) : null;

    internal static double MassOf(Node? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return 0.0;
        if (Of(puppet) is { } ragdoll)
        {
            double liveMass = 0.0;
            foreach (var body in ragdoll.Bodies)
                if (IsInstanceValid(body) && double.IsFinite(body.Mass) && body.Mass > 0) liveMass += body.Mass;
            if (liveMass > 0.0) return liveMass;
        }
        return RadicleRagdollReader.ResolveForPuppet(puppet)?.TotalMass ?? 0.0;
    }

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec = null) =>
        Begin(puppet, rigSpec, false, default, 0f);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, bool temporary) =>
        Begin(puppet, rigSpec, temporary, default, 0f);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, Vector3 impulse, float impulseStrength, Vector3? hitLocation = null) =>
        Begin(puppet, rigSpec, false, impulse, impulseStrength, hitLocation);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, bool temporary, Vector3 impulse, float impulseStrength, Vector3? hitLocation = null)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        if (Of(puppet) is { } existing)
        {
            if (temporary && !existing.Temporary) existing.Temporary = true;
            if (!temporary && existing.Temporary)
            {
                existing.Temporary = false;
                CorpseBudget.Shared.Add(existing);
            }
            ApplyImpulse(existing._simulator, impulse, impulseStrength, hitLocation);
            return existing;
        }
        if (FindSkeleton(puppet) is not { } skeleton) return null;
        rigSpec ??= RadicleRagdollReader.ResolveForPuppet(puppet);
        bool startsDead = IsStartsDeadPuppet(puppet);
        if (Build(skeleton, rigSpec, startsDead) is not { } simulator) return null;
        var (maxWorldSep, maxSkelSep, maxDrift) = RagdollSafety.ComputeBoundsForSkeleton(skeleton);
        var ragdoll = new ActorRagdoll
        {
            Name = NodeName,
            _skeleton = skeleton,
            _simulator = simulator,
            _rigSpec = rigSpec,
            _maxWorldBoneSeparation = maxWorldSep,
            _maxSkeletonBoneSeparation = maxSkelSep,
            _maxStartsDeadDrift = maxDrift,
            Temporary = temporary,
        };
        var (initLinear, initAngular) = ReadInitialVelocity(puppet);
        puppet.AddChild(ragdoll);
        simulator.PhysicalBonesStartSimulation();
        ApplyInitialVelocity(simulator, initLinear, initAngular, startsDead);
        ApplyImpulse(simulator, impulse, impulseStrength, hitLocation);
        if (!temporary) CorpseBudget.Shared.Add(ragdoll);
        return ragdoll;
    }

    public void ApplyBlastImpulse(Vector3 direction, float force)
    {
        if (!double.IsFinite(force) || force <= 0) return;
        if ((Released || !IsInstanceValid(_simulator) || _simulator.IsQueuedForDeletion()) && !TryResumeForBlast()) return;
        var parts = new List<(PhysicalBone3D Bone, float PartMass)>();
        var totalPartMass = 0f;
        for (int i = 0, count = _simulator.GetChildCount(); i < count; i++)
        {
            if (_simulator.GetChild(i) is PhysicalBone3D bone && IsInstanceValid(bone))
            {
                var componentPartMass = (float)(CoreBonePartWeight(bone) * bone.Mass);
                parts.Add((bone, componentPartMass));
                totalPartMass += componentPartMass;
            }
        }
        if (parts.Count == 0 || !float.IsFinite(totalPartMass) || totalPartMass <= 0) return;
        var impulse = direction * force;
        bool wasStartsDead = _startsDead;
        foreach (var part in parts)
        {
            if (wasStartsDead)
                RagdollSafety.ApplyDamping(part.Bone, startsDead: false);
            part.Bone.ApplyCentralImpulse(impulse * (part.PartMass / totalPartMass));
        }
        _consecutiveRestPolls = 0;
        _startsDead = false;
        _blasted = true;
        _nextRestCheck = Math.Max(_nextRestCheck, MinRestCheckSeconds);
    }

    internal static ActorRagdoll? BeginDrag(Node puppet, float maxMass, out bool tooHeavy)
    {
        tooHeavy = false;
        var existing = Of(puppet);
        if ((existing ?? Begin(puppet)) is not { } ragdoll) return null;
        var wasReleased = ragdoll.Released;
        if (!ragdoll.Resume()) return null;
        if (!OpenCommonwealth.Services.Interaction.PlayerCarryRules.FitsMass(ragdoll.Bodies.Sum(body => (float)body.Mass), maxMass))
        {
            tooHeavy = true;
            if (wasReleased || existing is null) ragdoll.Release();
            return null;
        }
        ragdoll._held = true;
        ragdoll._dragged = true;
        ragdoll._startsDead = false;
        ragdoll._blasted = true;
        ragdoll.Temporary = false;
        foreach (var body in ragdoll.Bodies) RagdollSafety.ApplyDamping(body, startsDead: false);
        CorpseBudget.Shared.RemoveRagdoll(ragdoll);
        return ragdoll;
    }

    internal void EndDrag()
    {
        _held = false;
        _age = 0;
        _nextRestCheck = MinRestCheckSeconds;
        _nextPickRefit = 0;
        _consecutiveRestPolls = 0;
        if (!Released) CorpseBudget.Shared.Add(this);
    }

    internal IEnumerable<PhysicalBone3D> Bodies =>
        IsInstanceValid(_simulator) ? _simulator.GetChildren().OfType<PhysicalBone3D>() : [];

    private bool TryResumeForBlast()
    {
        if (!Released || !_startsDead || _age >= SimulationSeconds || !Resume()) return false;
        if (!Temporary) CorpseBudget.Shared.Add(this);
        return true;
    }

    private bool Resume()
    {
        if (!Released && IsInstanceValid(_simulator) && !_simulator.IsQueuedForDeletion()) return true;
        if (!IsInstanceValid(_skeleton) || GetParent() is not Node puppet) return false;
        DetachModifierHook();
        if (IsInstanceValid(_simulator))
        {
            if (_simulator.GetParent() == _skeleton)
                _skeleton.RemoveChild(_simulator);
            if (!_simulator.IsQueuedForDeletion())
                _simulator.QueueFree();
        }
        if (Build(_skeleton, _rigSpec ?? RadicleRagdollReader.ResolveForPuppet(puppet), false) is not { } rebuilt)
            return false;
        (_maxWorldBoneSeparation, _maxSkeletonBoneSeparation, _maxStartsDeadDrift) = RagdollSafety.ComputeBoundsForSkeleton(_skeleton);
        _simulator = rebuilt;
        Released = false;
        _held = false;
        _dragged = false;
        _penetrationRecoveryPending = false;
        RestedHips = null;
        LastFrozenPose = null;
        AttachModifierHook();
        SetProcess(true);
        _simulator.PhysicalBonesStartSimulation();
        return true;
    }

    internal bool ResumeReleased()
    {
        if (!Released) return IsInstanceValid(_simulator) && !_simulator.IsQueuedForDeletion();
        if (!Resume()) return false;
        _age = 0;
        _nextRestCheck = MinRestCheckSeconds;
        _nextPickRefit = 0;
        _consecutiveRestPolls = 0;
        if (!Temporary) CorpseBudget.Shared.Add(this);
        return true;
    }

    public void Push(Vector3 direction, float amount, bool amountIsMomentum)
    {
        var wasReleased = Released;
        if (!Resume()) return;
        if (wasReleased)
        {
            _age = 0;
            _nextRestCheck = MinRestCheckSeconds;
            _nextPickRefit = 0;
            _consecutiveRestPolls = 0;
            _startsDead = false;
            _blasted = true;
            if (!Temporary) CorpseBudget.Shared.Add(this);
        }
        var mass = amountIsMomentum ? Bodies.Sum(body => (float)body.Mass) : 1f;
        if (mass > 0f) ApplyImpulse(_simulator, direction, amount / mass);
    }

    private static float CoreBonePartWeight(PhysicalBone3D bone)
    {
        using var boneNameVar = bone.Get(JointPropNames.BoneName);
        var boneName = boneNameVar.AsString();
        var norm = string.IsNullOrWhiteSpace(boneName) ? "" : boneName.Trim().ToLowerInvariant();
        if (norm.Contains("spine", StringComparison.Ordinal) || norm.Contains("pelvis", StringComparison.Ordinal) || norm.Contains("chest", StringComparison.Ordinal)) return 1f;
        return 0.15f;
    }

    internal readonly List<int> SeveredBones = new();
    internal readonly List<(int Bone, int Parent, Transform3D RestPose, Transform3D Pose)> SeveredRest = new();
    internal Skeleton3D Skeleton => _skeleton;
    internal PhysicalBoneSimulator3D Simulator => _simulator;

    public bool Temporary { get; private set; }

    public static bool Sever(Node puppet, DismemberHit hit) => ActorRagdollDismemberment.Sever(puppet, hit);

    public static bool Sever(Node puppet, DismemberHit hit, SeverOptions options) =>
        ActorRagdollDismemberment.Sever(puppet, hit, options);

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin) =>
        ActorRagdollDismemberment.ApplyImpulse(puppet, magnitude, origin, false);

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin, bool lethal) =>
        ActorRagdollDismemberment.ApplyImpulse(puppet, magnitude, origin, lethal);

    internal static Skeleton3D? FindSkeletonFor(Node puppet) => FindSkeleton(puppet);

    private static (Vector3 Linear, Vector3 Angular) ReadInitialVelocity(Node puppet)
    {
        for (Node? current = puppet; current is not null && GodotObject.IsInstanceValid(current); current = current.GetParent())
        {
            if (current is CharacterBody3D cb)
                return (cb.Velocity, Vector3.Zero);
            if (current is RigidBody3D rb)
                return (rb.LinearVelocity, rb.AngularVelocity);
            if (current != puppet)
                break;
        }
        return (Vector3.Zero, Vector3.Zero);
    }

    private static void ApplyInitialVelocity(
        PhysicalBoneSimulator3D simulator,
        Vector3 linearVelocity,
        Vector3 angularVelocity,
        bool startsDead)
    {
        if (!IsInstanceValid(simulator)) return;
        var (safeLinear, safeAngular) = RagdollSafety.SanitizeInheritedVelocity(linearVelocity, angularVelocity, startsDead);
        if (safeLinear == Vector3.Zero && safeAngular == Vector3.Zero) return;
        for (int i = 0, count = simulator.GetChildCount(); i < count; i++)
        {
            if (simulator.GetChild(i) is not PhysicalBone3D bone || !IsInstanceValid(bone)) continue;
            bone.LinearVelocity = safeLinear;
            bone.AngularVelocity = safeAngular;
        }
    }

    private static void ApplyImpulse(PhysicalBoneSimulator3D simulator, Vector3 impulse, float strength, Vector3? hitLocation = null)
    {
        if (!IsInstanceValid(simulator) || impulse == Vector3.Zero || strength <= 0f || !float.IsFinite(strength)) return;
        var velocity = impulse.Normalized() * strength;
        for (int i = 0, count = simulator.GetChildCount(); i < count; i++)
        {
            if (simulator.GetChild(i) is not PhysicalBone3D bone || !IsInstanceValid(bone)) continue;
            if (hitLocation is { } point)
            {
                var offset = point - bone.GlobalPosition;
                float dist = (float)offset.Length();
                float weight = 1f / (1f + dist * 2f);
                bone.ApplyImpulse(velocity * (float)bone.Mass * weight, offset);
            }
            else
            {
                bone.ApplyCentralImpulse(velocity * bone.Mass);
            }
        }
    }

    public static void Settle(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (Of(puppet) is { } ragdoll)
        {
            var keepSevered = new List<int>(ragdoll.SeveredBones);
            ragdoll.Release(false);
            foreach (var bone in keepSevered)
            {
                if (FindSkeleton(puppet) is { } skeleton && bone >= 0 && bone < skeleton.GetBoneCount() && skeleton.GetBonePoseScale(bone).LengthSquared() < 1e-8f)
                    skeleton.SetBonePoseScale(bone, Vector3.Zero);
            }
            return;
        }
        FindSkeleton(puppet)?.ResetBonePoses();
    }

    public static void Reset(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (Of(puppet) is { } ragdoll)
        {
            ActorRagdollDismemberment.RestoreSeveredBones(ragdoll);
            ragdoll.Release(false);
            ActorRagdollDismemberment.RestoreSeveredBones(ragdoll);
            puppet.RemoveChild(ragdoll);
            ragdoll.QueueFree();
        }
        FindSkeleton(puppet)?.ResetBonePoses();
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        _startsDead = !_blasted && GetParent() is Node parent
            && parent.HasMeta(NpcPuppetSpawner.StartsDeadMeta)
            && !parent.HasMeta(ActorCombatPuppet.ResurrectedMeta);
        if (_startsDead && _nextRestCheck > StartsDeadMinRestCheckSeconds)
            _nextRestCheck = StartsDeadMinRestCheckSeconds;
        if (!Released && !Temporary) CorpseBudget.Shared.Add(this);
        if (!Released) AttachModifierHook();
        SetProcess(!Released);
    }

    public override void _Process(double delta) => Tick(delta);

    public override void _ExitTree()
    {
        DetachModifierHook();
        CorpseBudget.Shared.RemoveRagdoll(this);
        SetProcess(false);
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
            CorpseBudget.Shared.RemoveRagdoll(this);
        base._Notification(what);
    }

    public void Tick(double delta)
    {
        if (Released) return;
        double safeDelta = OpenCommonwealth.Core.SimulationTickClamp.ClampRenderDelta(delta);
        if (safeDelta <= 0.0) return;
        _age += safeDelta;
        if (!UpdateTemporaryState()) return;
        if (_penetrationRecoveryPending)
        {
            _penetrationRecoveryPending = false;
            ApplyPenetrationRecovery(safeDelta);
        }
        if (GetParent() is Node3D puppetNode
            && RagdollSafety.ClampAndDetectBlowup(_simulator, puppetNode, _startsDead, _maxWorldBoneSeparation, _maxStartsDeadDrift, out string blowupReason))
        {
            AbortBlownRagdoll(blowupReason);
            return;
        }
        RefitPickBodyIfDue();
        if (_held) return;
        double maxSim = _startsDead ? StartsDeadSimulationSeconds : SimulationSeconds;
        if (_age >= maxSim || GetParent() is Node3D { Visible: false })
        {
            TryAutoRelease();
            return;
        }
        if (_age >= _nextRestCheck)
        {
            _nextRestCheck = _age + RestPollInterval;
            if (IsSettledAtRest())
            {
                if (++_consecutiveRestPolls >= (_startsDead ? 1 : 2))
                    TryAutoRelease();
            }
            else
            {
                _consecutiveRestPolls = 0;
            }
        }
    }

    private bool UpdateTemporaryState()
    {
        if (!Temporary || GetParent() is not Node puppet || !GodotObject.IsInstanceValid(puppet))
            return true;
        var combat = ActorCombat.Of(puppet);
        if (combat is not null && combat.State.IsDead)
        {
            Temporary = false;
            CorpseBudget.Shared.Add(this);
            return true;
        }
        if (combat is null || !combat.State.KnockedDown)
        {
            Temporary = false;
            Reset(puppet);
            return false;
        }
        return true;
    }

    private void RefitPickBodyIfDue()
    {
        if (!Temporary && IsInstanceValid(_skeleton) && GetParent() is Node3D
            && NpcPickBodyRules.CorpseRefitDue(_age, ref _nextPickRefit))
            _pendingPickRefit = true;
    }

    private void ApplyPenetrationRecovery(double deltaSeconds)
    {
        if (!IsInsideTree() || !IsInstanceValid(_simulator)) return;
        var world = GetViewport()?.World3D;
        var space = world?.DirectSpaceState;
        if (space is null) return;
        float maxLin = _startsDead ? RagdollSafety.StartsDeadMaxLinearSpeedMps : RagdollSafety.MaxLinearSpeedMps;
        float probeHalf = RagdollSafety.DefaultPenetrationMaxPushMeters + MinBodyRadius;
        int count = _simulator.GetChildCount();
        var exclude = new Godot.Collections.Array<Rid>();
        for (int i = 0; i < count; i++)
        {
            if (_simulator.GetChild(i) is PhysicalBone3D rb && IsInstanceValid(rb))
                exclude.Add(rb.GetRid());
        }
        for (int i = 0; i < count; i++)
        {
            if (_simulator.GetChild(i) is not PhysicalBone3D bone || !IsInstanceValid(bone) || !bone.IsInsideTree())
                continue;
            Vector3 pos = bone.GlobalPosition;
            if (!pos.IsFinite()) continue;
            using var query = PhysicsRayQueryParameters3D.Create(
                pos + Vector3.Up * probeHalf,
                pos + Vector3.Down * MinBodyRadius,
                PhysicsLayers.PlayerMask);
            query.Exclude = exclude;
            using var hit = space.IntersectRay(query);
            if (hit.Count == 0) continue;
            using var hitPosVar = hit["position"];
            using var hitNormVar = hit["normal"];
            Vector3 hitPos = hitPosVar.AsVector3();
            Vector3 hitNorm = hitNormVar.AsVector3();
            // Only recover from upward-facing floor contacts penetrating the bone sphere.
            if (hitNorm.Y <= 0.1f || hitPos.Y + MinBodyRadius <= pos.Y) continue;
            float depth = (float)(hitPos.Y + MinBodyRadius - pos.Y);
            Vector3 nudge = RagdollSafety.ComputePenetrationRecoveryNudge(hitNorm, depth);
            if (nudge != Vector3.Zero)
            {
                bone.GlobalPosition = pos + nudge;
                bone.LinearVelocity = RagdollSafety.DampAndClampBoneSpeed(bone.LinearVelocity, maxLin, (float)deltaSeconds);
            }
        }
    }

    private void AttachModifierHook()
    {
        if (_modifierHooked || !IsInstanceValid(_simulator)) return;
        _simulator.ModificationProcessed += OnModifierProcessed;
        AttachBoneContactCallbacks();
        _modifierHooked = true;
    }

    private void DetachModifierHook()
    {
        DetachBoneContactCallbacks();
        if (!_modifierHooked) return;
        if (IsInstanceValid(_simulator))
            _simulator.ModificationProcessed -= OnModifierProcessed;
        _modifierHooked = false;
        _pendingPickRefit = false;
    }

    private void AttachBoneContactCallbacks()
    {
        if (!IsInstanceValid(_simulator)) return;
        for (int i = 0, count = _simulator.GetChildCount(); i < count; i++)
        {
            if (_simulator.GetChild(i) is RagdollPhysicalBone bone && IsInstanceValid(bone))
            {
                bone.ContactCallback = OnBoneContact;
                PhysicsServer3D.BodySetMaxContactsReported(bone.GetRid(), RestPollMaxContactsReported);
            }
        }
    }

    private void DetachBoneContactCallbacks()
    {
        if (!IsInstanceValid(_simulator)) return;
        for (int i = 0, count = _simulator.GetChildCount(); i < count; i++)
        {
            if (_simulator.GetChild(i) is RagdollPhysicalBone bone && IsInstanceValid(bone))
            {
                bone.ContactCallback = null;
                PhysicsServer3D.BodySetMaxContactsReported(bone.GetRid(), 0);
            }
        }
    }

    private void OnBoneContact(RagdollContactEvent contact)
    {
        if (!Released)
            ContactReported?.Invoke(contact);
    }

    private void OnModifierProcessed()
    {
        if (!_pendingPickRefit || Released || Temporary) return;
        _pendingPickRefit = false;
        if (IsInstanceValid(_skeleton) && GetParent() is Node3D pickPuppet)
            NpcPickBody.FitToCorpse(pickPuppet, _skeleton);
    }

    private bool IsSettledAtRest()
    {
        if (!IsInstanceValid(_simulator)) return true;
        int count = _simulator.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (_simulator.GetChild(i) is not PhysicalBone3D bone || !IsInstanceValid(bone)) continue;
            if (bone.LinearVelocity.LengthSquared() > RestLinearVelSq || bone.AngularVelocity.LengthSquared() > RestAngularVelSq)
                return false;
        }
        return true;
    }

    private void TryAutoRelease()
    {
        if (!IsInsideTree())
        {
            Release();
            return;
        }
        ulong frame = Engine.GetProcessFrames();
        if (s_lastAutoReleaseFrame != ulong.MaxValue && frame < s_lastAutoReleaseFrame + AutoReleaseSpacingFrames)
            return;
        s_lastAutoReleaseFrame = frame;
        Release();
    }

    public void Release(bool keepPose = true)
    {
        if (Released) return;
        Released = true;
        DetachModifierHook();
        if (IsInstanceValid(this)) SetProcess(false);
        CorpseBudget.Shared.RemoveRagdoll(this);
        if (keepPose && IsInstanceValid(_skeleton) && GetParent() is Node3D puppet)
        {
            FreezePose();
            if (_dragged) MovePuppetToCorpse(puppet);
            NpcPickBody.FitToCorpse(puppet, _skeleton);
        }
        if (IsInstanceValid(_simulator))
            RestedHips = ReadHips();
        if (keepPose)
            LastFrozenPose = CaptureFrozenPose();
        if (!IsInstanceValid(_simulator)) return;
        _simulator.PhysicalBonesStopSimulation();
        _simulator.QueueFree();
    }

    public FrozenRagdollPose? CaptureFrozenPose()
    {
        if (!IsInstanceValid(_skeleton)) return null;
        Vector3 hipsWorld = RestedHips?.World.Origin
            ?? (IsInstanceValid(_simulator) ? ReadHips()?.World.Origin : null)
            ?? (_skeleton.IsInsideTree() ? _skeleton.GlobalTransform.Origin : _skeleton.Transform.Origin);
        return CaptureSkeletonPose(_skeleton, hipsWorld);
    }

    public static FrozenRagdollPose? CaptureFrozenPose(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        if (Of(puppet) is { } ragdoll)
            return ragdoll.Released && ragdoll.LastFrozenPose is { } cached ? cached : ragdoll.CaptureFrozenPose();
        if (FindSkeleton(puppet) is not { } skeleton) return null;
        Vector3 hipsWorld = skeleton.IsInsideTree() ? skeleton.GlobalTransform.Origin : skeleton.Transform.Origin;
        return CaptureSkeletonPose(skeleton, hipsWorld);
    }

    public static bool RestoreFrozenPose(Node puppet, FrozenRagdollPose? pose)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !FrozenRagdollPose.IsFinite(pose) || pose!.Bones.Count == 0)
            return false;
        if (FindSkeleton(puppet) is not { } skeleton) return false;
        var matched = new List<(int Bone, Vector3 Pos, Quaternion Rot)>(pose.Bones.Count);
        foreach (var entry in pose.Bones)
        {
            if (string.IsNullOrWhiteSpace(entry.Name)) continue;
            int bone = skeleton.FindBone(entry.Name);
            if (bone < 0) continue;
            var pos = new Vector3(entry.PosX, entry.PosY, entry.PosZ);
            var rot = new Quaternion(entry.RotX, entry.RotY, entry.RotZ, entry.RotW);
            double lenSq = rot.LengthSquared();
            var normalized = double.IsFinite(lenSq) && lenSq > 1e-8 ? rot.Normalized() : Quaternion.Identity;
            matched.Add((bone, pos, normalized));
        }
        if (matched.Count == 0) return false;
        if (Of(puppet) is { } ragdoll && !ragdoll.Released)
            ragdoll.Release(keepPose: false);
        foreach (var (bone, pos, rot) in matched)
        {
            skeleton.SetBonePosePosition(bone, pos);
            skeleton.SetBonePoseRotation(bone, rot);
        }
        if (Of(puppet) is { } existing)
            existing.LastFrozenPose = pose;
        if (puppet is Node3D puppetNode && puppetNode.IsInsideTree())
            NpcPickBody.FitToCorpse(puppetNode, skeleton);
        return true;
    }

    private static FrozenRagdollPose? CaptureSkeletonPose(Skeleton3D skeleton, Vector3 hipsWorld)
    {
        int count = skeleton.GetBoneCount();
        if (count <= 0) return null;
        var bones = new List<FrozenBonePose>(count);
        for (int i = 0; i < count; i++)
        {
            string name = skeleton.GetBoneName(i);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var pos = skeleton.GetBonePosePosition(i);
            var rot = skeleton.GetBonePoseRotation(i);
            if (!pos.IsFinite() || !double.IsFinite(rot.X) || !double.IsFinite(rot.Y) || !double.IsFinite(rot.Z) || !double.IsFinite(rot.W))
                continue;
            double lenSq = rot.LengthSquared();
            var normalized = double.IsFinite(lenSq) && lenSq > 1e-8 ? rot.Normalized() : Quaternion.Identity;
            bones.Add(new FrozenBonePose(
                name,
                (float)pos.X, (float)pos.Y, (float)pos.Z,
                (float)normalized.X, (float)normalized.Y, (float)normalized.Z, (float)normalized.W));
        }
        if (bones.Count == 0) return null;
        float hx = double.IsFinite(hipsWorld.X) ? (float)hipsWorld.X : 0f;
        float hy = double.IsFinite(hipsWorld.Y) ? (float)hipsWorld.Y : 0f;
        float hz = double.IsFinite(hipsWorld.Z) ? (float)hipsWorld.Z : 0f;
        return new FrozenRagdollPose(hx, hy, hz, bones);
    }

    private void MovePuppetToCorpse(Node3D puppet)
    {
        _dragged = false;
        if (!puppet.IsInsideTree() || ReadHips() is not { } hips) return;
        var before = _skeleton.GlobalTransform;
        var reach = (float)_skeleton.GetBoneGlobalRest(hips.Bone).Origin.Length();
        var moved = puppet.GlobalPosition;
        moved.X = hips.World.Origin.X;
        moved.Z = hips.World.Origin.Z;
        if (ActorGetUp.GroundUnder(puppet, hips.World.Origin, reach) is { } ground) moved.Y = ground;
        puppet.GlobalPosition = moved;
        var back = (_skeleton.GlobalTransform.AffineInverse() * before).Origin;
        for (int i = 0, count = _skeleton.GetBoneCount(); i < count; i++)
            if (_skeleton.GetBoneParent(i) < 0) _skeleton.SetBonePosePosition(i, _skeleton.GetBonePosePosition(i) + back);
    }

    private (int Bone, Transform3D World)? ReadHips()
    {
        if (!IsInstanceValid(_skeleton)) return null;
        (int Bone, Transform3D World)? hips = null;
        var shallowest = int.MaxValue;
        for (int i = 0, count = _simulator.GetChildCount(); i < count; i++)
        {
            if (_simulator.GetChild(i) is not PhysicalBone3D body || !body.IsInsideTree()) continue;
            using var name = body.Get(JointPropNames.BoneName);
            var bone = _skeleton.FindBone(name.AsString());
            if (bone < 0) continue;
            var depth = 0;
            for (var parent = _skeleton.GetBoneParent(bone); parent >= 0; parent = _skeleton.GetBoneParent(parent)) depth++;
            if (depth >= shallowest) continue;
            shallowest = depth;
            hips = (bone, body.GlobalTransform * body.BodyOffset.AffineInverse());
        }
        return hips;
    }

    private void AbortBlownRagdoll(string reason)
    {
        if (Released) return;
        Released = true;
        DetachModifierHook();
        if (IsInstanceValid(this)) SetProcess(false);
        CorpseBudget.Shared.RemoveRagdoll(this);
        string skelName = IsInstanceValid(_skeleton) ? _skeleton.Name.ToString() : Name.ToString();
        GD.PushWarning($"[Ragdoll] {skelName}: aborted blown ragdoll ({reason}); resetting pose.");
        if (IsInstanceValid(_simulator))
        {
            _simulator.PhysicalBonesStopSimulation();
            _simulator.QueueFree();
        }
        if (IsInstanceValid(_skeleton))
        {
            ActorRagdollDismemberment.ResetBonePosesKeepingSevered(_skeleton, SeveredBones);
            if (GetParent() is Node3D puppet && IsInstanceValid(puppet))
                NpcPickBody.FitToCorpse(puppet, _skeleton);
        }
    }

    private void FreezePose()
    {
        int count = _skeleton.GetBoneCount();
        var global = new Transform3D[count];
        for (int i = 0; i < count; i++) global[i] = _skeleton.GetBoneGlobalPose(i);
        if (!RagdollSafety.AreSkeletonGlobalPosesValid(global, _maxSkeletonBoneSeparation, out string reason))
        {
            GD.PushWarning($"[Ragdoll] {_skeleton.Name}: rejected invalid ragdoll pose on freeze ({reason}); resetting pose.");
            ActorRagdollDismemberment.ResetBonePosesKeepingSevered(_skeleton, SeveredBones);
            return;
        }
        int degenerate = 0;
        for (int i = 0; i < count; i++)
        {
            int parent = _skeleton.GetBoneParent(i);
            if (parent < 0)
            {
                _skeleton.SetBonePose(i, global[i]);
                continue;
            }
            if (Math.Abs(global[parent].Basis.Determinant()) < 1e-6)
            {
                degenerate++;
                continue;
            }
            _skeleton.SetBonePose(i, global[parent].AffineInverse() * global[i]);
        }
        if (degenerate > 0)
            GD.PushWarning($"[Ragdoll] {_skeleton.Name}: {degenerate} bone(s) under a degenerate parent kept their previous local pose when the ragdoll pose was frozen.");
    }

    private static bool IsStartsDeadPuppet(Node puppet) =>
        puppet.HasMeta(NpcPuppetSpawner.StartsDeadMeta) && !puppet.HasMeta(ActorCombatPuppet.ResurrectedMeta);

    private static Skeleton3D? FindSkeleton(Node puppet)
    {
        int count = puppet.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = puppet.GetChild(i);
            if (child is Skeleton3D skeleton) return skeleton;
            if (FindSkeleton(child) is { } nested) return nested;
        }
        return null;
    }

    private static (Vector3 Direction, float Length)? Segment(Skeleton3D skeleton, int bone)
    {
        Vector3 tip = Vector3.Zero;
        float best = 0f;
        int[] children = skeleton.GetBoneChildren(bone);
        foreach (int child in children)
        {
            var offset = skeleton.GetBoneRest(child).Origin;
            float length = (float)offset.Length();
            if (length > best) { best = length; tip = offset; }
        }
        if (best >= MinBoneLength) return (tip / best, best);
        if (children.Length > 0 || skeleton.GetBoneParent(bone) < 0) return null;
        var rest = skeleton.GetBoneRest(bone);
        float own = (float)rest.Origin.Length();
        return own >= MinBoneLength ? (rest.Basis.Inverse() * (rest.Origin / own), LeafBodyLength) : null;
    }

    private static PhysicalBoneSimulator3D? Build(Skeleton3D skeleton, RagdollRigSpec? rigSpec = null, bool startsDead = false)
    {
        var bodies = new List<PhysicalBone3D>();
        int boneCount = skeleton.GetBoneCount();
        if (rigSpec is not null && rigSpec.BodyCount > 0)
        {
            for (int bone = 0; bone < boneCount; bone++)
            {
                string boneName = skeleton.GetBoneName(bone);
                if (IsSevered(skeleton, bone)) continue;
                if (rigSpec.TryGetBody(boneName, out var spec) && spec.Shapes.Count > 0
                    && MakeBodyFromSpec(skeleton, bone, spec, startsDead) is { } authored)
                {
                    bodies.Add(authored);
                }
            }
        }
        if (bodies.Count == 0)
        {
            for (int bone = 0; bone < boneCount; bone++)
            {
                string boneName = skeleton.GetBoneName(bone);
                if (IsSevered(skeleton, bone) || RagdollSafety.ShouldSkipFallbackBone(boneName))
                    continue;
                if (Segment(skeleton, bone) is { } segment)
                    bodies.Add(MakeBody(skeleton, bone, segment, startsDead));
            }
        }
        if (bodies.Count == 0) return null;
        var simulator = new PhysicalBoneSimulator3D { Name = SimulatorName };
        skeleton.AddChild(simulator);
        foreach (var body in bodies) simulator.AddChild(body);
        return simulator;
    }

    private static bool IsSevered(Skeleton3D skeleton, int bone) =>
        Math.Abs(skeleton.GetBoneGlobalPose(bone).Basis.Determinant()) < 1e-9;

    private static PhysicalBone3D? MakeBodyFromSpec(Skeleton3D skeleton, int bone, RagdollBodySpec spec, bool startsDead)
    {
        var collisionShapes = new List<CollisionShape3D>();
        foreach (var shapeSpec in spec.Shapes)
        {
            if (BuildCollisionShape(shapeSpec) is { } col)
                collisionShapes.Add(col);
        }
        if (collisionShapes.Count == 0) return null;

        Vector3 safeOrigin = spec.Origin.IsFinite() ? spec.Origin : Vector3.Zero;
        string boneName = skeleton.GetBoneName(bone);
        var body = new RagdollPhysicalBone
        {
            Name = $"Body{bone}",
            CachedBoneName = boneName,
            Mass = Math.Max(MinBodyMass, spec.Mass),
            BodyOffset = new Transform3D(RagdollSafety.ToBasisOrIdentity(spec.Basis), safeOrigin),
        };
        RagdollSafety.ConfigurePhysicalBone(body, startsDead);
        foreach (var col in collisionShapes) body.AddChild(col);
        body.Set(JointPropNames.BoneName, boneName);
        ApplyJoint(body, spec.Joint);
        return body;
    }

    private static CollisionShape3D? BuildCollisionShape(RagdollShapeSpec shape)
    {
        var resource = GetOrBuildShapeResource(shape);
        if (resource is null) return null;
        return new CollisionShape3D
        {
            Shape = resource,
            Transform = ShapeLocalTransform(shape),
        };
    }

    private static Shape3D? GetOrBuildShapeResource(RagdollShapeSpec shape)
    {
        if (CachedShapes.TryGetValue(shape, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;
        Shape3D? built = BuildShapeResource(shape);
        if (built is not null) CachedShapes.AddOrUpdate(shape, built);
        return built;
    }

    private static Shape3D? BuildShapeResource(RagdollShapeSpec shape)
    {
        if (shape.Kind == RagdollShapeKind.Box)
        {
            var size = shape.HalfExtents * 2f;
            return size.X > 1e-4f && size.Y > 1e-4f && size.Z > 1e-4f ? new BoxShape3D { Size = size } : null;
        }
        if (shape.Kind == RagdollShapeKind.Sphere)
            return shape.Radius > 1e-4f ? new SphereShape3D { Radius = shape.Radius } : null;
        if (shape.Kind == RagdollShapeKind.Capsule)
        {
            float radius = Math.Max(MinBodyRadius, shape.Radius);
            float length = (float)(shape.PointB - shape.PointA).Length();
            return new CapsuleShape3D { Radius = radius, Height = Math.Max(length + 2f * radius, radius * 2f) };
        }
        if (shape.Kind == RagdollShapeKind.ConvexHull)
        {
            if (shape.Points is null || shape.Points.Length < 12) return null;
            var pts = new Vector3[shape.Points.Length / 3];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new Vector3(shape.Points[i * 3], shape.Points[i * 3 + 1], shape.Points[i * 3 + 2]);
            return new ConvexPolygonShape3D { Points = pts };
        }
        return null;
    }

    private static Transform3D ShapeLocalTransform(RagdollShapeSpec shape)
    {
        if (shape.Kind == RagdollShapeKind.Sphere)
            return new Transform3D(Basis.Identity, shape.Origin);
        if (shape.Kind == RagdollShapeKind.Capsule)
        {
            var axis = shape.PointB - shape.PointA;
            float length = (float)axis.Length();
            var centre = (shape.PointA + shape.PointB) * 0.5f;
            Basis basis = length > 1e-5f
                ? new Basis(new Quaternion(Vector3.Up, axis / length))
                : RagdollSafety.ToBasisOrIdentity(shape.Basis);
            return new Transform3D(basis, length > 1e-5f ? centre : shape.Origin);
        }
        return new Transform3D(RagdollSafety.ToBasisOrIdentity(shape.Basis), shape.Origin);
    }

    private static void ApplyJoint(PhysicalBone3D body, RagdollJointSpec joint)
    {
        if (RagdollSafety.TryComposeJointFrame(joint, out Transform3D jointOffset))
        {
            // Godot's PhysicalBone3D derives JointOffset.Origin from BodyOffset.AffineInverse(),
            // so apply only the composed orthonormal basis here and preserve the authored pivot.
            body.JointOffset = new Transform3D(jointOffset.Basis, Vector3.Zero);
            if (body is RagdollPhysicalBone ragdollBone)
                ragdollBone.AuthoredJointPivot = jointOffset.Origin;
        }
        if (joint.Kind == RagdollJointKind.Hinge)
        {
            body.JointType = PhysicalBone3D.JointTypeEnum.Hinge;
            body.Set(JointPropNames.HingeLimitEnabled, true);
            body.Set(JointPropNames.HingeLimitLower, joint.HingeLowerDegrees);
            body.Set(JointPropNames.HingeLimitUpper, joint.HingeUpperDegrees);
            return;
        }
        if (joint.Kind == RagdollJointKind.Pin)
        {
            body.JointType = PhysicalBone3D.JointTypeEnum.Pin;
            return;
        }
        body.JointType = PhysicalBone3D.JointTypeEnum.Cone;
        body.Set(JointPropNames.SwingSpan, joint.SwingSpanDegrees);
        body.Set(JointPropNames.TwistSpan, joint.TwistSpanDegrees);
    }

    private static PhysicalBone3D MakeBody(Skeleton3D skeleton, int bone, (Vector3 Direction, float Length) segment, bool startsDead)
    {
        float radius = Math.Clamp(segment.Length * BodyRadiusRatio, MinBodyRadius, MaxBodyRadius);
        string boneName = skeleton.GetBoneName(bone);
        var body = new RagdollPhysicalBone
        {
            Name = $"Body{bone}",
            CachedBoneName = boneName,
            Mass = Math.Max(MinBodyMass, segment.Length * MassPerMetre),
            BodyOffset = new Transform3D(new Basis(new Quaternion(Vector3.Up, segment.Direction)), segment.Direction * (segment.Length * 0.5f)),
        };
        RagdollSafety.ConfigurePhysicalBone(body, startsDead);
        body.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = radius, Height = Math.Max(segment.Length, radius * 2f) } });
        body.Set(JointPropNames.BoneName, boneName);
        ApplyJoint(body, RadicleRagdollReader.InferJointSpec(boneName));
        return body;
    }
}

public readonly record struct RagdollContactEvent(
    string BoneName,
    Vector3 Position,
    Vector3 Normal,
    float Impulse);

public partial class RagdollPhysicalBone : PhysicalBone3D
{
    private static readonly StringName BoneNameProp = new("bone_name");
    internal Action<RagdollContactEvent>? ContactCallback;
    internal string CachedBoneName = "";
    internal Vector3 AuthoredJointPivot;

    public override void _IntegrateForces(PhysicsDirectBodyState3D state)
    {
        base._IntegrateForces(state);
        var callback = ContactCallback;
        if (callback is null) return;
        int contactCount = state.GetContactCount();
        if (contactCount <= 0) return;

        int bestIdx = 0;
        float bestImpulse = 0f;
        for (int i = 0; i < contactCount; i++)
        {
            float imp = (float)state.GetContactImpulse(i).Length();
            if (float.IsFinite(imp) && imp >= bestImpulse)
            {
                bestImpulse = imp;
                bestIdx = i;
            }
        }
        if (string.IsNullOrEmpty(CachedBoneName))
        {
            using var boneNameVar = Get(BoneNameProp);
            CachedBoneName = boneNameVar.AsString();
        }
        callback(new RagdollContactEvent(
            CachedBoneName,
            state.GetContactLocalPosition(bestIdx),
            state.GetContactLocalNormal(bestIdx),
            bestImpulse));
    }
}

public enum RagdollShapeKind
{
    Capsule,
    Box,
    Sphere,
    ConvexHull,
}

public sealed record RagdollShapeSpec(
    RagdollShapeKind Kind,
    Vector3 Origin,
    float[]? Basis = null,
    Vector3 HalfExtents = default,
    float Radius = 0f,
    Vector3 PointA = default,
    Vector3 PointB = default,
    float[]? Points = null);

public sealed record RagdollBodySpec(
    string BoneName,
    float Mass,
    Vector3 Origin,
    float[]? Basis,
    IReadOnlyList<RagdollShapeSpec> Shapes,
    RagdollJointSpec Joint);

public sealed record HkxRagdollBodyInput(
    int BodyId,
    int BoneIndex,
    string? BoneName,
    float Mass,
    Vector3 Origin,
    float[]? Basis,
    IReadOnlyList<RagdollShapeSpec> Shapes);

public sealed class RagdollRigSpec
{
    private readonly Dictionary<string, RagdollBodySpec> _bodies;

    public RagdollRigSpec(IEnumerable<RagdollBodySpec> bodies)
    {
        _bodies = new Dictionary<string, RagdollBodySpec>(StringComparer.OrdinalIgnoreCase);
        foreach (var body in bodies)
        {
            if (!string.IsNullOrWhiteSpace(body.BoneName))
                _bodies[body.BoneName] = body;
        }
    }

    public int BodyCount => _bodies.Count;

    public double TotalMass
    {
        get
        {
            double total = 0.0;
            foreach (var body in _bodies.Values)
            {
                float mass = Math.Max(ActorRagdoll.MinBodyMass, body.Mass);
                if (double.IsFinite(mass) && mass > 0.0) total += mass;
            }
            return total;
        }
    }

    public bool TryGetBody(string boneName, out RagdollBodySpec body) =>
        _bodies.TryGetValue(boneName, out body!);
}

public sealed class CorpseBudget
{
    public const int DefaultMaxRagdolls = 16;

    public static CorpseBudget Shared { get; } = new();

    private readonly List<ActorRagdoll> _live = new();

    public int LiveLimit { get; set; } = DefaultMaxRagdolls;
    public int Count => _live.Count;

    public void Add(ActorRagdoll ragdoll)
    {
        if (_live.Contains(ragdoll)) return;
        _live.Add(ragdoll);
        while (LiveLimit > 0 && _live.Count > LiveLimit)
        {
            var oldest = _live[0];
            _live.RemoveAt(0);
            if (GodotObject.IsInstanceValid(oldest)) oldest.Release();
        }
    }

    public void RemoveRagdoll(ActorRagdoll ragdoll) => _live.Remove(ragdoll);
}
