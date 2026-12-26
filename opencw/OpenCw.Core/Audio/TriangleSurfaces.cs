using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct SurfacePartKey((int X, int Y, int Z) First, (int X, int Y, int Z) Second = default, (int X, int Y, int Z) Third = default);

public static class TriangleSurfaces
{
    private const float CellsPerMeter = 100f;

    public static SurfacePartKey BoxKey(Vector3 x, Vector3 y, Vector3 z) => new(Key(x), Key(y), Key(z));

    public static SurfacePartKey TriangleKey(Vector3 a, Vector3 b, Vector3 c)
    {
        Span<(int X, int Y, int Z)> corners = [Key(a), Key(b), Key(c)];
        corners.Sort();
        return new(corners[0], corners[1], corners[2]);
    }

    public static (int X, int Y, int Z) Key(Vector3 centre) =>
        ((int)MathF.Round(centre.X * CellsPerMeter), (int)MathF.Round(centre.Y * CellsPerMeter), (int)MathF.Round(centre.Z * CellsPerMeter));

    public static Vector3 Centre(ReadOnlySpan<Vector3> points)
    {
        var sum = Vector3.Zero;
        foreach (var point in points) sum += point;
        return points.Length == 0 ? sum : sum / points.Length;
    }

    public static string? MaterialAt(IReadOnlyList<(Vector3 At, string? Material)> parts, Vector3 point)
    {
        string? material = null;
        var best = float.MaxValue;
        foreach (var part in parts)
        {
            var distance = Vector3.DistanceSquared(part.At, point);
            if (distance >= best) continue;
            (best, material) = (distance, part.Material);
        }
        return material;
    }

    public static int Nearest(ReadOnlySpan<Vector3> faces, Vector3 point)
    {
        var found = -1;
        var best = float.MaxValue;
        for (var i = 0; i + 2 < faces.Length; i += 3)
        {
            var distance = DistanceSquared(point, faces[i], faces[i + 1], faces[i + 2]);
            if (distance >= best) continue;
            (best, found) = (distance, i / 3);
        }
        return found;
    }

    public static float DistanceSquared(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = point - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return Vector3.DistanceSquared(point, a);
        var bp = point - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return Vector3.DistanceSquared(point, b);
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return Vector3.DistanceSquared(point, a + ab * (d1 / (d1 - d3)));
        var cp = point - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return Vector3.DistanceSquared(point, c);
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return Vector3.DistanceSquared(point, a + ac * (d2 / (d2 - d6)));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return Vector3.DistanceSquared(point, b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6))));
        var total = va + vb + vc;
        return total == 0 ? Vector3.DistanceSquared(point, a) : Vector3.DistanceSquared(point, a + ab * (vb / total) + ac * (vc / total));
    }
}
