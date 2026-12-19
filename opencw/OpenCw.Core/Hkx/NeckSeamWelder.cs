using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Hkx;

public sealed class SeamSurfaceData
{
    public SeamSurfaceData(Vector3[] positions, Vector3[] normals, float[]? tangents, bool isHead)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(normals);
        Positions = positions;
        Normals = normals;
        Tangents = tangents;
        IsHead = isHead;
    }

    public Vector3[] Positions { get; }
    public Vector3[] Normals { get; }
    public float[]? Tangents { get; }
    public bool IsHead { get; }
    public bool Modified { get; internal set; }
}

public static class NeckSeamWelder
{
    public const float DefaultPositionToleranceMeters = 0.002f;
    public const float DefaultMinNormalDot = 0.25f;

    public static bool IsHeadSkinShape(string? shapeName)
    {
        if (string.IsNullOrWhiteSpace(shapeName)) return false;
        if (!shapeName.Contains("Head", StringComparison.OrdinalIgnoreCase)) return false;
        return !shapeName.Contains("HeadRear", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Gore", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Eye", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Hair", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Brow", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Beard", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBodySkinShape(string? shapeName)
    {
        if (string.IsNullOrWhiteSpace(shapeName)) return false;
        return shapeName.Contains("Body", StringComparison.OrdinalIgnoreCase)
            && !shapeName.Contains("Gore", StringComparison.OrdinalIgnoreCase);
    }

    public static int WeldSeamNormals(
        IReadOnlyList<SeamSurfaceData> surfaces,
        float positionToleranceMeters = DefaultPositionToleranceMeters,
        float minNormalDot = DefaultMinNormalDot)
    {
        if (surfaces is null || surfaces.Count < 2) return 0;
        float tol = float.IsFinite(positionToleranceMeters) && positionToleranceMeters > 0f
            ? positionToleranceMeters
            : DefaultPositionToleranceMeters;
        float tolSq = tol * tol;
        float invCell = 1f / tol;

        var headGrid = BuildSpatialGrid(surfaces, wantHead: true, invCell);
        if (headGrid.Count == 0) return 0;
        var bodyGrid = BuildSpatialGrid(surfaces, wantHead: false, invCell);
        if (bodyGrid.Count == 0) return 0;

        var welded = 0;
        var visitedBody = new HashSet<(int Surface, int Vertex)>();
        var visitedHead = new HashSet<(int Surface, int Vertex)>();
        var cluster = new List<(int Surface, int Vertex)>();

        for (int s = 0; s < surfaces.Count; s++)
        {
            var body = surfaces[s];
            if (body.IsHead || body.Positions.Length != body.Normals.Length) continue;
            for (int v = 0; v < body.Positions.Length; v++)
            {
                if (visitedBody.Contains((s, v))) continue;
                var pos = body.Positions[v];
                if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z)) continue;
                var bodyNormal = SafeNormalize(body.Normals[v]);
                if (bodyNormal == Vector3.Zero) continue;

                cluster.Clear();
                var query = new SeamQuery(pos, bodyNormal, tolSq, invCell, minNormalDot);
                CollectMatches(surfaces, headGrid, query, visitedHead, cluster);
                if (cluster.Count == 0) continue;

                CollectMatches(surfaces, bodyGrid, query, visitedBody, cluster);
                if (ApplyClusterAverage(surfaces, cluster, visitedBody, visitedHead))
                    welded += cluster.Count;
            }
        }
        return welded;
    }

    private static Dictionary<(int X, int Y, int Z), List<(int Surface, int Vertex)>> BuildSpatialGrid(
        IReadOnlyList<SeamSurfaceData> surfaces,
        bool wantHead,
        float invCell)
    {
        var grid = new Dictionary<(int, int, int), List<(int, int)>>();
        for (int s = 0; s < surfaces.Count; s++)
        {
            var surf = surfaces[s];
            if (surf.IsHead != wantHead || surf.Positions.Length != surf.Normals.Length) continue;
            for (int v = 0; v < surf.Positions.Length; v++)
            {
                var p = surf.Positions[v];
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) continue;
                var cell = CellOf(p, invCell);
                if (!grid.TryGetValue(cell, out var bucket))
                {
                    bucket = new List<(int, int)>(4);
                    grid[cell] = bucket;
                }
                bucket.Add((s, v));
            }
        }
        return grid;
    }

    private readonly record struct SeamQuery(
        Vector3 Anchor,
        Vector3 AnchorNormal,
        float TolSq,
        float InvCell,
        float MinNormalDot);

    private static void CollectMatches(
        IReadOnlyList<SeamSurfaceData> surfaces,
        Dictionary<(int X, int Y, int Z), List<(int Surface, int Vertex)>> grid,
        SeamQuery query,
        HashSet<(int Surface, int Vertex)>? excluded,
        List<(int Surface, int Vertex)> output)
    {
        var (cx, cy, cz) = CellOf(query.Anchor, query.InvCell);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
                    for (int i = 0; i < bucket.Count; i++)
                    {
                        var (si, vi) = bucket[i];
                        if (excluded is not null && excluded.Contains((si, vi))) continue;
                        var surf = surfaces[si];
                        if (Vector3.DistanceSquared(query.Anchor, surf.Positions[vi]) > query.TolSq) continue;
                        var n = SafeNormalize(surf.Normals[vi]);
                        if (n == Vector3.Zero || Vector3.Dot(query.AnchorNormal, n) < query.MinNormalDot) continue;
                        output.Add((si, vi));
                    }
                }
    }

    private static bool ApplyClusterAverage(
        IReadOnlyList<SeamSurfaceData> surfaces,
        List<(int Surface, int Vertex)> cluster,
        HashSet<(int Surface, int Vertex)> visitedBody,
        HashSet<(int Surface, int Vertex)> visitedHead)
    {
        var headSum = Vector3.Zero;
        var bodySum = Vector3.Zero;
        for (int i = 0; i < cluster.Count; i++)
        {
            var (si, vi) = cluster[i];
            var n = SafeNormalize(surfaces[si].Normals[vi]);
            if (surfaces[si].IsHead)
                headSum += n;
            else
            {
                bodySum += n;
                visitedBody.Add((si, vi));
            }
        }
        var avg = SafeNormalize(SafeNormalize(headSum) + SafeNormalize(bodySum));
        if (avg == Vector3.Zero) return false;

        for (int i = 0; i < cluster.Count; i++)
        {
            var (si, vi) = cluster[i];
            var surf = surfaces[si];
            if (surf.IsHead) visitedHead.Add((si, vi));
            surf.Normals[vi] = avg;
            ReorthogonalizeTangent(surf.Tangents, vi, avg);
            surf.Modified = true;
        }
        return true;
    }

    private static void ReorthogonalizeTangent(float[]? tangents, int vertexIndex, Vector3 normal)
    {
        if (tangents is null) return;
        int offset = vertexIndex * 4;
        if (offset + 3 >= tangents.Length) return;
        var t = new Vector3(tangents[offset], tangents[offset + 1], tangents[offset + 2]);
        var ortho = SafeNormalize(t - normal * Vector3.Dot(t, normal));
        if (ortho == Vector3.Zero) return;
        tangents[offset] = ortho.X;
        tangents[offset + 1] = ortho.Y;
        tangents[offset + 2] = ortho.Z;
    }

    private static (int X, int Y, int Z) CellOf(Vector3 p, float invCell) =>
        ((int)MathF.Floor(p.X * invCell), (int)MathF.Floor(p.Y * invCell), (int)MathF.Floor(p.Z * invCell));

    private static Vector3 SafeNormalize(Vector3 v)
    {
        float lenSq = v.LengthSquared();
        return float.IsFinite(lenSq) && lenSq > 1e-12f ? v / MathF.Sqrt(lenSq) : Vector3.Zero;
    }
}
