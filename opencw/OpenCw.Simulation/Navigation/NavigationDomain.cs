using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services;
using NavmeshTriangleFlags = Radicle.Interop.NavmeshTriangleFlags;

namespace OpenCommonwealth.Services.Navigation;

public sealed record NavDoor(int Triangle, string Door);

public sealed record NavmeshData(
    string FormKey,
    float[] Vertices,
    int[] Triangles,
    NavDoor[] Doors,
    uint[]? TriangleClass = null,
    PlainNavLink[]? Links = null,
    uint[]? TriangleFlags = null,
    NavCoverNode[]? CoverNodes = null);

public readonly record struct NavProfile(float RadiusMeters, float HeightMeters, uint Layers)
{
    public const uint AllTriangles = 1;
    public const uint LargeAllowed = 2;
    public const uint WaterAllowed = 4;
    public const uint JumpAllowed = 8;
    public const uint VaultAllowed = 16;
    public const uint DryNormal = 32;
    public const uint DryLarge = 64;
    public const float MinRadiusMeters = 0.15f;
    public const float MaxRadiusMeters = 2.5f;
    public const float MinHeightMeters = 0.35f;
    public const float MaxHeightMeters = 5.0f;

    public NavCapabilities? Capabilities { get; init; }

    public static readonly NavProfile Biped = new(35f * WorldScale.Fo4ToGodot, 128f * WorldScale.Fo4ToGodot, AllTriangles);

    public NavProfile WithCapabilities(NavCapabilities capabilities, bool large = false) =>
        this with { Layers = capabilities.ToLayerMask(large), Capabilities = capabilities };
}

public enum NavTriangleCostKind
{
    Standard,
    Preferred,
    Water,
}

public enum NavLinkDirection
{
    Bidirectional,
    OneWayDropDown,
    OneWayReverseDropDown,
    TooHighDrop,
}

public static class NavTriangleRules
{
    public const uint PreferredFlagMask = NavmeshTriangleFlags.Preferred;
    public const uint WaterFlagMask = NavmeshTriangleFlags.Water;
    public const float PreferredTravelCost = 0.65f;
    public const float StandardTravelCost = 1.0f;
    public const float WaterTravelCost = 4.0f;
    public const float WaterCrossingCost = 5.0f;
    public const float MinTriangleAreaSqMeters = 1e-4f;

    public static bool HasValidArea(
        float ax, float ay, float az,
        float bx, float by, float bz,
        float cx, float cy, float cz)
    {
        if (!float.IsFinite(ax) || !float.IsFinite(ay) || !float.IsFinite(az)
            || !float.IsFinite(bx) || !float.IsFinite(by) || !float.IsFinite(bz)
            || !float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(cz))
            return false;

        float abx = bx - ax;
        float aby = by - ay;
        float abz = bz - az;
        float acx = cx - ax;
        float acy = cy - ay;
        float acz = cz - az;
        float nx = aby * acz - abz * acy;
        float ny = abz * acx - abx * acz;
        float nz = abx * acy - aby * acx;
        float crossSq = nx * nx + ny * ny + nz * nz;
        float minCross = 2f * MinTriangleAreaSqMeters;
        return crossSq >= minCross * minCross;
    }

    public static NavTriangleCostKind ClassifyCost(uint flags)
    {
        if ((flags & WaterFlagMask) != 0) return NavTriangleCostKind.Water;
        if ((flags & PreferredFlagMask) != 0) return NavTriangleCostKind.Preferred;
        return NavTriangleCostKind.Standard;
    }

    public static float TravelCostOf(NavTriangleCostKind kind, bool isWaterCrossing = false)
    {
        if (kind == NavTriangleCostKind.Preferred) return PreferredTravelCost;
        if (kind == NavTriangleCostKind.Water) return isWaterCrossing ? WaterCrossingCost : WaterTravelCost;
        return StandardTravelCost;
    }

    public static float EnterCostOf(NavTriangleCostKind kind) =>
        kind == NavTriangleCostKind.Water ? WaterCrossingCost : 0.0f;

    /// <summary>Checks whether an actor layer mask is permitted to traverse a triangle with the given flags.</summary>
    public static bool CanTraverse(uint flags, uint profileLayers)
    {
        if ((flags & WaterFlagMask) != 0 && (profileLayers & NavProfile.WaterAllowed) == 0)
            return false;
        return true;
    }

    public static uint RegionLayers(NavTriangleCostKind kind, uint baseLayers)
    {
        if (kind == NavTriangleCostKind.Water)
            return baseLayers | NavProfile.WaterAllowed;
        uint dry = (baseLayers & NavProfile.AllTriangles) != 0 ? NavProfile.DryNormal : 0u;
        if ((baseLayers & NavProfile.LargeAllowed) != 0) dry |= NavProfile.DryLarge;
        return baseLayers | dry;
    }

    public static bool TryAlignTriangleFlags(
        int[] walkTriangles,
        ReadOnlySpan<(int A, int B, int C, uint Flags)> rawTriangles,
        out uint[]? flags)
    {
        flags = null;
        if (walkTriangles.Length % 3 != 0) return false;
        int expected = walkTriangles.Length / 3;
        if (expected <= 0 || rawTriangles.Length != expected) return false;
        var aligned = new uint[expected];
        bool anyFlag = false;
        for (int i = 0; i < expected; i++)
        {
            int wa = walkTriangles[i * 3];
            int wb = walkTriangles[i * 3 + 1];
            int wc = walkTriangles[i * 3 + 2];
            var raw = rawTriangles[i];
            bool placeholder = wa == 0 && wb == 0 && wc == 0;
            if (!placeholder && (wa != raw.A || wb != raw.B || wc != raw.C))
                return false;
            aligned[i] = raw.Flags;
            if ((raw.Flags & (PreferredFlagMask | WaterFlagMask)) != 0)
                anyFlag = true;
        }
        flags = anyFlag ? aligned : null;
        return true;
    }
}

public static class NavLinkRules
{
    public const float MaxBidirectionalStepMeters = 0.75f;
    public const float MaxDropDownMeters = 4.0f;

    public static NavLinkDirection Classify(
        float startY,
        float endY,
        float maxClimbMeters = MaxBidirectionalStepMeters,
        float maxDropMeters = MaxDropDownMeters)
    {
        if (!float.IsFinite(startY) || !float.IsFinite(endY))
            return NavLinkDirection.TooHighDrop;
        float drop = startY - endY;
        if (MathF.Abs(drop) <= maxClimbMeters) return NavLinkDirection.Bidirectional;
        if (drop > maxClimbMeters)
            return drop <= maxDropMeters ? NavLinkDirection.OneWayDropDown : NavLinkDirection.TooHighDrop;
        return -drop <= maxDropMeters ? NavLinkDirection.OneWayReverseDropDown : NavLinkDirection.TooHighDrop;
    }

    public static bool CanTraverseLink(float startY, float endY, in NavCapabilities capabilities)
    {
        if (!float.IsFinite(startY) || !float.IsFinite(endY)) return false;
        float deltaY = endY - startY;
        if (deltaY > MaxBidirectionalStepMeters)
            return capabilities.CanJump && deltaY <= capabilities.MaxJumpMeters;
        if (deltaY < -MaxBidirectionalStepMeters)
            return -deltaY <= capabilities.MaxDropMeters;
        return true;
    }
}

public sealed record PlainNavLink(int Triangle, int Edge, string Target, int TargetTriangle, int TargetEdge, float[] Start, float[] End, DoorVerdict Verdict);

public sealed record PlainNavDoor(string Door, int[] Triangles);

public sealed record PlainNavView(string FormKey, float MetresPerUnit, float[] Vertices, int[] Triangles, uint[] TriangleClass, PlainNavLink[] Links, PlainNavDoor[] Doors, NavCoverNode[]? CoverNodes = null);

public readonly record struct NavWalkResult(IReadOnlyList<NavmeshData> Meshes, IReadOnlyList<string> Skipped);

public readonly record struct PlainNavProfile(float Radius, float Height, bool Large);

public static class NavWalkImport
{
    public const float LinkReach = 0.3f;
    private static readonly ConditionalWeakTable<object, object> Forbidden = new();

    public static uint CachedForbiddenClass(object env, Func<uint> scan) => (uint)Forbidden.GetValue(env, _ => scan());

    public static NavmeshData ToData(PlainNavView view)
    {
        if (!float.IsFinite(view.MetresPerUnit) || !(view.MetresPerUnit > 0f)) throw new ArgumentException("the walk view has no metres-per-unit scale", nameof(view));
        var scale = WorldScale.Fo4ToGodot / view.MetresPerUnit;
        float[] Scaled(float[] values) => values.Select(v => v * scale).ToArray();
        var links = view.Links.Where(l => l.Verdict == DoorVerdict.Passable).Select(l => l with { Start = Scaled(l.Start), End = Scaled(l.End) }).ToArray();
        var doors = view.Doors.SelectMany(d => d.Triangles.Select(t => new NavDoor(t, d.Door))).ToArray();
        var covers = view.CoverNodes is { } nodes
            ? nodes.Select(c => c with { Edge = c.Edge.Scaled(scale) }).ToArray()
            : null;
        return new NavmeshData(view.FormKey, Scaled(view.Vertices), view.Triangles, doors, view.TriangleClass, links, CoverNodes: covers);
    }

    public static NavProfile Profile(PlainNavProfile plain)
    {
        float radius = float.IsFinite(plain.Radius) && plain.Radius > 0f
            ? Math.Clamp(plain.Radius, NavProfile.MinRadiusMeters, NavProfile.MaxRadiusMeters)
            : NavProfile.Biped.RadiusMeters;
        float height = float.IsFinite(plain.Height) && plain.Height > 0f
            ? Math.Clamp(plain.Height, NavProfile.MinHeightMeters, NavProfile.MaxHeightMeters)
            : NavProfile.Biped.HeightMeters;
        return NavProfile.Biped with
        {
            RadiusMeters = radius,
            HeightMeters = height,
            Layers = plain.Large ? NavProfile.LargeAllowed : NavProfile.AllTriangles,
        };
    }
}
