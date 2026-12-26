using System;

namespace OpenCommonwealth.Services.Combat;

public static class CombatSteeringCandidates
{
    public const int MaxFleeCandidates = 6;
    public const float DefaultMaxSnapVerticalGapMeters = 2.5f;

    private static readonly float[] FleeAnglesRad =
    [
        0f,
        0f,
        MathF.PI * 0.25f,
        -MathF.PI * 0.25f,
        MathF.PI * 0.5f,
        -MathF.PI * 0.5f,
    ];

    private static readonly float[] FleeDistanceFactors =
    [
        1.0f,
        0.55f,
        0.8f,
        0.8f,
        0.65f,
        0.65f,
    ];

    public static int BuildFleeCandidates(
        float selfX,
        float selfY,
        float selfZ,
        float threatX,
        float threatZ,
        float maxDistanceMeters,
        Span<(float X, float Y, float Z)> destination)
    {
        if (destination.Length == 0
            || !float.IsFinite(selfX) || !float.IsFinite(selfY) || !float.IsFinite(selfZ)
            || !float.IsFinite(threatX) || !float.IsFinite(threatZ)
            || !float.IsFinite(maxDistanceMeters) || maxDistanceMeters <= 0.1f)
            return 0;

        float dx = selfX - threatX;
        float dz = selfZ - threatZ;
        float lenSq = dx * dx + dz * dz;
        float baseX;
        float baseZ;
        if (lenSq > 1e-6f)
        {
            float inv = 1f / MathF.Sqrt(lenSq);
            baseX = dx * inv;
            baseZ = dz * inv;
        }
        else
        {
            baseX = 1f;
            baseZ = 0f;
        }

        int count = Math.Min(destination.Length, MaxFleeCandidates);
        for (int i = 0; i < count; i++)
        {
            float angle = FleeAnglesRad[i];
            float dist = maxDistanceMeters * FleeDistanceFactors[i];
            float cos = MathF.Cos(angle);
            float sin = MathF.Sin(angle);
            float dirX = baseX * cos - baseZ * sin;
            float dirZ = baseX * sin + baseZ * cos;
            destination[i] = (selfX + dirX * dist, selfY, selfZ + dirZ * dist);
        }
        return count;
    }

    public const float FleeThreatReplanMinDot = -0.15f;

    public static bool IsSnapOnFloor(
        float goalY,
        float snappedY,
        float maxVerticalGapMeters = DefaultMaxSnapVerticalGapMeters) =>
        float.IsFinite(goalY)
        && float.IsFinite(snappedY)
        && float.IsFinite(maxVerticalGapMeters)
        && maxVerticalGapMeters >= 0f
        && MathF.Abs(snappedY - goalY) <= maxVerticalGapMeters;

    public static bool ShouldReplanFlee(
        bool goalSet,
        bool goalIsFlee,
        float selfX,
        float selfZ,
        float goalX,
        float goalZ,
        float threatX,
        float threatZ,
        float goalMoveMeters)
    {
        if (!goalSet || !goalIsFlee) return true;
        if (!float.IsFinite(selfX) || !float.IsFinite(selfZ)
            || !float.IsFinite(goalX) || !float.IsFinite(goalZ)
            || !float.IsFinite(threatX) || !float.IsFinite(threatZ)
            || !float.IsFinite(goalMoveMeters) || goalMoveMeters < 0f)
            return true;

        double toGoalX = (double)goalX - selfX;
        double toGoalZ = (double)goalZ - selfZ;
        double toGoalLenSq = toGoalX * toGoalX + toGoalZ * toGoalZ;
        if (toGoalLenSq <= (double)goalMoveMeters * goalMoveMeters) return true;

        double awayX = (double)selfX - threatX;
        double awayZ = (double)selfZ - threatZ;
        double awayLenSq = awayX * awayX + awayZ * awayZ;
        if (awayLenSq <= 1e-6) return false;

        double dot = (toGoalX * awayX + toGoalZ * awayZ) / (Math.Sqrt(toGoalLenSq) * Math.Sqrt(awayLenSq));
        return dot < FleeThreatReplanMinDot;
    }
}
