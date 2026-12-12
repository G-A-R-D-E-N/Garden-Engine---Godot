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
        Matrix4x4.Decompose(rest, out var restScale, out var restRotation, out var restTranslation);
        return Matrix4x4.CreateScale(Has(scale) ? scale : restScale.X)
            * Matrix4x4.CreateFromQuaternion(Has(rawRotation.X) ? RootPoseTrack.FromNif(rawRotation) : restRotation)
            * Matrix4x4.CreateTranslation(Has(translation.X) ? translation : restTranslation);
    }

    private static bool Has(float value) => float.IsFinite(value) && value > Absent;

    private static (Vector3 Min, Vector3 Max) Bounds(PlatformPart part)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var point = Vector3.Transform(new Vector3((corner & 1) == 0 ? part.Min.X : part.Max.X,
                (corner & 2) == 0 ? part.Min.Y : part.Max.Y, (corner & 4) == 0 ? part.Min.Z : part.Max.Z), part.Before);
            min = Vector3.Min(min, point);
            max = Vector3.Max(max, point);
        }
        return (min, max);
    }
}
}
