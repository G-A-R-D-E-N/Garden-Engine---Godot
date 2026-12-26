using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Physics;

public static class SpawnFloorSearchRules
{
    public const float MinFloorNormalY = 0.5f;
    public const float FloorFootClearance = 0.05f;
    public const float HeadRayStartOffset = 0.15f;
    public const float ChestHeightOffset = 1.0f;
    public const int MaxBlockedSides = 2;
    public const int GridDivisions = 14;
    public const float TeleportDoorOffsetMeters = 1.5f;
    public const string CocMarkerEditorId = "COCMarkerHeading";

    public static IReadOnlyList<float> CocStartHeights { get; } = [1.5f, 6f];

    public static IReadOnlyList<string> SpawnMarkerGroups { get; } =
    [
        "room_markers",
        "npc_spawns",
        "idle_markers",
        "furniture",
    ];

    public static IReadOnlyList<float> TeleportDoorOffsets { get; } =
    [
        TeleportDoorOffsetMeters,
        -TeleportDoorOffsetMeters,
        0f,
    ];

    public static bool IsStandableFloorNormal(float normalY) =>
        float.IsFinite(normalY) && normalY >= MinFloorNormalY;

    public static bool HasSideClearance(int blockedSides) =>
        blockedSides >= 0 && blockedSides <= MaxBlockedSides;

    public static double ComputeGridSampleCoord(double min, double max, int index, int divisions = GridDivisions)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || divisions <= 0)
            return 0.0;
        double t = (index + 0.5) / divisions;
        return min + (max - min) * t;
    }

    public static double ComputePlanarDistanceSquared(double x, double z, double centerX, double centerZ)
    {
        if (!double.IsFinite(x) || !double.IsFinite(z) || !double.IsFinite(centerX) || !double.IsFinite(centerZ))
            return double.PositiveInfinity;
        double dx = x - centerX;
        double dz = z - centerZ;
        return dx * dx + dz * dz;
    }

    public static bool IsCloserToCenter(
        double x,
        double z,
        double centerX,
        double centerZ,
        double bestScore,
        out double score)
    {
        score = ComputePlanarDistanceSquared(x, z, centerX, centerZ);
        return score < bestScore;
    }

    public static bool IsCocMarkerName(string? name, string editorIdPrefix) =>
        !string.IsNullOrEmpty(name)
        && !string.IsNullOrEmpty(editorIdPrefix)
        && name.StartsWith(editorIdPrefix, StringComparison.Ordinal);
}
