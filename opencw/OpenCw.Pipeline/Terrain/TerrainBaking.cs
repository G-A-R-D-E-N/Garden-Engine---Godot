using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Terrain.Horizon;

namespace OpenCommonwealth.Services.Terrain;

public sealed record TerrainBakeResult(TerrainQuadtree Tree, IReadOnlyDictionary<TerrainNodeId, TerrainPage> Pages);

public static class TerrainPageBaker
{
    private const int Q = TerrainLodConstants.PatchQuads;
    private const int PV = TerrainLodConstants.PageVerts;
    private const int A = TerrainLodConstants.Apron;
    private const int MaxRootLevel = 7;
    private const int RingLevel = HorizonRing.Level;
    private const int MaxRingRootLevel = 11;
    private const int RingAlign = 1 << MaxRootLevel;

    public readonly record struct RingLayout(int OriginCellX, int OriginCellY, int WidthCells, int HeightCells, int RootLevel,
                                             int BoxX, int BoxY, int BoxWidth, int BoxHeight,
                                             int RingX, int RingY, int RingWidth, int RingHeight)
    {
        public bool InBox(TerrainNodeId id) =>
            id.MinCellX >= BoxX && id.MinCellY >= BoxY && id.MinCellX + id.SizeCells <= BoxX + BoxWidth
            && id.MinCellY + id.SizeCells <= BoxY + BoxHeight;

        public bool Exists(TerrainNodeId id) =>
            id.Level < RingLevel ? InBox(id)
                : Touches(id, BoxX, BoxY, BoxWidth, BoxHeight) || Touches(id, RingX, RingY, RingWidth, RingHeight);

        private static bool Touches(TerrainNodeId id, int x, int y, int w, int h) =>
            id.MinCellX < x + w && id.MinCellX + id.SizeCells > x && id.MinCellY < y + h && id.MinCellY + id.SizeCells > y;
    }

    public static TerrainBakeResult Bake(WorldHeightfield world, Action<TerrainPage>? pageSink = null, HorizonRing? ring = null,
                                         Func<long, long, float>? heights = null)
    {
        if (ring != null) return BakeWithRing(world, ring, heights, pageSink);
        var (minX, minY, maxX, maxY) = world.CellBounds();
        int width = maxX - minX + 1, height = maxY - minY + 1;
        int rootLevel = 0;
        while (rootLevel < MaxRootLevel && (1 << rootLevel) < Math.Max(width, height)) rootLevel++;

        int pad = A << rootLevel;
        long originI = (long)minX * Q, originJ = (long)minY * Q;
        int spanI = TerrainQuadtree.NodesAcross(width, rootLevel) * (1 << rootLevel) * Q;
        int spanJ = TerrainQuadtree.NodesAcross(height, rootLevel) * (1 << rootLevel) * Q;
        var dense = new DenseSamples(world.Sample, originI - pad, originJ - pad, spanI + 1 + 2 * pad, spanJ + 1 + 2 * pad);

        var pages = new Dictionary<TerrainNodeId, TerrainPage>();
        var records = new Dictionary<TerrainNodeId, TerrainNodeRecord>();

        for (int level = 0; level <= rootLevel; level++)
        {
            int across = TerrainQuadtree.NodesAcross(width, level), down = TerrainQuadtree.NodesAcross(height, level);
            var ids = new TerrainNodeId[across * down];
            for (int y = 0; y < down; y++)
                for (int x = 0; x < across; x++)
                    ids[y * across + x] = new TerrainNodeId(level, x, y);
            AddLevel(ids, dense, null, null, originI, originJ, minX, minY, records, pages, pageSink);
        }

        return new TerrainBakeResult(new TerrainQuadtree(minX, minY, width, height, rootLevel, records), pages);
    }

    public static RingLayout Layout(WorldHeightfield world, HorizonRing ring)
    {
        var (minX, minY, maxX, maxY) = world.CellBounds();
        int ox = minX - RingAlign * CeilDiv(Math.Max(0, minX - ring.MinCellX), RingAlign);
        int oy = minY - RingAlign * CeilDiv(Math.Max(0, minY - ring.MinCellY), RingAlign);
        int ex = Math.Max(maxX, ring.MinCellX + ring.WidthCells - 1), ey = Math.Max(maxY, ring.MinCellY + ring.HeightCells - 1);
        int width = ex - ox + 1, height = ey - oy + 1;
        int root = RingLevel;
        while (root < MaxRingRootLevel && (1 << root) < Math.Max(width, height)) root++;
        if ((1 << root) < Math.Max(width, height))
            throw new ArgumentException($"the ring needs {Math.Max(width, height)} cells across; a tree holds at most {1 << root}");
        var layout = new RingLayout(ox, oy, width, height, root, minX - ox, minY - oy, maxX - minX + 1, maxY - minY + 1,
                                    ring.MinCellX - ox, ring.MinCellY - oy, ring.WidthCells, ring.HeightCells);
        const int n = 1 << RingLevel;
        if (layout.BoxX % n != 0 || layout.BoxY % n != 0 || layout.BoxWidth % n != 0 || layout.BoxHeight % n != 0)
            throw new ArgumentException($"the LAND box must sit on {n}-cell boundaries for a ring");
        if (layout.RingX % n != 0 || layout.RingY % n != 0 || layout.RingWidth % n != 0 || layout.RingHeight % n != 0)
            throw new ArgumentException($"the ring must sit on {n}-cell boundaries");
        return layout;
    }

    public static Func<long, long, float> RingHeights(WorldHeightfield world, HorizonRing ring) =>
        (i, j) => world.TrySample(i, j, out float h) ? h : ring.Covers(i, j) ? ring.Sample(i, j) : world.DefaultHeight;

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private static TerrainBakeResult BakeWithRing(WorldHeightfield world, HorizonRing ring, Func<long, long, float>? heights,
                                                  Action<TerrainPage>? pageSink)
    {
        var lay = Layout(world, ring);
        var height = heights ?? RingHeights(world, ring);
        long originI = (long)lay.OriginCellX * Q, originJ = (long)lay.OriginCellY * Q;

        int pad = A << MaxRootLevel;
        long bi = originI + (long)lay.BoxX * Q, bj = originJ + (long)lay.BoxY * Q;
        var dense = new DenseSamples(height, bi - pad, bj - pad, lay.BoxWidth * Q + 1 + 2 * pad, lay.BoxHeight * Q + 1 + 2 * pad);

        const int step = 1 << RingLevel;
        int lpad = (A << lay.RootLevel) / step;
        int lw = (1 << lay.RootLevel) * Q / step + 1 + 2 * lpad;
        var lattice = new DenseSamples(height, originI - (long)lpad * step, originJ - (long)lpad * step, lw, lw, RingLevel);

        var pages = new Dictionary<TerrainNodeId, TerrainPage>();
        var records = new Dictionary<TerrainNodeId, TerrainNodeRecord>();
        for (int level = 0; level <= lay.RootLevel; level++)
        {
            int across = TerrainQuadtree.NodesAcross(lay.WidthCells, level), down = TerrainQuadtree.NodesAcross(lay.HeightCells, level);
            var ids = new List<TerrainNodeId>();
            for (int y = 0; y < down; y++)
                for (int x = 0; x < across; x++)
                {
                    var id = new TerrainNodeId(level, x, y);
                    if (lay.Exists(id)) ids.Add(id);
                }
            AddLevel(ids, dense, lattice, lay, originI, originJ, lay.OriginCellX, lay.OriginCellY, records, pages, pageSink);
        }

        var tree = new TerrainQuadtree(lay.OriginCellX, lay.OriginCellY, lay.WidthCells, lay.HeightCells, lay.RootLevel, records,
                                       sparse: true);
        return new TerrainBakeResult(tree, pages);
    }

    private static void AddLevel(IReadOnlyList<TerrainNodeId> ids, DenseSamples dense, DenseSamples? lattice, RingLayout? layout,
                                 long originI, long originJ, int originCellX, int originCellY, Dictionary<TerrainNodeId, TerrainNodeRecord> records,
                                 Dictionary<TerrainNodeId, TerrainPage> pages, Action<TerrainPage>? pageSink)
    {
        var built = new (TerrainPage Page, float Min, float Max, float Error)[ids.Count];
        Parallel.For(0, ids.Count, n =>
        {
            var id = ids[n];
            var samples = layout is { } ringLayout && !(id.Level <= MaxRootLevel && ringLayout.InBox(id)) ? lattice! : dense;
            built[n] = BuildNode(id, samples, originI, originJ);
        });
        for (int n = 0; n < ids.Count; n++)
        {
            var id = ids[n];
            var (page, min, max, error) = built[n];
            var childHashes = new string[4];
            if (id.Level > 0)
            {
                for (int q = 0; q < 4; q++)
                {
                    if (!records.TryGetValue(id.Child(q), out var c)) { childHashes[q] = ""; continue; }
                    min = Math.Min(min, c.MinHeight);
                    max = Math.Max(max, c.MaxHeight);
                    error = Math.Max(error, c.GeometricError);
                    childHashes[q] = c.ContentHash;
                }
            }
            records[id] = new TerrainNodeRecord(id, min, max, error,
                Hash(id, originCellX, originCellY, page.Heights, childHashes));
            if (pageSink != null) pageSink(page);
            else pages[id] = page;
        }
    }

    private static (TerrainPage, float, float, float) BuildNode(TerrainNodeId id, DenseSamples dense,
                                                                long originI, long originJ)
    {
        int s = id.SampleStride;
        long i0 = originI + (long)id.MinCellX * Q, j0 = originJ + (long)id.MinCellY * Q;

        var heights = new float[PV * PV];
        float min = float.MaxValue, max = float.MinValue;
        for (int row = -A; row <= Q + A; row++)
        {
            for (int col = -A; col <= Q + A; col++)
            {
                float h = dense.Get(i0 + (long)col * s, j0 + (long)row * s);
                heights[(row + A) * PV + col + A] = h;
                if (col >= 0 && col <= Q && row >= 0 && row <= Q)
                {
                    min = Math.Min(min, h);
                    max = Math.Max(max, h);
                }
            }
        }
        var page = new TerrainPage(id, heights);

        float error = 0f;
        if (s > dense.Step)
        {
            double inv = 1.0 / s;
            for (int dj = 0; dj <= Q * s; dj += dense.Step)
            {
                for (int di = 0; di <= Q * s; di += dense.Step)
                {
                    float fine = dense.Get(i0 + di, j0 + dj);
                    float surface = page.SampleBilinear(di * inv, dj * inv);
                    error = Math.Max(error, Math.Abs(fine - surface));
                }
            }
        }
        return (page, min, max, error);
    }

    private static string Hash(TerrainNodeId id, int originCellX, int originCellY, float[] heights, string[] childHashes)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<int> header = stackalloc int[] {
            TerrainLodConstants.AlgorithmVersion, id.Level, originCellX + id.MinCellX, originCellY + id.MinCellY };
        h.AppendData(MemoryMarshal.AsBytes(header));
        h.AppendData(MemoryMarshal.AsBytes(heights.AsSpan()));
        foreach (var c in childHashes)
        {
            h.AppendData(Encoding.ASCII.GetBytes(c ?? ""));
            h.AppendData(new byte[] { 0 });
        }
        return Sha256Hex.Hex(h.GetHashAndReset(), 8);
    }

    private sealed class DenseSamples
    {
        private readonly long _i0, _j0;
        private readonly int _w, _shift;
        private readonly float[] _data;

        public DenseSamples(Func<long, long, float> height, long i0, long j0, int w, int h, int shift = 0)
        {
            _i0 = i0; _j0 = j0; _w = w; _shift = shift;
            _data = new float[(long)w * h];
            Parallel.For(0, h, row =>
            {
                for (int col = 0; col < w; col++)
                    _data[(long)row * w + col] = height(i0 + ((long)col << shift), j0 + ((long)row << shift));
            });
        }

        public int Step => 1 << _shift;

        public float Get(long i, long j) => _data[((j - _j0) >> _shift) * _w + ((i - _i0) >> _shift)];
    }
}
