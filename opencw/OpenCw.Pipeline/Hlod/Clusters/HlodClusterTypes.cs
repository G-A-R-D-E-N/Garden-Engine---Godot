using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Hlod;

public readonly record struct HlodMegaChunk(
    float MinX, float MinY, float MinZ,
    float MaxX, float MaxY, float MaxZ,
    int FirstIndex, int IndexCount,
    float ConeAxisX = 0f, float ConeAxisY = 0f, float ConeAxisZ = 0f, float ConeCutoff = 1f,
    float SelfError = 0f, float ParentError = float.MaxValue);


public readonly record struct HlodClusterNode(
    int Id,
    int GroupId,
    int ParentGroupId,
    double CenterX, double CenterY, double CenterZ,
    double Radius,
    double ParentCenterX, double ParentCenterY, double ParentCenterZ,
    double ParentRadius,
    double SelfError,
    double ParentError,
    double ConeAxisX, double ConeAxisY, double ConeAxisZ,
    double ConeCutoff,
    int FirstIndex,
    int TriangleCount);


public readonly record struct HlodClusterMesh(int[] Indices, HlodClusterNode[] Nodes);


public sealed record HlodSurfaceClusterData(
    int SurfaceIndex,
    bool Index16,
    byte[] SourceIndexBytes,
    HlodClusterNode[] LocalNodes,
    int TotalLeafIndices,
    byte[]? UncompressedVertexData = null,
    byte[]? UncompressedAttributeData = null,
    int VertexCount = 0,
    HlodMegaChunk[]? MegaChunks = null);


public delegate int[]? HlodGroupSimplifier(ReadOnlySpan<float> localPositions, ReadOnlySpan<int> localIndices, int targetIndexCount);


public static class HlodClusterDag
{
    public const int MaxClusterVertices = 64;
    public const int MaxClusterTriangles = 124;
    public const double MinDistance = 1e-4;

    public static double ProjectedErrorPx(double worldError, double centerX, double centerY, double centerZ, double radius,
                                          double camX, double camY, double camZ, double projectionScale)
    {
        if (!double.IsFinite(worldError) || worldError <= 0.0 || !double.IsFinite(projectionScale) || projectionScale <= 0.0)
            return 0.0;
        if (double.IsPositiveInfinity(worldError)) return double.PositiveInfinity;
        double dx = centerX - camX;
        double dy = centerY - camY;
        double dz = centerZ - camZ;
        double d = Math.Max(Math.Sqrt(dx * dx + dy * dy + dz * dz) - Math.Max(0.0, radius), MinDistance);
        return worldError * projectionScale / d;
    }

    public static bool IsBackfaceCulled(in HlodClusterNode node, double camX, double camY, double camZ)
    {
        if (!double.IsFinite(node.ConeCutoff) || node.ConeCutoff >= 1.0) return false;
        double dx = node.CenterX - camX;
        double dy = node.CenterY - camY;
        double dz = node.CenterZ - camZ;
        double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (len <= MinDistance) return false;
        double proj = dx * node.ConeAxisX + dy * node.ConeAxisY + dz * node.ConeAxisZ;
        return proj >= node.ConeCutoff * len + Math.Max(0.0, node.Radius);
    }

    public static bool IsSelected(in HlodClusterNode node, double camX, double camY, double camZ,
                                  double projectionScale, double thresholdPx, bool allowBackfaceCull = false)
    {
        if (!double.IsFinite(thresholdPx) || thresholdPx <= 0.0) return false;
        double selfPx = ProjectedErrorPx(node.SelfError, node.CenterX, node.CenterY, node.CenterZ, node.Radius,
                                         camX, camY, camZ, projectionScale);
        double parentPx = double.IsPositiveInfinity(node.ParentError)
            ? double.PositiveInfinity
            : ProjectedErrorPx(node.ParentError, node.ParentCenterX, node.ParentCenterY, node.ParentCenterZ, node.ParentRadius,
                               camX, camY, camZ, projectionScale);
        if (!(selfPx <= thresholdPx && parentPx > thresholdPx)) return false;
        if (allowBackfaceCull && IsBackfaceCulled(node, camX, camY, camZ)) return false;
        return true;
    }

    public static List<int> SelectCut(IReadOnlyList<HlodClusterNode> nodes, double camX, double camY, double camZ,
                                      double projectionScale, double thresholdPx, bool allowBackfaceCull = false)
    {
        var selected = new List<int>();
        for (int i = 0; i < nodes.Count; i++)
            if (IsSelected(nodes[i], camX, camY, camZ, projectionScale, thresholdPx, allowBackfaceCull))
                selected.Add(nodes[i].Id);
        return selected;
    }

    public static bool IsMonotonic(IReadOnlyList<HlodClusterNode> nodes)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (n.SelfError < 0.0 || n.ParentError < n.SelfError) return false;
            if (double.IsFinite(n.ParentError))
            {
                double dx = n.CenterX - n.ParentCenterX;
                double dy = n.CenterY - n.ParentCenterY;
                double dz = n.CenterZ - n.ParentCenterZ;
                double dist = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist + n.Radius > n.ParentRadius + 1e-6) return false;
            }
        }
        return true;
    }
}


public sealed class HlodRangeAllocator
{
    private readonly List<(int Start, int Length)> _free = new();

    public int Capacity { get; }
    public int Used { get; private set; }
    public int HighWater { get; private set; }
    public int LargestFree
    {
        get
        {
            int max = 0;
            for (int i = 0; i < _free.Count; i++)
                if (_free[i].Length > max) max = _free[i].Length;
            return max;
        }
    }

    public HlodRangeAllocator(int capacity)
    {
        Capacity = Math.Max(0, capacity);
        if (Capacity > 0) _free.Add((0, Capacity));
    }

    public HlodRangeAllocator Clone()
    {
        var copy = new HlodRangeAllocator(0);
        copy._free.AddRange(_free);
        copy.Used = Used;
        copy.HighWater = HighWater;
        return copy;
    }

    public bool TryAllocate(int count, out int start)
    {
        start = -1;
        if (count <= 0) return false;
        int best = -1;
        int bestLen = int.MaxValue;
        for (int i = 0; i < _free.Count; i++)
        {
            int len = _free[i].Length;
            if (len >= count && len < bestLen)
            {
                best = i;
                bestLen = len;
                if (len == count) break;
            }
        }
        if (best < 0) return false;

        var block = _free[best];
        start = block.Start;
        if (block.Length == count) _free.RemoveAt(best);
        else _free[best] = (block.Start + count, block.Length - count);

        Used += count;
        int end = start + count;
        if (end > HighWater) HighWater = end;
        return true;
    }

    public void Free(int start, int count)
    {
        if (count <= 0) return;
        int insertAt = 0;
        while (insertAt < _free.Count && _free[insertAt].Start < start) insertAt++;
        _free.Insert(insertAt, (start, count));

        if (insertAt + 1 < _free.Count && _free[insertAt].Start + _free[insertAt].Length == _free[insertAt + 1].Start)
        {
            _free[insertAt] = (_free[insertAt].Start, _free[insertAt].Length + _free[insertAt + 1].Length);
            _free.RemoveAt(insertAt + 1);
        }
        if (insertAt > 0 && _free[insertAt - 1].Start + _free[insertAt - 1].Length == _free[insertAt].Start)
        {
            _free[insertAt - 1] = (_free[insertAt - 1].Start, _free[insertAt - 1].Length + _free[insertAt].Length);
            _free.RemoveAt(insertAt);
        }

        Used = Math.Max(0, Used - count);
        RecomputeHighWater();
    }

    private void RecomputeHighWater()
    {
        if (_free.Count > 0)
        {
            var last = _free[^1];
            if (last.Start + last.Length == Capacity)
            {
                HighWater = last.Start;
                return;
            }
        }
        HighWater = Capacity;
    }
}
