using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Services.Navigation;

public sealed record NavDoor(int Triangle, string Door);

public sealed record NavmeshData(
    string FormKey,
    float[] Vertices,
    int[] Triangles,
    NavDoor[] Doors,
    uint[]? TriangleClass = null,
    PlainNavLink[]? Links = null);

public readonly record struct NavProfile(float RadiusMeters, float HeightMeters, uint Layers)
{
    public const uint AllTriangles = 1;
    public const uint LargeAllowed = 2;

    public static readonly NavProfile Biped = new(35f * WorldScale.Fo4ToGodot, 128f * WorldScale.Fo4ToGodot, AllTriangles);
}

public sealed record PlainNavLink(int Triangle, int Edge, string Target, int TargetTriangle, int TargetEdge, float[] Start, float[] End, DoorVerdict Verdict);

public sealed record PlainNavDoor(string Door, int[] Triangles);

public sealed record PlainNavView(string FormKey, float MetresPerUnit, float[] Vertices, int[] Triangles, uint[] TriangleClass, PlainNavLink[] Links, PlainNavDoor[] Doors);

public readonly record struct NavWalkResult(IReadOnlyList<NavmeshData> Meshes, IReadOnlyList<string> Skipped);

public readonly record struct PlainNavProfile(float Radius, float Height, bool Large);

public static class NavWalkImport
{
    private static readonly ConditionalWeakTable<object, object> Forbidden = new();

    public static uint CachedForbiddenClass(object env, Func<uint> scan) => (uint)Forbidden.GetValue(env, _ => scan());

    public static NavmeshData ToData(PlainNavView view)
    {
        if (!(view.MetresPerUnit > 0f)) throw new ArgumentException("the walk view has no metres-per-unit scale", nameof(view));
        var scale = WorldScale.Fo4ToGodot / view.MetresPerUnit;
        float[] Scaled(float[] values) => values.Select(v => v * scale).ToArray();
        var links = view.Links.Where(l => l.Verdict == DoorVerdict.Passable).Select(l => l with { Start = Scaled(l.Start), End = Scaled(l.End) }).ToArray();
        var doors = view.Doors.SelectMany(d => d.Triangles.Select(t => new NavDoor(t, d.Door))).ToArray();
        return new NavmeshData(view.FormKey, Scaled(view.Vertices), view.Triangles, doors, view.TriangleClass, links);
    }

    public static NavProfile Profile(PlainNavProfile plain) =>
        NavProfile.Biped with
        {
            RadiusMeters = plain.Radius,
            HeightMeters = plain.Height,
            Layers = plain.Large ? NavProfile.LargeAllowed : NavProfile.AllTriangles,
        };
}
