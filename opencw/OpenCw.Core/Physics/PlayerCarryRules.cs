using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Physics;

public static class PlayerCarryRules
{
    public static readonly IReadOnlyList<string> UncarriableGroups =
    [
        "containers",
        "doors",
        "teleport_doors",
        "furniture",
        "terminals",
        "actors",
    ];

    public static float ComputeLargestExtent(float currentLargest, float sizeX, float sizeY, float sizeZ)
    {
        float extent = MathF.Max(sizeX, MathF.Max(sizeY, sizeZ));
        return MathF.Max(currentLargest, extent);
    }
}
