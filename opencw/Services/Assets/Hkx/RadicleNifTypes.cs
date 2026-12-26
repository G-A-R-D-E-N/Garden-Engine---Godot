namespace OpenCommonwealth.Services.Hkx
{
using System;
using System.Collections.Generic;
using Godot;
using Radicle.Interop;
using GodotVector3 = Godot.Vector3;


public static class RadicleCollision
{
    public static IReadOnlyList<CollisionService.PlainBodyInput> ReadBodies(ReadOnlySpan<byte> nifFile, out uint skippedShapes, out uint undecodableSystems) =>
        ReadBodies(nifFile, out skippedShapes, out undecodableSystems, out _);

    public static IReadOnlyList<CollisionService.PlainBodyInput> ReadBodies(
        ReadOnlySpan<byte> nifFile,
        out uint skippedShapes,
        out uint undecodableSystems,
        out IReadOnlyList<CollisionService.PlainConstraintInput> constraints) =>
        ReadBodies(nifFile, out skippedShapes, out undecodableSystems, out constraints, out _);

    public static IReadOnlyList<CollisionService.PlainBodyInput> ReadBodies(
        ReadOnlySpan<byte> nifFile,
        out uint skippedShapes,
        out uint undecodableSystems,
        out IReadOnlyList<CollisionService.PlainConstraintInput> constraints,
        out IReadOnlyList<CollisionService.PlainUnsupportedShape> unsupportedShapes)
    {
        var plain = PlainCollision.FromBytes(nifFile);
        skippedShapes = plain.SkippedShapes;
        undecodableSystems = plain.UndecodableSystems;
        var bodies = new List<CollisionService.PlainBodyInput>();
        foreach (var body in plain.Bodies)
        {
            if (body.Owner is not { } owner) continue;
            bodies.Add(new CollisionService.PlainBodyInput(body.Dynamic, body.Mass, body.TriggerType != 0, body.Layer,
                ToGodot(owner.Transform.Translation), owner.Transform.Rotation, body.Shapes.Select(ToInput).ToList(),
                owner.TargetNodeIndex, ToPhysics(body), owner.Transform.Scale, ToGodot(body.Origin), body.Basis,
                body.PackedFilter, body.BipedPart, body.NoCollideCc, body.SystemGroup, body.Flags, body.Quality,
                body.MaterialSlot, body.MaterialFlags, body.ResolvedMaterialCrc, ToInertia(body.Inertia),
                body.CollisionIndex, (int)body.Body, ToMaterialDetails(body.MaterialDetails), body.StaticFriction));
        }
        constraints = plain.Constraints.Count > 0 ? plain.Constraints.Select(ToConstraint).ToList() : [];
        unsupportedShapes = plain.UnsupportedShapes.Count > 0
            ? plain.UnsupportedShapes.Select(u => new CollisionService.PlainUnsupportedShape(u.CollisionIndex, u.ObjectIndex, u.ClassName)).ToList()
            : [];
        return bodies;
    }

    public static OpenCommonwealth.Services.Physics.CollisionLayerMatrix LoadLayerMatrix(PlainCollisionNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return OpenCommonwealth.Services.Physics.CollisionLayerMatrix.FromCollidesWith(names.LayerCount, names.CollidesWith);
    }

    public static float ResolveMaterialBuoyancy(PlainCollisionNames names, uint materialCrc, float fallback = 0f)
    {
        ArgumentNullException.ThrowIfNull(names);
        return OpenCommonwealth.Services.Physics.ClutterBuoyancyRules.ResolveMaterialBuoyancy(
            materialCrc, names.MaterialBuoyancy, fallback);
    }

    public static CollisionLayerFlags? LoadLayerFlags(PlainCollisionNames names, uint layer)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.LayerFlags(layer);
    }

    public static uint? LoadMaterialFlags(PlainCollisionNames names, uint materialCrc)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.MaterialFlags(materialCrc);
    }

    private static CollisionService.PlainMaterialDetails? ToMaterialDetails(PlainCollisionMaterial? material) =>
        material is null ? null : new(
            material.TriggerManifoldTolerance,
            material.FrictionCombinePolicy,
            material.RestitutionCombinePolicy,
            material.WeldingTolerance,
            material.MaxContactImpulse,
            material.FractionOfClippedImpulseToApply,
            material.MassChangerCategory,
            material.MassChangerHeavyObjectFactor,
            material.SoftContactForceFactor,
            material.SoftContactDampFactor,
            material.SoftContactSeparationVelocity,
            material.SurfaceVelocityObject,
            material.DisablingCollisionsBetweenCvxCvxDynamicObjectsDistance);

    private static CollisionService.PlainPhysics? ToPhysics(PlainCollisionBody body)
    {
        if (body.Motion is not { } motion) return null;
        GodotVector3? centre = body.CenterOfMass is { } com
            ? CollisionService.ToBasis(body.Basis).Transposed() * (ToGodot(com) - ToGodot(body.Origin))
            : null;
        return new(body.Friction, body.Restitution, motion.GravityFactor, motion.LinearDamping, motion.AngularDamping,
            motion.MaxLinearVelocity, motion.MaxAngularVelocity, centre);
    }

    private static CollisionService.PlainInertia? ToInertia(PlainCollisionInertia? inertia) =>
        inertia is null ? null : new(inertia.InverseMass, inertia.Mass, inertia.Density,
            ToGodot(inertia.InverseInertia),
            new Quaternion(inertia.InertiaOrientation.X, inertia.InertiaOrientation.Y, inertia.InertiaOrientation.Z, inertia.InertiaOrientation.W),
            inertia.MotionPropertiesId);

    private static CollisionService.PlainConstraintInput ToConstraint(PlainCollisionConstraint c) =>
        new(c.CollisionIndex, c.ChildBody, c.ParentBody, c.Kind, c.Breakable, c.BreakThreshold, c.HasFrames,
            HavokToGodotPoint(c.PivotA), HavokToGodotPoint(c.PivotB),
            HavokToGodotBasis(c.RotationA), HavokToGodotBasis(c.RotationB),
            new(c.Twist.Present, c.Twist.Min, c.Twist.Max, c.Twist.Tau),
            new(c.Cone.Present, c.Cone.Min, c.Cone.Max, c.Cone.Tau),
            new(c.Plane.Present, c.Plane.Min, c.Plane.Max, c.Plane.Tau),
            new(c.Hinge.Present, c.Hinge.Min, c.Hinge.Max, c.Hinge.Tau),
            c.Friction, c.MotorEnabled,
            new(c.LinearLimit.Present, c.LinearLimit.Min, c.LinearLimit.Max, c.LinearLimit.Tau),
            c.LinearMotorEnabled, c.SetupStabilization, c.BallSocketMethod, c.UnreadAtom);

    // Invariant: Radicle leaves plain constraint frames in raw Havok Z-up metres; convert to Godot Y-up here.
    internal static GodotVector3 HavokToGodotPoint(Radicle.Interop.Vector3 v) => new(v.X, v.Z, -v.Y);

    internal static float[] HavokToGodotBasis(float[] r)
    {
        if (r.Length != 9) return r;
        int[] src = [0, 2, 1];
        float[] s = [1f, 1f, -1f];
        var result = new float[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                result[3 * i + j] = s[i] * s[j] * r[3 * src[i] + src[j]];
        return result;
    }

    private static CollisionService.PlainShapeInput ToInput(PlainCollisionShape s) =>
        new((CollisionService.PlainKind)s.Kind, ToGodot(s.Origin), s.Basis, ToGodot(s.HalfExtents), s.Radius, ToGodot(s.PointA),
            ToGodot(s.PointB), s.Points, s.Indices, s.Margin, s.Material, s.TriangleMaterials, s.ShapeFlags);

    private static GodotVector3 ToGodot(Radicle.Interop.Vector3 v) => new(v.X, v.Y, v.Z);
}
}

namespace OpenCommonwealth.Services.Hkx
{
using Godot;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.GameDataConversion;
using Radicle.Interop;


internal static class RadicleHairTint
{
    public static void ApplyToShapes(byte[] nifBytes, JArray shapes)
    {
        IReadOnlyDictionary<string, float[]> tints;
        try { tints = ByShape(nifBytes); }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException)
        {
            GD.PrintErr($"[RadicleHairTint] hair tint read failed, shapes keep their material tint: {e.GetType().Name}: {e.Message}");
            return;
        }
        foreach (var shape in shapes.OfType<JObject>())
            RigFaceRules.ApplyNifHairTint(shape, tints);
    }

    public static Dictionary<string, float[]> ByShape(byte[] nifBytes) => RigFaceRules.HairTintsByShape(nifBytes);
}
}
