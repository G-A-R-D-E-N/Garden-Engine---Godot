using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Terrain;

public sealed class WorldHeightfield
{
    private const int Q = TerrainLodConstants.PatchQuads;
    private const int V = TerrainLodConstants.PatchVerts;

    private readonly Dictionary<(int X, int Y), float[]> _cells = new();

    public float DefaultHeight { get; }

    public WorldHeightfield(float defaultHeight) { DefaultHeight = defaultHeight; }

    public int CellCount => _cells.Count;
    public IEnumerable<(int X, int Y)> CellCoords => _cells.Keys;
    public HashSet<(int X, int Y)> Unread { get; } = new();

    public void SetCell(int gx, int gy, float[] heights)
    {
        if (heights.Length != V * V)
            throw new ArgumentException($"expected {V * V} heights, got {heights.Length}", nameof(heights));
        _cells[(gx, gy)] = (float[])heights.Clone();
    }

    public void RemoveCell(int gx, int gy) => _cells.Remove((gx, gy));

    public bool HasCell(int gx, int gy) => _cells.ContainsKey((gx, gy));

    public bool TryGetCell(int gx, int gy, out float[] heights) => _cells.TryGetValue((gx, gy), out heights!);

    public (int MinX, int MinY, int MaxX, int MaxY) CellBounds()
    {
        if (_cells.Count == 0) throw new InvalidOperationException("heightfield has no cells");
        var k = _cells.Keys;
        return (k.Min(c => c.X), k.Min(c => c.Y), k.Max(c => c.X), k.Max(c => c.Y));
    }

    public float Sample(long i, long j) => TrySample(i, j, out float h) ? h : DefaultHeight;

    public bool TrySample(long i, long j, out float height)
    {
        int gx = (int)TerrainLodConstants.FloorDiv(i, Q), gy = (int)TerrainLodConstants.FloorDiv(j, Q);
        int x = (int)(i - (long)gx * Q), y = (int)(j - (long)gy * Q);

        height = 0;
        if (_cells.TryGetValue((gx, gy), out var h)) { height = h[y * V + x]; return true; }
        if (x == 0 && _cells.TryGetValue((gx - 1, gy), out h)) { height = h[y * V + Q]; return true; }
        if (y == 0 && _cells.TryGetValue((gx, gy - 1), out h)) { height = h[Q * V + x]; return true; }
        if (x == 0 && y == 0 && _cells.TryGetValue((gx - 1, gy - 1), out h)) { height = h[Q * V + Q]; return true; }
        return false;
    }

    public double TriangleHeight(double x, double y)
    {
        double si = x / TerrainLodConstants.SampleSpacingFo4, sj = y / TerrainLodConstants.SampleSpacingFo4;
        long c = (long)Math.Floor(si), r = (long)Math.Floor(sj);
        double tu = si - c, tv = sj - r;
        double h10 = Sample(c + 1, r), h01 = Sample(c, r + 1);
        if (tu + tv <= 1)
        {
            double h00 = Sample(c, r);
            return h00 + tu * (h10 - h00) + tv * (h01 - h00);
        }
        double h11 = Sample(c + 1, r + 1);
        return h11 + (1 - tu) * (h01 - h11) + (1 - tv) * (h10 - h11);
    }

    public enum BorderEdge { East, North, NorthEastCorner }

    public readonly record struct BorderMismatch(
        int CellX, int CellY, BorderEdge Edge, int Index, float Height, float NeighbourHeight)
    {
        public float Difference => Math.Abs(Height - NeighbourHeight);
    }

    public List<BorderMismatch> FindBorderMismatches(float tolerance = 0f)
    {
        var result = new List<BorderMismatch>();
        foreach (var ((gx, gy), h) in _cells)
        {
            if (_cells.TryGetValue((gx + 1, gy), out var e))
                for (int y = 0; y < V; y++)
                    Check(gx, gy, BorderEdge.East, y, h[y * V + Q], e[y * V]);
            if (_cells.TryGetValue((gx, gy + 1), out var n))
                for (int x = 0; x < V; x++)
                    Check(gx, gy, BorderEdge.North, x, h[Q * V + x], n[x]);
            if (_cells.TryGetValue((gx + 1, gy + 1), out var ne))
                Check(gx, gy, BorderEdge.NorthEastCorner, 0, h[Q * V + Q], ne[0]);
        }
        return result;

        void Check(int gx, int gy, BorderEdge edge, int index, float a, float b)
        {
            if (Math.Abs(a - b) > tolerance) result.Add(new BorderMismatch(gx, gy, edge, index, a, b));
        }
    }
}
