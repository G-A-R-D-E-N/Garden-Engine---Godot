using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Looks;

public static class FaceMorphLimits
{
    public const float VanillaAxis = 1f;
    public const float ExtendedAxis = 2f;
    public const float VanillaReach = 3f;
    public const float HardReach = 4f;

    public static float ClampAxis(float value, float limit) =>
        float.IsFinite(value) ? Math.Clamp(value, -limit, limit) : 0f;

    public static float SoftLimit(float total)
    {
        float magnitude = MathF.Abs(total);
        return magnitude <= VanillaReach
            ? total
            : MathF.CopySign(HardReach - (HardReach - VanillaReach) * MathF.Exp((VanillaReach - magnitude) / (HardReach - VanillaReach)), total);
    }
}

public static class FaceMorphAsymmetry
{
    public const float MidlineBandMeters = 0.02f;
    public const float SeamLockMeters = 0.005f;
    public const float SeamFalloffMeters = 0.02f;
    private const float WeldMeters = 1e-5f;
    private const int HeightAxis = 1;

    public static (float Weight, float Skew) Split(float total, float asymmetry)
    {
        float left = FaceMorphLimits.SoftLimit(total - asymmetry);
        float right = FaceMorphLimits.SoftLimit(total + asymmetry);
        return ((left + right) / 2f, (right - left) / 2f);
    }

    public static (float Weight, float Skew) Held(float weight, float skew)
    {
        if (MathF.Abs(weight) + MathF.Abs(skew) <= FaceMorphLimits.HardReach) return (weight, skew);
        float left = FaceMorphLimits.ClampAxis(weight - skew, FaceMorphLimits.HardReach);
        float right = FaceMorphLimits.ClampAxis(weight + skew, FaceMorphLimits.HardReach);
        return ((left + right) / 2f, (right - left) / 2f);
    }

    public static float Side(float lateralMeters) =>
        2f * SmoothStep(-MidlineBandMeters, MidlineBandMeters, lateralMeters) - 1f;

    public static float VertexWeight(float weight, float skew, float lateralMeters, float seamDistanceMeters)
    {
        float locked = weight * SmoothStep(0f, SeamLockMeters, seamDistanceMeters);
        return skew == 0f
            ? locked
            : locked + skew * Side(lateralMeters) * SmoothStep(0f, SeamFalloffMeters, seamDistanceMeters);
    }

    public static float[] SeamDistances(ReadOnlySpan<float> positions, ReadOnlySpan<int> triangles)
    {
        var distances = new float[positions.Length / 3];
        Array.Fill(distances, float.PositiveInfinity);
        var seam = LowestLoop(OpenEdges(WeldedIds(positions), triangles), positions);
        for (int v = 0; v < distances.Length; v++)
        {
            float nearest = float.PositiveInfinity;
            foreach (int s in seam)
                nearest = MathF.Min(nearest, DistanceSquared(positions, v, s));
            distances[v] = MathF.Sqrt(nearest);
        }
        return distances;
    }

    private static int[] WeldedIds(ReadOnlySpan<float> positions)
    {
        var first = new Dictionary<(int, int, int), int>();
        var ids = new int[positions.Length / 3];
        for (int v = 0; v < ids.Length; v++)
        {
            var cell = (Cell(positions[v * 3]), Cell(positions[v * 3 + 1]), Cell(positions[v * 3 + 2]));
            if (!first.TryGetValue(cell, out ids[v]))
                first[cell] = ids[v] = v;
        }
        return ids;
    }

    private static int Cell(float meters) => (int)MathF.Round(meters / WeldMeters);

    private static List<(int A, int B)> OpenEdges(int[] weld, ReadOnlySpan<int> triangles)
    {
        var uses = new Dictionary<(int A, int B), int>();
        for (int t = 0; t + 2 < triangles.Length; t += 3)
        {
            for (int side = 0; side < 3; side++)
            {
                int a = weld[triangles[t + side]], b = weld[triangles[t + (side + 1) % 3]];
                if (a == b) continue;
                var edge = a < b ? (a, b) : (b, a);
                uses[edge] = uses.GetValueOrDefault(edge) + 1;
            }
        }
        var open = new List<(int, int)>();
        foreach (var (edge, count) in uses)
            if (count == 1) open.Add(edge);
        return open;
    }

    private static List<int> LowestLoop(List<(int A, int B)> edges, ReadOnlySpan<float> positions)
    {
        var parent = new Dictionary<int, int>();
        int Root(int v)
        {
            parent.TryAdd(v, v);
            while (parent[v] != v) v = parent[v] = parent[parent[v]];
            return v;
        }
        foreach (var (a, b) in edges) parent[Root(a)] = Root(b);

        int lowest = -1;
        foreach (int v in parent.Keys)
            if (lowest < 0 || positions[v * 3 + HeightAxis] < positions[lowest * 3 + HeightAxis]) lowest = v;

        var loop = new List<int>();
        if (lowest < 0) return loop;
        int neck = Root(lowest);
        foreach (int v in new List<int>(parent.Keys))
            if (Root(v) == neck) loop.Add(v);
        return loop;
    }

    private static float DistanceSquared(ReadOnlySpan<float> positions, int a, int b)
    {
        float x = positions[a * 3] - positions[b * 3];
        float y = positions[a * 3 + 1] - positions[b * 3 + 1];
        float z = positions[a * 3 + 2] - positions[b * 3 + 2];
        return x * x + y * y + z * z;
    }

    private static float SmoothStep(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
