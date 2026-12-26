namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Numerics;

public sealed record PlatformPart(Vector3 Min, Vector3 Max, Matrix4x4 Before, Matrix4x4 After);

public static class PlatformRide
{
    public const float Below = 1f;
    public const float Above = 2.2f;
    private const float Skin = 0.01f;
    private const float Absent = -1e30f;

    public static Vector3 Carry(Vector3 feet, IEnumerable<PlatformPart> parts, bool settle = false)
    {
        Matrix4x4? move = null;
        var highest = float.MinValue;
        foreach (var part in parts)
        {
            var (min, max) = Bounds(part);
            if (max.Y <= highest || feet.Y < max.Y - Below || feet.Y > max.Y + Above
                || !Matrix4x4.Invert(part.Before, out var back)) continue;
            var inside = Vector3.Transform(new Vector3(feet.X, (min.Y + max.Y) * 0.5f, feet.Z), back);
            if (Vector3.Distance(inside, Vector3.Clamp(inside, part.Min, part.Max)) > Skin) continue;
            highest = max.Y;
            move = part.Before != part.After ? back * part.After : null;
        }
        if (move is not { } by) return feet;
        if (settle) feet.Y = Math.Min(feet.Y, highest);
        return Vector3.Transform(feet, by);
    }

    // Invariant: when a horizontal platform snaps upward across a standing body (e.g. from rest height into a closed hatch),
    // Carry ignores it because it was far above part.Before; lifting onto part.After prevents physics from ejecting the body downward.
    public static Vector3 LiftIfInside(Vector3 feet, IEnumerable<PlatformPart> parts, float clearance = 0.02f)
    {
        var liftTo = float.MinValue;
        foreach (var part in parts)
        {
            if (part.Before == part.After || !Matrix4x4.Invert(part.After, out var backAfter)) continue;
            var (_, beforeMax) = Bounds(part);
            var (afterMin, afterMax) = Bounds(part.Min, part.Max, part.After);
            if (afterMax.Y <= beforeMax.Y + Skin) continue;
            if (feet.Y < afterMin.Y - 0.1f || feet.Y >= afterMax.Y) continue;
            var inside = Vector3.Transform(new Vector3(feet.X, (afterMin.Y + afterMax.Y) * 0.5f, feet.Z), backAfter);
            if (Vector3.Distance(inside, Vector3.Clamp(inside, part.Min, part.Max)) > Skin) continue;
            liftTo = Math.Max(liftTo, afterMax.Y + clearance);
        }
        return liftTo > feet.Y ? new Vector3(feet.X, liftTo, feet.Z) : feet;
    }

    // Invariant: Radicle repeats a shared transform controller's pose for every target after each entry's own pose, so only the first of each run is the entry's.
    public static IReadOnlyList<T> OwnPoses<T>(IReadOnlyList<string> entries, IReadOnlyList<T> poses, Func<T, string> name)
    {
        if (poses.Count == entries.Count) return poses;
        var own = new List<T>();
        var at = 0;
        foreach (var entry in entries)
        {
            if (at >= poses.Count || name(poses[at]) != entry) return [];
            own.Add(poses[at]);
            at += 1 + entries.Count - (entry == entries[0] ? 1 : 0);
        }
        return at == poses.Count ? own : [];
    }

    public static Matrix4x4 Local(Matrix4x4 rest, Vector3 translation, Vector4 rawRotation, float scale)
    {
        var (restScale, restRotation, restTranslation) = DecomposeRest(rest);
        var resolvedScale = Has(scale) ? new Vector3(scale) : restScale;
        var hasRotation = Has(rawRotation.X) && Has(rawRotation.Y) && Has(rawRotation.Z) && Has(rawRotation.W);
        var resolvedRotation = hasRotation ? RootPoseTrack.FromNif(rawRotation) : restRotation;
        var resolvedTranslation = new Vector3(
            Has(translation.X) ? translation.X : restTranslation.X,
            Has(translation.Y) ? translation.Y : restTranslation.Y,
            Has(translation.Z) ? translation.Z : restTranslation.Z);
        return Matrix4x4.CreateScale(resolvedScale)
            * Matrix4x4.CreateFromQuaternion(resolvedRotation)
            * Matrix4x4.CreateTranslation(resolvedTranslation);
    }

    private static (Vector3 Scale, Quaternion Rotation, Vector3 Translation) DecomposeRest(Matrix4x4 rest)
    {
        if (Matrix4x4.Decompose(rest, out var restScale, out var restRotation, out var restTranslation)
            && IsFiniteVec3(restScale)
            && IsFiniteQuat(restRotation)
            && IsFiniteVec3(restTranslation))
            return (restScale, restRotation, restTranslation);
        return FallbackRest(rest);
    }

    private static (Vector3 Scale, Quaternion Rotation, Vector3 Translation) FallbackRest(Matrix4x4 rest)
    {
        var row1 = new Vector3(rest.M11, rest.M12, rest.M13);
        var row2 = new Vector3(rest.M21, rest.M22, rest.M23);
        var row3 = new Vector3(rest.M31, rest.M32, rest.M33);
        var scale = IsFiniteVec3(row1) && IsFiniteVec3(row2) && IsFiniteVec3(row3)
            ? new Vector3(row1.Length(), row2.Length(), row3.Length())
            : Vector3.One;
        var translation = IsFiniteVec3(rest.Translation) ? rest.Translation : Vector3.Zero;
        return (scale, Quaternion.Identity, translation);
    }

    private static bool IsFiniteVec3(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFiniteQuat(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);

    private static bool Has(float value) => float.IsFinite(value) && value > Absent;

    private static (Vector3 Min, Vector3 Max) Bounds(PlatformPart part) =>
        Bounds(part.Min, part.Max, part.Before);

    private static (Vector3 Min, Vector3 Max) Bounds(Vector3 partMin, Vector3 partMax, Matrix4x4 transform)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var point = Vector3.Transform(new Vector3((corner & 1) == 0 ? partMin.X : partMax.X,
                (corner & 2) == 0 ? partMin.Y : partMax.Y, (corner & 4) == 0 ? partMin.Z : partMax.Z), transform);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return (min, max);
    }
}
}
