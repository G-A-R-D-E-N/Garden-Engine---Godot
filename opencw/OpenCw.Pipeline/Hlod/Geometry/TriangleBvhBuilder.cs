using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Hlod;

internal static class TriangleBvhBuilder
{
    internal const int MaxLeafSize = 8;
    internal const int MaxDepth = 60;
    private const int ParallelBuildThreshold = 1 << 16;
    private const int Bins = BvhBinSet.Bins;
    private const double TraversalCost = 1.0;
    private const double IntersectionCost = 1.0;
    private const int Chunk = 1 << 14;
    private const int BlockShift = 15;

    internal static (BvhNode[] Nodes, double[] Tris, int[] Ids) Build(double[] triangles, bool reorderInPlace)
    {
        if (triangles.Length % 9 != 0) throw new ArgumentException("expected 9 doubles per triangle", nameof(triangles));
        int n = triangles.Length / 9;
        if (n == 0)
            return (Array.Empty<BvhNode>(), Array.Empty<double>(), Array.Empty<int>());

        var state = new BuildState(n);
        Chunks(n, (from, to) =>
        {
            for (int t = from; t < to; t++) state.Prepare(triangles, t);
        });
        state.Build(0, 0, n, 0, new NodeScratch());

        var nodes = state.Flatten();
        var ids = state.Order;
        state = null;
        if (reorderInPlace)
        {
            Permute(triangles, ids);
            return (nodes, triangles, ids);
        }
        var tris = new double[triangles.Length];
        Chunks(n, (from, to) =>
        {
            for (int i = from; i < to; i++) Array.Copy(triangles, (long)ids[i] * 9, tris, (long)i * 9, 9);
        });
        return (nodes, tris, ids);
    }

    private static void Permute(double[] tris, int[] order)
    {
        var done = new bool[order.Length];
        Span<double> held = stackalloc double[9];
        for (int i = 0; i < order.Length; i++)
        {
            if (done[i] || order[i] == i) continue;
            tris.AsSpan(i * 9, 9).CopyTo(held);
            int j = i;
            while (true)
            {
                done[j] = true;
                int k = order[j];
                if (k == i)
                {
                    held.CopyTo(tris.AsSpan(j * 9, 9));
                    break;
                }
                Array.Copy(tris, (long)k * 9, tris, (long)j * 9, 9);
                j = k;
            }
        }
    }

    private static void Chunks(int n, Action<int, int> body) => Chunks(0, n, body);

    private static void Chunks(int start, int count, Action<int, int> body)
    {
        int chunks = (count + Chunk - 1) / Chunk;
        if (chunks <= 1) body(start, start + count);
        else Parallel.For(0, chunks, c => body(start + c * Chunk, start + Math.Min(count, c * Chunk + Chunk)));
    }

    private static float Down(double v)
    {
        float f = (float)v;
        return f > v ? MathF.BitDecrement(f) : f;
    }

    private static float Up(double v)
    {
        float f = (float)v;
        return f < v ? MathF.BitIncrement(f) : f;
    }

    private sealed class NodeScratch
    {
        public readonly BvhBinSet Bounds = new();
        public readonly BvhBinSet Split = new();
        public readonly float[] Lows = new float[3];
        public readonly float[] Scales = new float[3];
        public readonly double[] LeftCost = new double[Bins];
        public readonly float[] Acc = new float[6];
    }

    private sealed class BuildState
    {
        public readonly float[] Boxes;
        public readonly float[] Centres;
        public readonly int[] Order;
        private readonly BvhNode[]?[] _blocks;
        private readonly int _blockLength;
        public int Used = 1;

        public BuildState(int n)
        {
            Boxes = new float[n * 6];
            Centres = new float[n * 3];
            Order = new int[n];
            int capacity = 2 * n - 1;
            _blockLength = Math.Min(capacity, 1 << BlockShift);
            _blocks = new BvhNode[]?[(capacity + (1 << BlockShift) - 1) >> BlockShift];
            Reserve(0);
        }

        private void Reserve(int index)
        {
            int b = index >> BlockShift;
            if (Volatile.Read(ref _blocks[b]) != null) return;
            lock (_blocks)
                if (_blocks[b] == null) Volatile.Write(ref _blocks[b], new BvhNode[_blockLength]);
        }

        private ref BvhNode At(int index) => ref _blocks[index >> BlockShift]![index & ((1 << BlockShift) - 1)];

        public BvhNode[] Flatten()
        {
            var nodes = new BvhNode[Used];
            for (int at = 0, b = 0; at < Used; at += _blockLength, b++)
                Array.Copy(_blocks[b]!, 0, nodes, at, Math.Min(_blockLength, Used - at));
            return nodes;
        }

        public void Prepare(double[] tris, int t)
        {
            Order[t] = t;
            int o = t * 9;
            for (int k = 0; k < 3; k++)
            {
                double a = tris[o + k], b = tris[o + 3 + k], c = tris[o + 6 + k];
                double lo = a < b ? a : b, hi = a < b ? b : a;
                if (c < lo) lo = c;
                if (c > hi) hi = c;
                float fl = Down(lo), fh = Up(hi);
                Boxes[t * 6 + k] = fl;
                Boxes[t * 6 + 3 + k] = fh;
                Centres[t * 3 + k] = 0.5f * fl + 0.5f * fh;
            }
        }

        public void Build(int index, int start, int count, int depth, NodeScratch scratch)
        {
            var bounds = scratch.Bounds;
            bounds.Clear();
            Measure(bounds, start, count, null, null);
            ref BvhNode node = ref At(index);
            node.MinX = bounds.Box[0]; node.MinY = bounds.Box[1]; node.MinZ = bounds.Box[2];
            node.MaxX = bounds.Box[3]; node.MaxY = bounds.Box[4]; node.MaxZ = bounds.Box[5];
            node.First = start;
            node.Count = count;
            if (count <= 1 || depth >= MaxDepth) return;

            var lows = scratch.Lows;
            var scales = scratch.Scales;
            for (int k = 0; k < 3; k++)
            {
                lows[k] = bounds.Centres[k];
                scales[k] = Scale(bounds.Centres[k], bounds.Centres[3 + k]);
            }
            var split = scratch.Split;
            split.Clear();
            Measure(split, start, count, lows, scales);
            var (axis, bin, cost) = FindSplit(split, Area(bounds.Box, 0), count, scales, scratch);
            if (count <= MaxLeafSize && IntersectionCost * count <= cost) return;

            int mid;
            if (axis < 0) mid = start + count / 2;
            else
            {
                float low = lows[axis], scale = scales[axis];
                int i = start, j = start + count - 1;
                while (i <= j)
                {
                    int t = Order[i];
                    if (BinOf(Centres[t * 3 + axis], low, scale) < bin)
                    {
                        i++;
                        continue;
                    }
                    Order[i] = Order[j];
                    Order[j] = t;
                    j--;
                }
                mid = i;
                if (mid == start || mid == start + count) mid = start + count / 2;
            }

            int left = Interlocked.Add(ref Used, 2) - 2;
            Reserve(left);
            Reserve(left + 1);
            node.First = left;
            node.Count = 0;
            int leftCount = mid - start, rightCount = start + count - mid;
            if (count > ParallelBuildThreshold) BuildBoth(left, start, leftCount, mid, rightCount, depth + 1, scratch);
            else
            {
                Build(left, start, leftCount, depth + 1, scratch);
                Build(left + 1, mid, rightCount, depth + 1, scratch);
            }
        }

        private void BuildBoth(int left, int start, int leftCount, int mid, int rightCount, int depth, NodeScratch scratch) =>
            Parallel.Invoke(() => Build(left, start, leftCount, depth, scratch),
                            () => Build(left + 1, mid, rightCount, depth, new NodeScratch()));

        private void Measure(BvhBinSet into, int start, int count, float[]? lows, float[]? scales)
        {
            if (count <= Chunk * 2) Accumulate(into, start, start + count, lows, scales);
            else MeasureInChunks(into, start, count, lows, scales);
        }

        private void MeasureInChunks(BvhBinSet into, int start, int count, float[]? lows, float[]? scales)
        {
            object gate = new();
            Chunks(start, count, (from, to) =>
            {
                var part = new BvhBinSet();
                Accumulate(part, from, to, lows, scales);
                lock (gate) into.Merge(part);
            });
        }

        private void Accumulate(BvhBinSet into, int from, int to, float[]? lows, float[]? scales)
        {
            for (int i = from; i < to; i++)
            {
                int t = Order[i];
                if (lows == null || scales == null)
                {
                    BvhBinSet.Grow(into.Box, 0, Boxes, t * 6);
                    BvhBinSet.GrowPoint(into.Centres, 0, Centres, t * 3);
                    continue;
                }
                for (int k = 0; k < 3; k++)
                {
                    if (scales[k] <= 0) continue;
                    int b = k * Bins + BinOf(Centres[t * 3 + k], lows[k], scales[k]);
                    into.Counts[b]++;
                    BvhBinSet.Grow(into.Bounds, b * 6, Boxes, t * 6);
                }
            }
        }

        private static (int Axis, int Bin, double Cost) FindSplit(BvhBinSet bins, double parentArea, int count, float[] scales,
                                                                  NodeScratch scratch)
        {
            double parent = Math.Max(parentArea, 1e-30);
            var leftCost = scratch.LeftCost;
            var acc = scratch.Acc;
            int bestAxis = -1, bestBin = 0;
            double best = double.MaxValue;
            for (int k = 0; k < 3; k++)
            {
                if (scales[k] <= 0) continue;
                BvhBinSet.Reset(acc, 0);
                int n = 0;
                for (int b = 0; b < Bins - 1; b++)
                {
                    int at = k * Bins + b;
                    n += bins.Counts[at];
                    if (bins.Counts[at] > 0) BvhBinSet.Grow(acc, 0, bins.Bounds, at * 6);
                    leftCost[b] = n == 0 ? 0 : Area(acc, 0) * n;
                }
                BvhBinSet.Reset(acc, 0);
                n = 0;
                for (int b = Bins - 1; b > 0; b--)
                {
                    int at = k * Bins + b;
                    n += bins.Counts[at];
                    if (bins.Counts[at] > 0) BvhBinSet.Grow(acc, 0, bins.Bounds, at * 6);
                    if (n == 0 || n == count) continue;
                    double cost = TraversalCost + IntersectionCost * (leftCost[b - 1] + Area(acc, 0) * n) / parent;
                    if (cost < best)
                    {
                        best = cost;
                        bestAxis = k;
                        bestBin = b;
                    }
                }
            }
            return (bestAxis, bestBin, best);
        }

        private static double Area(float[] b, int at)
        {
            double x = (double)b[at + 3] - b[at], y = (double)b[at + 4] - b[at + 1], z = (double)b[at + 5] - b[at + 2];
            return 2 * (x * y + y * z + z * x);
        }

        private static float Scale(float min, float max) => max > min ? Bins / (max - min) : 0;

        private static int BinOf(float c, float min, float scale)
        {
            int b = (int)((c - min) * scale);
            return b < 0 ? 0 : b >= Bins ? Bins - 1 : b;
        }
    }
}
