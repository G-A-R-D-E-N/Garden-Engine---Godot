using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Materials;

public static class PaletteAtlasPacker
{
    private const int Cap = 4096;
    public const int Pad = 4;
    private const double CellShiftU = 0.0123, CellShiftV = 0.0371;

    public static (int[] ChartOf, double[] Box, int Count) Charts(int[] tris, double[] x, double[] y, double cell,
        int grid, double limit) => new ChartBuilder(tris, x, y, cell, grid, limit).Build();

    public static (int[] X, int[] Y, int W, int H)? Pack(int[] order, double[] bw, double[] bh, double s)
    {
        int widest = 0;
        foreach (var c in order) widest = Math.Max(widest, Box(bw[c], s));
        (int[] X, int[] Y, int W, int H)? best = null;
        for (int limit = Cap; limit >= widest; limit /= 2)
        {
            var candidate = PackWithLimit(order, bw, bh, s, limit);
            if (candidate.H <= Cap && (best == null || (long)candidate.W * candidate.H < (long)best.Value.W * best.Value.H))
                best = candidate;
        }
        return best;
    }

    private static (int[] X, int[] Y, int W, int H) PackWithLimit(int[] order, double[] bw, double[] bh, double s, int limit)
    {
        var px = new int[order.Length];
        var py = new int[order.Length];
        int x = 0, y = 0, shelf = 0, used = 0;
        foreach (var c in order)
        {
            int cw = Box(bw[c], s), ch = Box(bh[c], s);
            if (x + cw > limit)
            {
                y += shelf;
                x = 0;
                shelf = 0;
            }
            px[c] = x + Pad;
            py[c] = y + Pad;
            x += cw;
            shelf = Math.Max(shelf, ch);
            used = Math.Max(used, x);
        }
        int w = (int)BitOperations.RoundUpToPowerOf2((uint)used);
        int h = (int)BitOperations.RoundUpToPowerOf2((uint)(y + shelf));
        return (px, py, w, h);
    }

    private static int Box(double size, double s) => (int)Math.Ceiling(size * s) + 2 * Pad;

    private sealed class ChartBuilder
    {
        private readonly int[] _tris;
        private readonly double[] _x;
        private readonly double[] _y;
        private readonly int _grid;
        private readonly double _limit;
        private readonly int[] _first;
        private readonly int[] _around;
        private readonly double[] _cu;
        private readonly double[] _cv;
        private readonly int[] _stamp;
        private readonly int[] _chartOf;
        private readonly int[] _queued;
        private readonly int[] _queue;
        private readonly double[] _box;
        private int _tail;

        public ChartBuilder(int[] tris, double[] x, double[] y, double cell, int grid, double limit)
        {
            _tris = tris;
            _x = x;
            _y = y;
            _grid = grid;
            _limit = limit;
            int triCount = tris.Length / 3;
            (_first, _around) = BuildAdjacency(tris, x.Length);
            (_cu, _cv) = ScaleCellCoords(x, y, cell, grid);
            _stamp = new int[grid * grid];
            Array.Fill(_stamp, -1);
            _chartOf = new int[triCount];
            Array.Fill(_chartOf, -1);
            _queued = new int[triCount];
            Array.Fill(_queued, -1);
            _queue = new int[triCount];
            _box = new double[triCount * 4];
        }

        public (int[] ChartOf, double[] Box, int Count) Build()
        {
            int count = 0;
            for (int seed = 0; seed < _chartOf.Length; seed++)
            {
                if (_chartOf[seed] >= 0) continue;
                int c = count++;
                _box[c * 4] = _box[c * 4 + 1] = double.PositiveInfinity;
                _box[c * 4 + 2] = _box[c * 4 + 3] = double.NegativeInfinity;
                _tail = 0;
                _queue[_tail++] = seed;
                _queued[seed] = c;
                for (int head = 0; head < _tail; head++)
                {
                    int t = _queue[head];
                    if (!TryPlaceTri(t, c, t == seed)) continue;
                    _chartOf[t] = c;
                    EnqueueNeighbors(t, c);
                }
            }
            return (_chartOf, _box, count);
        }

        private void EnqueueNeighbors(int t, int c)
        {
            for (int k = t * 3; k < t * 3 + 3; k++)
                for (int j = _first[_tris[k]]; j < _first[_tris[k] + 1]; j++)
                {
                    int n = _around[j];
                    if (_chartOf[n] >= 0 || _queued[n] == c) continue;
                    _queued[n] = c;
                    _queue[_tail++] = n;
                }
        }

        private bool TryPlaceTri(int t, int c, bool starts)
        {
            int a = _tris[t * 3], b = _tris[t * 3 + 1], d = _tris[t * 3 + 2];
            double tx0 = PaletteRaster.Min3(_x[a], _x[b], _x[d]), tx1 = PaletteRaster.Max3(_x[a], _x[b], _x[d]);
            double ty0 = PaletteRaster.Min3(_y[a], _y[b], _y[d]), ty1 = PaletteRaster.Max3(_y[a], _y[b], _y[d]);
            double nx0 = Math.Min(_box[c * 4], tx0), ny0 = Math.Min(_box[c * 4 + 1], ty0);
            double nx1 = Math.Max(_box[c * 4 + 2], tx1), ny1 = Math.Max(_box[c * 4 + 3], ty1);
            if (!starts && (nx1 - nx0 > _limit || ny1 - ny0 > _limit)) return false;
            if (tx1 - tx0 <= _limit && ty1 - ty0 <= _limit)
            {
                var cells = new PaletteRaster.UvTri(_cu[a], _cv[a], 0, _cu[b], _cv[b], 0, _cu[d], _cv[d], 0);
                int shared = 0;
                if (!starts && PaletteRaster.Raster((i, _) => _stamp[i] != c || ++shared <= 1, _grid, _grid, cells) < 0)
                    return false;
                PaletteRaster.Raster((i, _) =>
                {
                    _stamp[i] = c;
                    return true;
                }, _grid, _grid, cells);
            }
            (_box[c * 4], _box[c * 4 + 1], _box[c * 4 + 2], _box[c * 4 + 3]) = (nx0, ny0, nx1, ny1);
            return true;
        }

        private static (int[] First, int[] Around) BuildAdjacency(int[] tris, int vertexCount)
        {
            var first = new int[vertexCount + 1];
            foreach (var v in tris) first[v + 1]++;
            for (int v = 0; v < vertexCount; v++) first[v + 1] += first[v];
            var next = (int[])first.Clone();
            var around = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) around[next[tris[i]]++] = i / 3;
            return (first, around);
        }

        private static (double[] Cu, double[] Cv) ScaleCellCoords(double[] x, double[] y, double cell, int grid)
        {
            var cu = new double[x.Length];
            var cv = new double[x.Length];
            for (int v = 0; v < x.Length; v++)
            {
                cu[v] = (x[v] * cell + CellShiftU) / grid;
                cv[v] = (y[v] * cell + CellShiftV) / grid;
            }
            return (cu, cv);
        }
    }
}
