using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text.Json;
using Godot;
using OpenCommonwealth.Services;
using HkxEdit = Radicle.Interop.HkxEdit;
using HkxFile = Radicle.Interop.HkxFile;
using NifFile = Radicle.Interop.NifFile;
using PlainCollision = Radicle.Interop.PlainCollision;
using PlainCollisionShape = Radicle.Interop.PlainCollisionShape;
using PlainCollisionShapeKind = Radicle.Interop.PlainCollisionShapeKind;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class RadicleRagdollReader
{
    public const string DefaultHumanSkeletonNif = "meshes/actors/character/characterassets/skeleton.nif";
    public const string SkeletonNifMeta = "fo4_skeleton_nif";

    private static readonly ConcurrentDictionary<(int SessionId, string Entry), RagdollRigSpec?> Cache = new();
    private static readonly ConcurrentDictionary<string, byte> WarnedUnsupportedAssets = new(StringComparer.OrdinalIgnoreCase);
    private static int _cachedSessionId = int.MinValue;

    public static RagdollRigSpec? ResolveForPuppet(Node puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GameLoader.HasLoadOrder) return null;
        int session = GameLoader.SessionId;
        if (System.Threading.Interlocked.Exchange(ref _cachedSessionId, session) != session)
        {
            Cache.Clear();
            WarnedUnsupportedAssets.Clear();
        }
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
            var constraints = TryLoadCompanionConstraints(entry);
            return FromNifBytes(bytes, constraints);
        }
        catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> CompanionHkxPaths(string skeletonNifEntry) =>
        HkxRagdollConstraintsParser.CompanionHkxPaths(skeletonNifEntry);

    private static IReadOnlyList<HkxRagdollConstraintInput>? TryLoadCompanionConstraints(string skeletonNifEntry)
    {
        foreach (var candidate in CompanionHkxPaths(skeletonNifEntry))
        {
            try
            {
                var hkxBytes = GameLoader.RadicleArchives.Read(candidate);
                if (hkxBytes is null || hkxBytes.Length == 0) continue;

                string[]? boneNames = null;
                try
                {
                    var skeleton = HkxFile.FromBytes(hkxBytes).Skeleton;
                    if (skeleton is not null && skeleton.Bones.Length > 0)
                        boneNames = Array.ConvertAll(skeleton.Bones, b => b.Name);
                }
                catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or InvalidOperationException)
                {
                    // Proceed with body names from ReadRagdoll if skeleton extraction fails.
                }

                var document = ReadRagdollDocument(hkxBytes);
                var (unsupportedBodies, unsupportedClasses) = ReadRagdollUnsupportedShapes(document);
                if ((unsupportedBodies > 0 || unsupportedClasses.Count > 0)
                    && WarnedUnsupportedAssets.TryAdd(candidate, 0))
                {
                    string summary = unsupportedClasses.Count > 0
                        ? string.Join(", ", System.Linq.Enumerable.Select(unsupportedClasses, kv => $"{kv.Key}={kv.Value}"))
                        : "none";
                    GD.PushWarning($"[RadicleRagdollReader] {candidate} has {unsupportedBodies} body/bodies with unsupported shapes ({summary}).");
                }

                var parsed = MapDocumentConstraints(document, boneNames);
                if (parsed.Count > 0) return parsed;
            }
            catch (Exception e) when (e is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or JsonException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
            {
                // Try next companion candidate; caller falls back to InferJointSpec when none succeed.
            }
        }
        return null;
    }

    public static IReadOnlyList<HkxRagdollConstraintInput> ReadRagdollConstraints(
        ReadOnlySpan<byte> hkxBytes,
        IReadOnlyList<string>? boneNames = null)
    {
        if (hkxBytes.IsEmpty) return Array.Empty<HkxRagdollConstraintInput>();
        return MapDocumentConstraints(HkxEdit.ReadRagdoll(hkxBytes), boneNames);
    }

    public static Radicle.Interop.HkxRagdollDocumentDto? ReadRagdollDocument(ReadOnlySpan<byte> hkxBytes) =>
        hkxBytes.IsEmpty ? null : HkxEdit.ReadRagdoll(hkxBytes);

    public static Radicle.Interop.HkxMappersDocumentDto? ReadSkeletonMappers(ReadOnlySpan<byte> hkxBytes, bool recompute = false) =>
        hkxBytes.IsEmpty ? null : HkxEdit.ReadMappers(hkxBytes, recompute);

    public static (int Bodies, IReadOnlyDictionary<string, int> Classes) ReadRagdollUnsupportedShapes(
        Radicle.Interop.HkxRagdollDocumentDto? document)
    {
        if (document is null)
            return (0, new Dictionary<string, int>(StringComparer.Ordinal));
        return (document.UnsupportedShapeBodies, document.UnsupportedShapeClasses ?? new Dictionary<string, int>(StringComparer.Ordinal));
    }

    public static float? ReadRagdollMaterialStaticFriction(
        Radicle.Interop.HkxRagdollDocumentDto? document,
        int materialIndex)
    {
        if (document?.Materials is null) return null;
        foreach (var material in document.Materials)
        {
            if (material.Material == materialIndex)
                return material.StaticFriction is { } value && float.IsFinite(value) ? value : null;
        }
        return null;
    }

    internal static IReadOnlyList<HkxRagdollConstraintInput> MapDocumentConstraints(
        Radicle.Interop.HkxRagdollDocumentDto? document,
        IReadOnlyList<string>? boneNames = null)
    {
        if (document?.Constraints is null || document.Constraints.Count == 0)
            return Array.Empty<HkxRagdollConstraintInput>();

        var bodyBoneIndex = new Dictionary<int, int>();
        var bodyNames = new Dictionary<int, string>();
        if (document.Bodies is not null)
        {
            foreach (var body in document.Bodies)
            {
                if (body.BoneIndex >= 0)
                    bodyBoneIndex[body.Id] = body.BoneIndex;
                if (!string.IsNullOrWhiteSpace(body.Name))
                    bodyNames[body.Id] = body.Name;
            }
        }

        if (document.BoneBindings is not null)
        {
            foreach (var binding in document.BoneBindings)
            {
                if (binding.BoneIndex >= 0 && !bodyBoneIndex.ContainsKey(binding.BodyId))
                    bodyBoneIndex[binding.BodyId] = binding.BoneIndex;
            }
        }

        var result = new List<HkxRagdollConstraintInput>(document.Constraints.Count);
        foreach (var constraint in document.Constraints)
        {
            var mapped = HkxRagdollConstraintsParser.CreateConstraint(
                kindText: constraint.Kind,
                parentBodyId: constraint.BodyA,
                childBodyId: constraint.BodyB,
                bodyBoneIndex: bodyBoneIndex,
                bodyNames: bodyNames,
                boneNames: boneNames,
                minAngleRadians: constraint.MinAngle,
                maxAngleRadians: constraint.MaxAngle,
                coneMaxAngleRadians: constraint.ConeMaxAngle,
                planeMinAngleRadians: constraint.PlaneMinAngle,
                planeMaxAngleRadians: constraint.PlaneMaxAngle,
                twistMinAngleRadians: constraint.TwistMinAngle,
                twistMaxAngleRadians: constraint.TwistMaxAngle,
                friction: constraint.Friction,
                frameA: HkxRagdollConstraintsParser.ToFiniteMatrix3x3(constraint.FrameA?.Axes),
                frameB: HkxRagdollConstraintsParser.ToFiniteMatrix3x3(constraint.FrameB?.Axes),
                pivotA: HkxRagdollConstraintsParser.ToFiniteVector(constraint.FrameA?.Pivot, 3),
                pivotB: HkxRagdollConstraintsParser.ToFiniteVector(constraint.FrameB?.Pivot, 3),
                coneAngleMode: constraint.ConeAngleMode,
                planeAngleMode: constraint.PlaneAngleMode);
            if (mapped is not null)
                result.Add(mapped);
        }

        return result;
    }

    public static IReadOnlyList<HkxRagdollConstraintInput> ParseRagdollConstraintsJson(
        string json,
        IReadOnlyList<string>? boneNames = null) =>
        HkxRagdollConstraintsParser.ParseJson(json, boneNames);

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

    public static RagdollJointSpec MapConstraint(HkxRagdollConstraintInput constraint) =>
        HkxRagdollConstraintsParser.MapConstraint(constraint);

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

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static Vector3 ToGodot(global::Radicle.Interop.Vector3 v) => new(v.X, v.Y, v.Z);
}
