using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public readonly record struct NavPoint3(float X, float Y, float Z)
{
    public float DistanceXzTo(NavPoint3 other)
    {
        float dx = X - other.X;
        float dz = Z - other.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    public float DistanceTo(NavPoint3 other)
    {
        float dx = X - other.X;
        float dy = Y - other.Y;
        float dz = Z - other.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public static NavPoint3 Lerp(NavPoint3 a, NavPoint3 b, float t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
}

public readonly record struct NavBorderEdge(NavPoint3 Start, NavPoint3 End, bool FromDynamicTile)
{
    public NavPoint3 Midpoint => NavPoint3.Lerp(Start, End, 0.5f);
}

public readonly record struct NavStitchPortal(NavPoint3 Start, NavPoint3 End);

public static class NavPathSmoother
{
    public const float DefaultCornerRadiusMeters = 0.65f;
    public const float MinTurnDegrees = 15.0f;
    public const float MaxTurnDegrees = 150.0f;
    public const int DefaultSubdivisions = 3;
    public const float MaxContainmentDriftMeters = 0.08f;
    public const float DefaultMaxVerticalSnapMeters = 0.75f;
    private const float MaxLegSetbackFraction = 0.35f;
    private const float MinSetbackMeters = 0.05f;

    public static bool IsWithinWalkableSnap(
        NavPoint3 probe,
        NavPoint3 closest,
        float maxHorizontalDriftMeters = MaxContainmentDriftMeters,
        float maxVerticalDriftMeters = DefaultMaxVerticalSnapMeters)
    {
        float dx = closest.X - probe.X;
        float dz = closest.Z - probe.Z;
        float dy = MathF.Abs(closest.Y - probe.Y);
        return dx * dx + dz * dz <= maxHorizontalDriftMeters * maxHorizontalDriftMeters
            && dy <= maxVerticalDriftMeters;
    }

    public static NavPoint3[] Smooth(
        IReadOnlyList<NavPoint3> rawPath,
        float cornerRadiusMeters = DefaultCornerRadiusMeters,
        int subdivisions = DefaultSubdivisions,
        Func<NavPoint3, bool>? isPointWalkable = null)
    {
        if (rawPath.Count < 3 || cornerRadiusMeters <= MinSetbackMeters || subdivisions < 1)
            return CopyPoints(rawPath);

        float cosMinTurn = MathF.Cos(MinTurnDegrees * (MathF.PI / 180f));
        float cosMaxTurn = MathF.Cos(MaxTurnDegrees * (MathF.PI / 180f));
        int steps = Math.Clamp(subdivisions, 1, 6);

        var output = new List<NavPoint3>(rawPath.Count * (steps + 1)) { rawPath[0] };
        var cornerSamples = new List<NavPoint3>(steps + 1);

        for (int i = 1; i < rawPath.Count - 1; i++)
        {
            var prev = rawPath[i - 1];
            var corner = rawPath[i];
            var next = rawPath[i + 1];

            float inX = corner.X - prev.X;
            float inZ = corner.Z - prev.Z;
            float outX = next.X - corner.X;
            float outZ = next.Z - corner.Z;
            float inLen = MathF.Sqrt(inX * inX + inZ * inZ);
            float outLen = MathF.Sqrt(outX * outX + outZ * outZ);
            if (inLen < 1e-4f || outLen < 1e-4f)
            {
                output.Add(corner);
                continue;
            }

            float dot = (inX * outX + inZ * outZ) / (inLen * outLen);
            dot = Math.Clamp(dot, -1f, 1f);
            if (dot > cosMinTurn || dot < cosMaxTurn)
            {
                output.Add(corner);
                continue;
            }

            float setback = MathF.Min(cornerRadiusMeters, MathF.Min(inLen, outLen) * MaxLegSetbackFraction);
            if (setback < MinSetbackMeters)
            {
                output.Add(corner);
                continue;
            }

            float tIn = setback / inLen;
            float tOut = setback / outLen;
            var a = NavPoint3.Lerp(corner, prev, tIn);
            var c = NavPoint3.Lerp(corner, next, tOut);

            cornerSamples.Clear();
            bool allWalkable = true;
            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                float u = 1f - t;
                float x = u * u * a.X + 2f * u * t * corner.X + t * t * c.X;
                float z = u * u * a.Z + 2f * u * t * corner.Z + t * t * c.Z;
                float y = a.Y + (c.Y - a.Y) * t;
                var sample = new NavPoint3(x, y, z);
                if (isPointWalkable is not null && !isPointWalkable(sample))
                {
                    allWalkable = false;
                    break;
                }
                cornerSamples.Add(sample);
            }

            if (allWalkable)
            {
                foreach (var sample in cornerSamples)
                    if (output[^1].DistanceTo(sample) > 1e-3f) output.Add(sample);
            }
            else
            {
                output.Add(corner);
            }
        }

        if (output[^1].DistanceTo(rawPath[^1]) > 1e-4f)
            output.Add(rawPath[^1]);
        else
            output[^1] = rawPath[^1];
        return output.ToArray();
    }

    private static NavPoint3[] CopyPoints(IReadOnlyList<NavPoint3> points)
    {
        var copy = new NavPoint3[points.Count];
        for (int i = 0; i < points.Count; i++) copy[i] = points[i];
        return copy;
    }
}

public static class NavBoundaryStitcher
{
    public const float DefaultMaxStepHeightMeters = 0.5f;
    public const float DefaultMaxHorizontalGapMeters = 0.75f;
    public const float DefaultMinPortalSpacingMeters = 0.5f;

    public static IReadOnlyList<NavStitchPortal> FindPortals(
        IReadOnlyList<NavBorderEdge> dynamicEdges,
        IReadOnlyList<NavBorderEdge> staticEdges,
        float maxStepHeightMeters = DefaultMaxStepHeightMeters,
        float maxHorizontalGapMeters = DefaultMaxHorizontalGapMeters,
        float minPortalSpacingMeters = DefaultMinPortalSpacingMeters)
    {
        if (dynamicEdges.Count == 0 || staticEdges.Count == 0) return Array.Empty<NavStitchPortal>();

        var portals = new List<NavStitchPortal>();
        float maxHorizSq = maxHorizontalGapMeters * maxHorizontalGapMeters;
        float minSpacingSq = minPortalSpacingMeters * minPortalSpacingMeters;

        for (int i = 0; i < dynamicEdges.Count; i++)
        {
            var dynMid = dynamicEdges[i].Midpoint;
            if (!TryFindClosestTarget(dynMid, staticEdges, maxStepHeightMeters, maxHorizSq, out var target)) continue;
            if (IsTooClose(portals, dynMid, minSpacingSq)) continue;
            portals.Add(new NavStitchPortal(dynMid, target));
        }

        for (int j = 0; j < staticEdges.Count; j++)
        {
            var stMid = staticEdges[j].Midpoint;
            if (!TryFindClosestTarget(stMid, dynamicEdges, maxStepHeightMeters, maxHorizSq, out var source)) continue;
            if (IsTooClose(portals, source, minSpacingSq)) continue;
            portals.Add(new NavStitchPortal(source, stMid));
        }
        return portals;
    }

    private static bool TryFindClosestTarget(
        NavPoint3 probe,
        IReadOnlyList<NavBorderEdge> edges,
        float maxStepHeightMeters,
        float maxHorizSq,
        out NavPoint3 bestTarget)
    {
        bestTarget = default;
        float bestDistSq = float.MaxValue;
        bool found = false;
        for (int i = 0; i < edges.Count; i++)
        {
            var candidate = ClosestPointOnSegment(probe, edges[i].Start, edges[i].End);
            float dy = MathF.Abs(probe.Y - candidate.Y);
            if (dy > maxStepHeightMeters) continue;
            float dx = probe.X - candidate.X;
            float dz = probe.Z - candidate.Z;
            float horizSq = dx * dx + dz * dz;
            if (horizSq > maxHorizSq) continue;
            float score = horizSq + dy * dy;
            if (score < bestDistSq)
            {
                bestDistSq = score;
                bestTarget = candidate;
                found = true;
            }
        }
        return found;
    }

    private static NavPoint3 ClosestPointOnSegment(NavPoint3 point, NavPoint3 start, NavPoint3 end)
    {
        float abX = end.X - start.X;
        float abY = end.Y - start.Y;
        float abZ = end.Z - start.Z;
        float abLenSq = abX * abX + abY * abY + abZ * abZ;
        if (abLenSq < 1e-8f) return start;
        float t = ((point.X - start.X) * abX + (point.Y - start.Y) * abY + (point.Z - start.Z) * abZ) / abLenSq;
        t = Math.Clamp(t, 0f, 1f);
        return new NavPoint3(start.X + abX * t, start.Y + abY * t, start.Z + abZ * t);
    }

    private static bool IsTooClose(List<NavStitchPortal> existing, NavPoint3 candidate, float minSpacingSq)
    {
        for (int i = 0; i < existing.Count; i++)
        {
            float dx = existing[i].Start.X - candidate.X;
            float dz = existing[i].Start.Z - candidate.Z;
            if (dx * dx + dz * dz < minSpacingSq) return true;
        }
        return false;
    }
}

public static class NavSteeringSafety
{
    public const float DefaultMaxSteeringStepVerticalMeters = 0.65f;
    public const float DefaultMaxOffMeshSnapHorizontalMeters = 2.0f;
    public const float DefaultMaxOffMeshSnapVerticalMeters = 1.5f;
    public const float DefaultUnstickNudgeMeters = 0.45f;

    public static bool IsSafeVerticalSnap(
        NavPoint3 before,
        NavPoint3 snapped,
        float maxVerticalMeters = DefaultMaxSteeringStepVerticalMeters) =>
        MathF.Abs(snapped.Y - before.Y) <= maxVerticalMeters;

    public static bool CanSnapEndpoint(
        NavPoint3 raw,
        NavPoint3 snapped,
        float maxHorizontalMeters = DefaultMaxOffMeshSnapHorizontalMeters,
        float maxVerticalMeters = DefaultMaxOffMeshSnapVerticalMeters)
    {
        float dx = snapped.X - raw.X;
        float dz = snapped.Z - raw.Z;
        float dy = MathF.Abs(snapped.Y - raw.Y);
        return dx * dx + dz * dz <= maxHorizontalMeters * maxHorizontalMeters
            && dy <= maxVerticalMeters;
    }

    public static NavPoint3 ComputeUnstickProbe(
        NavPoint3 current,
        NavPoint3 target,
        int attempt,
        float nudgeMeters = DefaultUnstickNudgeMeters)
    {
        float dx = target.X - current.X;
        float dz = target.Z - current.Z;
        float len = MathF.Sqrt(dx * dx + dz * dz);
        float fx = len > 1e-4f ? dx / len : 0f;
        float fz = len > 1e-4f ? dz / len : 1f;
        float rx = -fz;
        float rz = fx;
        int phase = Math.Abs(attempt) % 3;
        if (phase == 1)
            return new NavPoint3(current.X + rx * nudgeMeters, current.Y, current.Z + rz * nudgeMeters);
        if (phase == 2)
            return new NavPoint3(current.X - rx * nudgeMeters, current.Y, current.Z - rz * nudgeMeters);
        return new NavPoint3(current.X - fx * nudgeMeters, current.Y, current.Z - fz * nudgeMeters);
    }
}
