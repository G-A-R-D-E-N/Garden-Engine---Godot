using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services;
using HkxFile = Radicle.Interop.HkxFile;
using NifFile = Radicle.Interop.NifFile;
using PlainCollision = Radicle.Interop.PlainCollision;
using PlainCollisionShape = Radicle.Interop.PlainCollisionShape;
using PlainCollisionShapeKind = Radicle.Interop.PlainCollisionShapeKind;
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

    private static readonly ConditionalWeakTable<RagdollShapeSpec, Shape3D> CachedShapes = new();
    private static readonly StringName BoneNameProp = new("bone_name");
    private static readonly StringName HingeLimitEnabledProp = new("joint_constraints/angular_limit_enabled");
    private static readonly StringName HingeLimitLowerProp = new("joint_constraints/angular_limit_lower");
    private static readonly StringName HingeLimitUpperProp = new("joint_constraints/angular_limit_upper");
    private static readonly StringName SwingSpanProp = new("joint_constraints/swing_span");
    private static readonly StringName TwistSpanProp = new("joint_constraints/twist_span");

    private Skeleton3D _skeleton = null!;
    private PhysicalBoneSimulator3D _simulator = null!;
    private double _age;

    public bool Released { get; private set; }
    public bool Simulating => !Released && IsInstanceValid(_simulator) && _simulator.IsSimulatingPhysics();

    public static ActorRagdoll? Of(Node puppet) => GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<ActorRagdoll>(NodeName) : null;

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec = null) =>
        Begin(puppet, rigSpec, false, default, 0f);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, bool temporary) =>
        Begin(puppet, rigSpec, temporary, default, 0f);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, Vector3 impulse, float impulseStrength) =>
        Begin(puppet, rigSpec, false, impulse, impulseStrength);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec, bool temporary, Vector3 impulse, float impulseStrength)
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
            ApplyImpulse(existing._simulator, impulse, impulseStrength);
            return existing;
        }
        if (FindSkeleton(puppet) is not { } skeleton) return null;
        rigSpec ??= RadicleRagdollReader.ResolveForPuppet(puppet);
        if (Build(skeleton, rigSpec) is not { } simulator) return null;
        var ragdoll = new ActorRagdoll { Name = NodeName, _skeleton = skeleton, _simulator = simulator, Temporary = temporary };
        puppet.AddChild(ragdoll);
        simulator.PhysicalBonesStartSimulation();
        ApplyImpulse(simulator, impulse, impulseStrength);
        if (!temporary) CorpseBudget.Shared.Add(ragdoll);
        return ragdoll;
    }

    public void ApplyBlastImpulse(Vector3 direction, float force)
    {
        if (!double.IsFinite(force) || force <= 0) return;
        if (!IsInstanceValid(_simulator)) return;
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
        foreach (var part in parts) part.Bone.ApplyCentralImpulse(impulse * (part.PartMass / totalPartMass));
    }

    private static float CoreBonePartWeight(PhysicalBone3D bone)
    {
        using var boneNameVar = bone.Get(BoneNameProp);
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

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin) =>
        ActorRagdollDismemberment.ApplyImpulse(puppet, magnitude, origin, false);

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin, bool lethal) =>
        ActorRagdollDismemberment.ApplyImpulse(puppet, magnitude, origin, lethal);

    internal static Skeleton3D? FindSkeletonFor(Node puppet) => FindSkeleton(puppet);

    private static void ApplyImpulse(PhysicalBoneSimulator3D simulator, Vector3 impulse, float strength)
    {
        if (!IsInstanceValid(simulator) || impulse == Vector3.Zero || strength <= 0f || !float.IsFinite(strength)) return;
        var velocity = impulse.Normalized() * strength;
        for (int i = 0, count = simulator.GetChildCount(); i < count; i++)
        {
            if (simulator.GetChild(i) is not PhysicalBone3D bone || !IsInstanceValid(bone)) continue;
            bone.ApplyCentralImpulse(velocity * bone.Mass);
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
        if (!Released && !Temporary) CorpseBudget.Shared.Add(this);
        SetProcess(!Released);
    }

    public override void _Process(double delta) => Tick(delta);

    public override void _ExitTree()
    {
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
        if (Temporary && GetParent() is Node puppet && GodotObject.IsInstanceValid(puppet))
        {
            var combat = ActorCombat.Of(puppet);
            if (combat is not null && combat.State.IsDead)
            {
                Temporary = false;
                CorpseBudget.Shared.Add(this);
            }
            else if (combat is null || !combat.State.KnockedDown)
            {
                Temporary = false;
                Reset(puppet);
                return;
            }
        }
        if (_age >= SimulationSeconds || GetParent() is Node3D { Visible: false }) Release();
    }

    public void Release(bool keepPose = true)
    {
        if (Released) return;
        Released = true;
        if (IsInstanceValid(this)) SetProcess(false);
        CorpseBudget.Shared.RemoveRagdoll(this);
        if (keepPose && IsInstanceValid(_skeleton) && GetParent() is Node3D puppet)
        {
            FreezePose();
            NpcPickBody.FitToCorpse(puppet, _skeleton);
        }
        if (!IsInstanceValid(_simulator)) return;
        _simulator.PhysicalBonesStopSimulation();
        _simulator.QueueFree();
    }

    private void FreezePose()
    {
        int count = _skeleton.GetBoneCount();
        var global = new Transform3D[count];
        for (int i = 0; i < count; i++) global[i] = _skeleton.GetBoneGlobalPose(i);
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

    private static PhysicalBoneSimulator3D? Build(Skeleton3D skeleton, RagdollRigSpec? rigSpec = null)
    {
        var bodies = new List<PhysicalBone3D>();
        int boneCount = skeleton.GetBoneCount();
        for (int bone = 0; bone < boneCount; bone++)
        {
            string boneName = skeleton.GetBoneName(bone);
            if (rigSpec is not null && rigSpec.TryGetBody(boneName, out var spec) && spec.Shapes.Count > 0)
            {
                if (MakeBodyFromSpec(skeleton, bone, spec) is { } authored)
                {
                    bodies.Add(authored);
                    continue;
                }
            }
            if (Segment(skeleton, bone) is { } segment)
                bodies.Add(MakeBody(skeleton, bone, segment));
        }
        if (bodies.Count == 0) return null;
        var simulator = new PhysicalBoneSimulator3D { Name = SimulatorName };
        skeleton.AddChild(simulator);
        foreach (var body in bodies) simulator.AddChild(body);
        return simulator;
    }

    private static PhysicalBone3D? MakeBodyFromSpec(Skeleton3D skeleton, int bone, RagdollBodySpec spec)
    {
        var collisionShapes = new List<CollisionShape3D>();
        foreach (var shapeSpec in spec.Shapes)
        {
            if (BuildCollisionShape(shapeSpec) is { } col)
                collisionShapes.Add(col);
        }
        if (collisionShapes.Count == 0) return null;

        var body = new PhysicalBone3D
        {
            Name = $"Body{bone}",
            Mass = Math.Max(MinBodyMass, spec.Mass),
            BodyOffset = new Transform3D(ToBasisOrIdentity(spec.Basis), spec.Origin),
        };
        foreach (var col in collisionShapes) body.AddChild(col);
        body.Set(BoneNameProp, skeleton.GetBoneName(bone));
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
                : ToBasisOrIdentity(shape.Basis);
            return new Transform3D(basis, length > 1e-5f ? centre : shape.Origin);
        }
        return new Transform3D(ToBasisOrIdentity(shape.Basis), shape.Origin);
    }

    private static Basis ToBasisOrIdentity(float[]? m)
    {
        if (m is null || m.Length < 9) return Basis.Identity;
        return new Basis(
            new Vector3(m[0], m[3], m[6]),
            new Vector3(m[1], m[4], m[7]),
            new Vector3(m[2], m[5], m[8]));
    }

    private static void ApplyJoint(PhysicalBone3D body, RagdollJointSpec joint)
    {
        if (joint.Kind == RagdollJointKind.Hinge)
        {
            body.JointType = PhysicalBone3D.JointTypeEnum.Hinge;
            body.Set(HingeLimitEnabledProp, true);
            body.Set(HingeLimitLowerProp, joint.HingeLowerDegrees);
            body.Set(HingeLimitUpperProp, joint.HingeUpperDegrees);
            return;
        }
        if (joint.Kind == RagdollJointKind.Pin)
        {
            body.JointType = PhysicalBone3D.JointTypeEnum.Pin;
            return;
        }
        body.JointType = PhysicalBone3D.JointTypeEnum.Cone;
        body.Set(SwingSpanProp, joint.SwingSpanDegrees);
        body.Set(TwistSpanProp, joint.TwistSpanDegrees);
    }

    private static PhysicalBone3D MakeBody(Skeleton3D skeleton, int bone, (Vector3 Direction, float Length) segment)
    {
        float radius = Math.Clamp(segment.Length * BodyRadiusRatio, MinBodyRadius, MaxBodyRadius);
        string boneName = skeleton.GetBoneName(bone);
        var body = new PhysicalBone3D
        {
            Name = $"Body{bone}",
            Mass = Math.Max(MinBodyMass, segment.Length * MassPerMetre),
            BodyOffset = new Transform3D(new Basis(new Quaternion(Vector3.Up, segment.Direction)), segment.Direction * (segment.Length * 0.5f)),
        };
        body.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = radius, Height = Math.Max(segment.Length, radius * 2f) } });
        body.Set(BoneNameProp, boneName);
        ApplyJoint(body, RadicleRagdollReader.InferJointSpec(boneName));
        return body;
    }
}

public enum RagdollShapeKind
{
    Capsule,
    Box,
    Sphere,
    ConvexHull,
}

public enum RagdollJointKind
{
    Cone,
    Hinge,
    Pin,
}

public enum HkxRagdollConstraintKind
{
    Unknown,
    Fixed,
    Hinge,
    LimitedHinge,
    BallAndSocket,
    Ragdoll,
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

public sealed record RagdollJointSpec(
    RagdollJointKind Kind,
    float SwingSpanDegrees = ActorRagdoll.SwingSpanDegrees,
    float TwistSpanDegrees = ActorRagdoll.TwistSpanDegrees,
    float HingeLowerDegrees = -90f,
    float HingeUpperDegrees = 90f);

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

public sealed record HkxRagdollConstraintInput(
    HkxRagdollConstraintKind Kind,
    int ChildBodyId,
    string? ChildBoneName = null,
    float MinAngleRadians = 0f,
    float MaxAngleRadians = 0f,
    float? ConeMaxAngleRadians = null,
    float? PlaneMinAngleRadians = null,
    float? PlaneMaxAngleRadians = null,
    float? TwistMinAngleRadians = null,
    float? TwistMaxAngleRadians = null);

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

    public bool TryGetBody(string boneName, out RagdollBodySpec body) =>
        _bodies.TryGetValue(boneName, out body!);
}

public static class RadicleRagdollReader
{
    public const string DefaultHumanSkeletonNif = "meshes/actors/character/characterassets/skeleton.nif";
    public const string SkeletonNifMeta = "fo4_skeleton_nif";
    private const float RadToDeg = 180f / MathF.PI;

    private static readonly ConcurrentDictionary<(int SessionId, string Entry), RagdollRigSpec?> Cache = new();
    private static int _cachedSessionId = int.MinValue;

    public static RagdollRigSpec? ResolveForPuppet(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GameLoader.HasLoadOrder) return null;
        int session = GameLoader.SessionId;
        if (System.Threading.Interlocked.Exchange(ref _cachedSessionId, session) != session)
            Cache.Clear();
        string entry = DefaultHumanSkeletonNif;
        if (puppet.HasMeta(SkeletonNifMeta))
        {
            using var meta = puppet.GetMeta(SkeletonNifMeta);
            entry = meta.AsString();
        }
        if (string.IsNullOrWhiteSpace(entry)) return null;
        return Cache.GetOrAdd((session, entry.ToLowerInvariant()), static key => TryLoadFromArchives(key.Entry));
    }

    private static RagdollRigSpec? TryLoadFromArchives(string entry)
    {
        try
        {
            var bytes = GameLoader.RadicleArchives.Read(entry);
            if (bytes is null || bytes.Length == 0) return null;
            return FromNifBytes(bytes);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    public static RagdollRigSpec? FromNifBytes(ReadOnlySpan<byte> nifBytes, IReadOnlyList<HkxRagdollConstraintInput>? constraints = null)
    {
        if (nifBytes.IsEmpty) return null;
        var nif = NifFile.FromBytes(nifBytes);
        var plain = PlainCollision.FromBytes(nifBytes);
        if (plain.Bodies.Count == 0) return null;

        var constraintsByBone = IndexConstraintsByBone(constraints);
        var bodies = new List<RagdollBodySpec>();
        foreach (var body in plain.Bodies)
        {
            if (body.Owner is not { } owner) continue;
            if (owner.TargetNodeIndex < 0 || owner.TargetNodeIndex >= nif.Nodes.Count) continue;
            string boneName = nif.Nodes[owner.TargetNodeIndex].Name;
            if (string.IsNullOrWhiteSpace(boneName)) continue;

            var shapes = new List<RagdollShapeSpec>();
            foreach (var shape in body.Shapes)
            {
                if (ConvertPlainShape(shape) is { } spec)
                    shapes.Add(spec);
            }
            if (shapes.Count == 0) continue;

            float mass = body.Mass is > 0f and var m && float.IsFinite(m) ? Math.Max(ActorRagdoll.MinBodyMass, m) : ActorRagdoll.MinBodyMass;
            var joint = constraintsByBone.TryGetValue(boneName, out var c) ? MapConstraint(c) : InferJointSpec(boneName);
            bodies.Add(new RagdollBodySpec(boneName, mass, ToGodot(body.Origin), body.Basis, shapes, joint));
        }

        return bodies.Count > 0 ? new RagdollRigSpec(bodies) : null;
    }

    public static RagdollRigSpec? FromHkxSkeleton(
        ReadOnlySpan<byte> hkxBytes,
        IReadOnlyList<HkxRagdollBodyInput> bodies,
        IReadOnlyList<HkxRagdollConstraintInput>? constraints = null)
    {
        if (hkxBytes.IsEmpty || bodies.Count == 0) return null;
        var skeleton = HkxFile.FromBytes(hkxBytes).Skeleton;
        var boneNames = skeleton is not null
            ? Array.ConvertAll(skeleton.Bones, b => b.Name)
            : Array.Empty<string>();
        return FromSkeletonBones(boneNames, bodies, constraints);
    }

    public static RagdollRigSpec? FromSkeletonBones(
        IReadOnlyList<string> boneNames,
        IReadOnlyList<HkxRagdollBodyInput> bodies,
        IReadOnlyList<HkxRagdollConstraintInput>? constraints = null)
    {
        if (bodies.Count == 0) return null;
        var constraintsByBody = new Dictionary<int, HkxRagdollConstraintInput>();
        var constraintsByBone = IndexConstraintsByBone(constraints);
        if (constraints is not null)
        {
            foreach (var c in constraints)
            {
                if (c.ChildBodyId >= 0) constraintsByBody[c.ChildBodyId] = c;
            }
        }

        var mapped = new List<RagdollBodySpec>();
        foreach (var body in bodies)
        {
            string? boneName = !string.IsNullOrWhiteSpace(body.BoneName)
                ? body.BoneName
                : (body.BoneIndex >= 0 && body.BoneIndex < boneNames.Count ? boneNames[body.BoneIndex] : null);
            if (string.IsNullOrWhiteSpace(boneName) || body.Shapes.Count == 0) continue;

            RagdollJointSpec joint;
            if (constraintsByBody.TryGetValue(body.BodyId, out var byId))
                joint = MapConstraint(byId);
            else if (constraintsByBone.TryGetValue(boneName, out var byName))
                joint = MapConstraint(byName);
            else
                joint = InferJointSpec(boneName);

            float mass = float.IsFinite(body.Mass) && body.Mass > 0f
                ? Math.Max(ActorRagdoll.MinBodyMass, body.Mass)
                : ActorRagdoll.MinBodyMass;
            mapped.Add(new RagdollBodySpec(boneName, mass, body.Origin, body.Basis, body.Shapes, joint));
        }

        return mapped.Count > 0 ? new RagdollRigSpec(mapped) : null;
    }

    public static RagdollJointSpec MapConstraint(HkxRagdollConstraintInput constraint)
    {
        if (constraint.Kind == HkxRagdollConstraintKind.Fixed)
            return new RagdollJointSpec(RagdollJointKind.Pin, 0f, 0f, 0f, 0f);
        if (constraint.Kind == HkxRagdollConstraintKind.Hinge || constraint.Kind == HkxRagdollConstraintKind.LimitedHinge)
        {
            float lo = ClampDegrees(constraint.MinAngleRadians * RadToDeg, -179f, 179f);
            float hi = ClampDegrees(constraint.MaxAngleRadians * RadToDeg, -179f, 179f);
            if (lo > hi) (lo, hi) = (hi, lo);
            if (MathF.Abs(hi - lo) < 0.5f && constraint.Kind == HkxRagdollConstraintKind.Hinge)
            {
                lo = -120f;
                hi = 120f;
            }
            return new RagdollJointSpec(RagdollJointKind.Hinge, 0f, 0f, lo, hi);
        }
        float coneRad = constraint.ConeMaxAngleRadians ?? 0f;
        float planeRad = MathF.Max(MathF.Abs(constraint.PlaneMinAngleRadians ?? 0f), MathF.Abs(constraint.PlaneMaxAngleRadians ?? 0f));
        float swingRad = MathF.Max(coneRad, planeRad);
        float swingDeg = swingRad > 0f
            ? ClampDegrees(swingRad * RadToDeg, 1f, 179f)
            : ActorRagdoll.SwingSpanDegrees;

        float twistDeg;
        if (constraint.TwistMinAngleRadians.HasValue || constraint.TwistMaxAngleRadians.HasValue)
        {
            float tMin = constraint.TwistMinAngleRadians ?? 0f;
            float tMax = constraint.TwistMaxAngleRadians ?? 0f;
            float span = MathF.Max(MathF.Abs(tMax - tMin) * 0.5f, MathF.Max(MathF.Abs(tMin), MathF.Abs(tMax)));
            twistDeg = ClampDegrees(span * RadToDeg, 0f, 179f);
        }
        else
        {
            twistDeg = ActorRagdoll.TwistSpanDegrees;
        }

        return new RagdollJointSpec(RagdollJointKind.Cone, swingDeg, twistDeg);
    }

    public static RagdollJointSpec InferJointSpec(string boneName)
    {
        if (string.IsNullOrWhiteSpace(boneName))
            return new RagdollJointSpec(RagdollJointKind.Cone);

        string lower = boneName.ToLowerInvariant();
        if (lower.Contains("calf", StringComparison.Ordinal) || lower.Contains("shin", StringComparison.Ordinal) || lower.Contains("knee", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Hinge, 0f, 0f, -125f, 5f);
        if (lower.Contains("forearm1", StringComparison.Ordinal) || lower.Contains("elbow", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Hinge, 0f, 0f, -5f, 135f);
        if (lower.Contains("spine", StringComparison.Ordinal) || lower.Contains("chest", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Cone, 25f, 15f);
        if (lower.Contains("neck", StringComparison.Ordinal) || lower.Contains("head", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Cone, 35f, 40f);
        if (lower.Contains("upperarm", StringComparison.Ordinal) || lower.Contains("thigh", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Cone, 75f, 45f);
        if (lower.Contains("hand", StringComparison.Ordinal) || lower.Contains("foot", StringComparison.Ordinal))
            return new RagdollJointSpec(RagdollJointKind.Cone, 35f, 20f);
        return new RagdollJointSpec(RagdollJointKind.Cone, ActorRagdoll.SwingSpanDegrees, ActorRagdoll.TwistSpanDegrees);
    }

    private static Dictionary<string, HkxRagdollConstraintInput> IndexConstraintsByBone(IReadOnlyList<HkxRagdollConstraintInput>? constraints)
    {
        var map = new Dictionary<string, HkxRagdollConstraintInput>(StringComparer.OrdinalIgnoreCase);
        if (constraints is null) return map;
        foreach (var c in constraints)
        {
            if (!string.IsNullOrWhiteSpace(c.ChildBoneName))
                map[c.ChildBoneName] = c;
        }
        return map;
    }

    private static RagdollShapeSpec? ConvertPlainShape(PlainCollisionShape shape)
    {
        if (shape.Kind == PlainCollisionShapeKind.Box)
            return new RagdollShapeSpec(RagdollShapeKind.Box, ToGodot(shape.Origin), shape.Basis, HalfExtents: ToGodot(shape.HalfExtents));
        if (shape.Kind == PlainCollisionShapeKind.Sphere)
            return new RagdollShapeSpec(RagdollShapeKind.Sphere, ToGodot(shape.Origin), Radius: shape.Radius);
        if (shape.Kind == PlainCollisionShapeKind.Capsule)
            return new RagdollShapeSpec(RagdollShapeKind.Capsule, ToGodot(shape.Origin), shape.Basis, Radius: shape.Radius, PointA: ToGodot(shape.PointA), PointB: ToGodot(shape.PointB));
        if (shape.Kind == PlainCollisionShapeKind.ConvexHull && shape.Points.Length >= 12)
            return new RagdollShapeSpec(RagdollShapeKind.ConvexHull, ToGodot(shape.Origin), shape.Basis, Points: shape.Points);
        return null;
    }

    private static float ClampDegrees(float deg, float min, float max) =>
        float.IsFinite(deg) ? Math.Clamp(deg, min, max) : Math.Clamp(0f, min, max);

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 ToGodot(global::Radicle.Interop.Vector3 v) => new(v.X, v.Y, v.Z);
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
