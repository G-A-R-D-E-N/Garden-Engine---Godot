using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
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

    private Skeleton3D _skeleton = null!;
    private PhysicalBoneSimulator3D _simulator = null!;
    private double _age;

    public bool Released { get; private set; }
    public bool Simulating => !Released && IsInstanceValid(_simulator) && _simulator.IsSimulatingPhysics();

    public static ActorRagdoll? Of(Node puppet) => puppet.GetNodeOrNull<ActorRagdoll>(NodeName);

    public static ActorRagdoll? Begin(Node puppet, RagdollRigSpec? rigSpec = null)
    {
        if (Of(puppet) is { } existing) return existing;
        if (FindSkeleton(puppet) is not { } skeleton) return null;
        rigSpec ??= RadicleRagdollReader.ResolveForPuppet(puppet);
        if (Build(skeleton, rigSpec) is not { } simulator) return null;
        var ragdoll = new ActorRagdoll { Name = NodeName, _skeleton = skeleton, _simulator = simulator };
        puppet.AddChild(ragdoll);
        simulator.PhysicalBonesStartSimulation();
        CorpseBudget.Shared.Add(ragdoll);
        return ragdoll;
    }

    public static void Settle(Node puppet)
    {
        Of(puppet)?.Release(false);
        FindSkeleton(puppet)?.ResetBonePoses();
    }

    public static void Reset(Node puppet)
    {
        if (Of(puppet) is { } ragdoll)
        {
            ragdoll.Release(false);
            puppet.RemoveChild(ragdoll);
            ragdoll.QueueFree();
        }
        FindSkeleton(puppet)?.ResetBonePoses();
    }

    public override void _Process(double delta) => Tick(delta);

    public override void _ExitTree() => CorpseBudget.Shared.Remove(this);

    public void Tick(double delta)
    {
        if (Released) return;
        _age += delta;
        if (_age >= SimulationSeconds || GetParent() is Node3D { Visible: false }) Release();
    }

    public void Release(bool keepPose = true)
    {
        if (Released) return;
        Released = true;
        SetProcess(false);
        CorpseBudget.Shared.Remove(this);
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
        for (int i = 0; i < count; i++)
        {
            int parent = _skeleton.GetBoneParent(i);
            _skeleton.SetBonePose(i, parent < 0 ? global[i] : global[parent].AffineInverse() * global[i]);
        }
    }

    private static Skeleton3D? FindSkeleton(Node puppet) =>
        puppet.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>().FirstOrDefault();

    private static (Vector3 Direction, float Length)? Segment(Skeleton3D skeleton, int bone)
    {
        Vector3 tip = Vector3.Zero;
        float best = 0f;
        foreach (int child in skeleton.GetBoneChildren(bone))
        {
            var offset = skeleton.GetBoneRest(child).Origin;
            float length = (float)offset.Length();
            if (length > best) { best = length; tip = offset; }
        }
        if (best >= MinBoneLength) return (tip / best, best);
        if (skeleton.GetBoneChildren(bone).Length > 0 || skeleton.GetBoneParent(bone) < 0) return null;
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
        body.Set("bone_name", skeleton.GetBoneName(bone));
        ApplyJoint(body, spec.Joint);
        return body;
    }

    private static CollisionShape3D? BuildCollisionShape(RagdollShapeSpec shape)
    {
        switch (shape.Kind)
        {
            case RagdollShapeKind.Box:
            {
                var size = shape.HalfExtents * 2f;
                if (size.X <= 1e-4f || size.Y <= 1e-4f || size.Z <= 1e-4f) return null;
                return new CollisionShape3D
                {
                    Shape = new BoxShape3D { Size = size },
                    Transform = new Transform3D(ToBasisOrIdentity(shape.Basis), shape.Origin),
                };
            }
            case RagdollShapeKind.Sphere:
            {
                if (shape.Radius <= 1e-4f) return null;
                return new CollisionShape3D
                {
                    Shape = new SphereShape3D { Radius = shape.Radius },
                    Transform = new Transform3D(Basis.Identity, shape.Origin),
                };
            }
            case RagdollShapeKind.Capsule:
            {
                float radius = Math.Max(MinBodyRadius, shape.Radius);
                var axis = shape.PointB - shape.PointA;
                float length = (float)axis.Length();
                var centre = (shape.PointA + shape.PointB) * 0.5f;
                Basis basis = length > 1e-5f
                    ? new Basis(new Quaternion(Vector3.Up, axis / length))
                    : ToBasisOrIdentity(shape.Basis);
                return new CollisionShape3D
                {
                    Shape = new CapsuleShape3D { Radius = radius, Height = Math.Max(length + 2f * radius, radius * 2f) },
                    Transform = new Transform3D(basis, length > 1e-5f ? centre : shape.Origin),
                };
            }
            case RagdollShapeKind.ConvexHull:
            {
                if (shape.Points is null || shape.Points.Length < 12) return null;
                var pts = new Vector3[shape.Points.Length / 3];
                for (int i = 0; i < pts.Length; i++)
                    pts[i] = new Vector3(shape.Points[i * 3], shape.Points[i * 3 + 1], shape.Points[i * 3 + 2]);
                return new CollisionShape3D
                {
                    Shape = new ConvexPolygonShape3D { Points = pts },
                    Transform = new Transform3D(ToBasisOrIdentity(shape.Basis), shape.Origin),
                };
            }
            default:
                return null;
        }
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
        switch (joint.Kind)
        {
            case RagdollJointKind.Hinge:
                body.JointType = PhysicalBone3D.JointTypeEnum.Hinge;
                body.Set("joint_constraints/angular_limit_enabled", true);
                body.Set("joint_constraints/angular_limit_lower", joint.HingeLowerDegrees);
                body.Set("joint_constraints/angular_limit_upper", joint.HingeUpperDegrees);
                break;
            case RagdollJointKind.Pin:
                body.JointType = PhysicalBone3D.JointTypeEnum.Pin;
                break;
            default:
                body.JointType = PhysicalBone3D.JointTypeEnum.Cone;
                body.Set("joint_constraints/swing_span", joint.SwingSpanDegrees);
                body.Set("joint_constraints/twist_span", joint.TwistSpanDegrees);
                break;
        }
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
        body.Set("bone_name", boneName);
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

    public static RagdollRigSpec? ResolveForPuppet(Node puppet)
    {
        if (!GameLoader.HasLoadOrder) return null;
        string entry = puppet.HasMeta(SkeletonNifMeta)
            ? puppet.GetMeta(SkeletonNifMeta).AsString()
            : DefaultHumanSkeletonNif;
        if (string.IsNullOrWhiteSpace(entry)) return null;
        return Cache.GetOrAdd((GameLoader.SessionId, entry.ToLowerInvariant()), static key => TryLoadFromArchives(key.Entry));
    }

    private static RagdollRigSpec? TryLoadFromArchives(string entry)
    {
        try
        {
            var bytes = GameLoader.RadicleArchives.Read(entry);
            if (bytes is null || bytes.Length == 0) return null;
            return FromNifBytes(bytes);
        }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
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
        switch (constraint.Kind)
        {
            case HkxRagdollConstraintKind.Fixed:
                return new RagdollJointSpec(RagdollJointKind.Pin, 0f, 0f, 0f, 0f);
            case HkxRagdollConstraintKind.Hinge:
            case HkxRagdollConstraintKind.LimitedHinge:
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
            case HkxRagdollConstraintKind.Ragdoll:
            case HkxRagdollConstraintKind.BallAndSocket:
            default:
            {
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
        }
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

    private static RagdollShapeSpec? ConvertPlainShape(PlainCollisionShape shape) => shape.Kind switch
    {
        PlainCollisionShapeKind.Box => new RagdollShapeSpec(RagdollShapeKind.Box, ToGodot(shape.Origin), shape.Basis, HalfExtents: ToGodot(shape.HalfExtents)),
        PlainCollisionShapeKind.Sphere => new RagdollShapeSpec(RagdollShapeKind.Sphere, ToGodot(shape.Origin), Radius: shape.Radius),
        PlainCollisionShapeKind.Capsule => new RagdollShapeSpec(RagdollShapeKind.Capsule, ToGodot(shape.Origin), shape.Basis, Radius: shape.Radius, PointA: ToGodot(shape.PointA), PointB: ToGodot(shape.PointB)),
        PlainCollisionShapeKind.ConvexHull when shape.Points.Length >= 12 => new RagdollShapeSpec(RagdollShapeKind.ConvexHull, ToGodot(shape.Origin), shape.Basis, Points: shape.Points),
        _ => null,
    };

    private static float ClampDegrees(float deg, float min, float max) =>
        float.IsFinite(deg) ? Math.Clamp(deg, min, max) : Math.Clamp(0f, min, max);

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 ToGodot(Radicle.Interop.Vector3 v) => new(v.X, v.Y, v.Z);
}

public sealed class CorpseBudget
{
    public const int DefaultMaxRagdolls = 16;

    public static CorpseBudget Shared { get; } = new();

    private readonly List<ActorRagdoll> _live = new();

    public int Max { get; set; } = DefaultMaxRagdolls;
    public int Count => _live.Count;

    public void Add(ActorRagdoll ragdoll)
    {
        if (_live.Contains(ragdoll)) return;
        _live.Add(ragdoll);
        while (Max > 0 && _live.Count > Max)
        {
            var oldest = _live[0];
            _live.RemoveAt(0);
            oldest.Release();
        }
    }

    public void Remove(ActorRagdoll ragdoll) => _live.Remove(ragdoll);
}
