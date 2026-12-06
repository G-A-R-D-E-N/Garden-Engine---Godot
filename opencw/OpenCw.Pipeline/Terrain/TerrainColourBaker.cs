using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Terrain.Horizon;

namespace OpenCommonwealth.Services.Terrain;

public static class TerrainColourBaker
{
    private const int Q = TerrainLodConstants.PatchQuads;
    private const int V = TerrainLodConstants.PatchVerts;
    private const int C = 4;
    private const int ColumnChunk = 1024;
    private const int NodeChunk = 32;
    public const int PageBytes = V * V * 4;
    public const float OutsideLinear = 0.18f;

    public static IReadOnlyDictionary<TerrainNodeId, byte[]> Bake(WorldColourfield colours, TerrainQuadtree tree,
                                                                  Action<TerrainNodeId, byte[]>? pageSink = null,
                                                                  HorizonRing? ring = null, bool surface = false)
    {
        var pages = new Dictionary<TerrainNodeId, byte[]>();
        pageSink ??= (id, page) => pages[id] = (byte[])page.Clone();
        if (ring != null)
        {
            BakeWithRing(colours, tree, ring, pageSink, surface);
            return pages;
        }

        int root = tree.RootLevel;
        int spanX = TerrainQuadtree.NodesAcross(tree.WidthCells, root) << root;
        int spanY = TerrainQuadtree.NodesAcross(tree.HeightCells, root) << root;
        var levels = new LevelGrid[root + 1];
        for (int k = 0; k <= root; k++)
        {
            var pager = new NodeRowPager(k, TerrainQuadtree.NodesAcross(tree.WidthCells, k),
                                         TerrainQuadtree.NodesAcross(tree.HeightCells, k), pageSink);
            levels[k] = k == 0
                ? new LevelGrid(colours, (long)tree.OriginCellX * Q, (long)tree.OriginCellY * Q, spanX * Q + 1, spanY * Q + 1, pager, surface)
                : new LevelGrid(levels[k - 1], (spanX * Q >> k) + 1, (spanY * Q >> k) + 1, pager, surface);
        }

        levels[root].Row(levels[root].Height - 1);
        return pages;
    }

    private static void BakeWithRing(WorldColourfield colours, TerrainQuadtree tree, HorizonRing ring,
                                     Action<TerrainNodeId, byte[]> pageSink, bool surface)
    {
        const int rl = HorizonRing.Level;
        var (bx, by, bx1, by1) = tree.CellBox;
        int bw = bx1 - bx + 1, bh = by1 - by + 1;

        LevelGrid? box = null;
        for (int k = 0; k <= rl; k++)
        {
            var pager = new NodeRowPager(k, TerrainQuadtree.NodesAcross(bw, k), TerrainQuadtree.NodesAcross(bh, k), pageSink,
                                         bx >> k, by >> k, k < rl ? null : _ => false);
            box = k == 0
                ? new LevelGrid(colours, (long)(tree.OriginCellX + bx) * Q, (long)(tree.OriginCellY + by) * Q, bw * Q + 1, bh * Q + 1, pager, surface)
                : new LevelGrid(box!, (bw * Q >> k) + 1, (bh * Q >> k) + 1, pager, surface);
        }

        int root = tree.RootLevel;
        int spanX = TerrainQuadtree.NodesAcross(tree.WidthCells, root) << root;
        int spanY = TerrainQuadtree.NodesAcross(tree.HeightCells, root) << root;
        const int step = 1 << rl;
        int w4 = (spanX * Q >> rl) + 1, h4 = (spanY * Q >> rl) + 1;
        long i0 = (long)tree.OriginCellX * Q, j0 = (long)tree.OriginCellY * Q;
        var rows = new float[h4][];
        Parallel.For(0, h4, r =>
        {
            var row = new float[w4 * C];
            Span<float> rgba = stackalloc float[C];
            for (int c = 0; c < w4; c++)
            {
                long i = i0 + (long)c * step, j = j0 + (long)r * step;
                if (surface)
                {
                    rgba[0] = TerrainFarSurface.Default.Roughness;
                    rgba[TerrainFarSurface.F0Channel] = TerrainFarSurface.Default.F0;
                    rgba[2] = TerrainFarSurface.Default.Ao;
                    rgba[3] = TerrainFarSurface.Default.DiffuseRoughness;
                }
                else if (ring.Covers(i, j)) ring.SampleColour(i, j, rgba);
                else { rgba[0] = rgba[1] = rgba[2] = OutsideLinear; rgba[3] = 0f; }
                rgba.CopyTo(row.AsSpan(c * C, C));
            }
            rows[r] = row;
        });

        int bc0 = bx * Q / step, br0 = by * Q / step;
        for (int r = 0; r < box!.Height; r++)
            Array.Copy(box.Row(r), 0, rows[br0 + r], bc0 * C, box.Width * C);

        bool Exists(TerrainNodeId id) => tree.Records.ContainsKey(id);
        var level = new LevelGrid(rows, w4, new NodeRowPager(rl, spanX >> rl, spanY >> rl, pageSink, 0, 0, Exists), surface);
        for (int k = rl + 1; k <= root; k++)
            level = new LevelGrid(level, (spanX * Q >> k) + 1, (spanY * Q >> k) + 1,
                                  new NodeRowPager(k, spanX >> k, spanY >> k, pageSink, 0, 0, Exists), surface);
        level.Row(level.Height - 1);
    }

    private static void ForChunks(int count, int chunk, Action<int, int> body)
    {
        int chunks = (count + chunk - 1) / chunk;
        if (chunks <= 1) body(0, count);
        else Parallel.For(0, chunks, k => body(k * chunk, Math.Min(count, (k + 1) * chunk)));
    }

    private sealed class LevelGrid
    {
        private const int Keep = 4;

        public int Width { get; }
        public int Height { get; }

        private readonly WorldColourfield? _field;
        private readonly long _i0, _j0;
        private readonly byte[] _rgb = Array.Empty<byte>();
        private readonly byte[] _angles = Array.Empty<byte>();
        private readonly byte[] _srgb;
        private readonly LevelGrid? _finer;
        private readonly float[][]? _fixed;
        private readonly float[] _column = Array.Empty<float>();
        private readonly NodeRowPager _pager;
        private readonly bool _surface;
        private readonly float[][] _rows = new float[Keep][];
        private int _last = -1;

        public LevelGrid(WorldColourfield field, long i0, long j0, int width, int height, NodeRowPager pager, bool surface)
            : this(width, height, pager, surface)
        {
            _field = field;
            _i0 = i0;
            _j0 = j0;
            _rgb = new byte[width * 3];
            _angles = new byte[width];
        }

        public LevelGrid(LevelGrid finer, int width, int height, NodeRowPager pager, bool surface) : this(width, height, pager, surface)
        {
            _finer = finer;
            _column = new float[finer.Width * C];
        }

        public LevelGrid(float[][] rows, int width, NodeRowPager pager, bool surface) : this(width, rows.Length, pager, surface) => _fixed = rows;

        private LevelGrid(int width, int height, NodeRowPager pager, bool surface)
        {
            Width = width;
            Height = height;
            _pager = pager;
            _surface = surface;
            _srgb = new byte[width * C];
            for (int n = 0; n < Keep; n++) _rows[n] = new float[width * C];
        }

        public float[] Row(int r)
        {
            if (r < 0 || r >= Height || (_fixed == null && r <= _last - Keep)) throw new ArgumentOutOfRangeException(nameof(r));
            while (_last < r)
            {
                _last++;
                var row = _fixed?[_last] ?? _rows[_last % Keep];
                if (_fixed != null) Encode(row);
                else if (_finer == null) Sample(_last, row);
                else Filter(_last, row);
                _pager.Add(_last, _srgb);
            }
            return _fixed?[r] ?? _rows[r % Keep];
        }

        private void Sample(int r, float[] row)
        {
            ForChunks(Width, ColumnChunk, (c0, c1) =>
            {
                if (_surface)
                {
                    _field!.SampleSurfaceRow(_i0 + c0, _j0 + r, _srgb.AsSpan(c0 * C, (c1 - c0) * C));
                    for (int n = c0 * C; n < c1 * C; n++) row[n] = TerrainFarSurface.Unpack(n % C, _srgb[n]);
                    return;
                }
                _field!.SampleRow(_i0 + c0, _j0 + r, _rgb.AsSpan(c0 * 3, (c1 - c0) * 3));
                _field.SampleAngleRow(_i0 + c0, _j0 + r, _angles.AsSpan(c0, c1 - c0));
                for (int c = c0; c < c1; c++)
                {
                    for (int ch = 0; ch < 3; ch++)
                    {
                        _srgb[c * C + ch] = _rgb[c * 3 + ch];
                        row[c * C + ch] = Srgb.ByteToLinear(_rgb[c * 3 + ch]);
                    }
                    _srgb[c * C + 3] = _angles[c];
                    row[c * C + 3] = TerrainSurfaceClass.DecodeAngle(_angles[c]);
                }
            });
        }

        private void Encode(float[] row) => ForChunks(Width, ColumnChunk, (c0, c1) =>
        {
            for (int n = c0 * C; n < c1 * C; n++) _srgb[n] = Pack(n % C, row[n]);
        });

        private byte Pack(int channel, float value) =>
            _surface ? TerrainFarSurface.Pack(channel, value)
            : channel < 3 ? Srgb.LinearToByte(value)
            : TerrainSurfaceClass.EncodeAngle(value);

        private void Filter(int r, float[] row)
        {
            var finer = _finer!;
            int f = 2 * r;
            bool hasSouth = f - 1 >= 0, hasNorth = f + 1 < finer.Height;
            float[]? north = hasNorth ? finer.Row(f + 1) : null;
            float[] mid = finer.Row(f);
            float[]? south = hasSouth ? finer.Row(f - 1) : null;
            float rowWeight = 2f + (hasSouth ? 1f : 0f) + (hasNorth ? 1f : 0f);

            ForChunks(finer.Width, ColumnChunk, (c0, c1) =>
            {
                for (int n = c0 * C; n < c1 * C; n++)
                    _column[n] = 2f * mid[n] + (south != null ? south[n] : 0f) + (north != null ? north[n] : 0f);
            });

            int fineCols = finer.Width;
            ForChunks(Width, ColumnChunk, (c0, c1) =>
            {
                for (int c = c0; c < c1; c++)
                {
                    int fc = 2 * c;
                    bool west = fc - 1 >= 0, east = fc + 1 < fineCols;
                    float inv = 1f / (rowWeight * (2f + (west ? 1f : 0f) + (east ? 1f : 0f)));
                    for (int ch = 0; ch < C; ch++)
                    {
                        float sum = 2f * _column[fc * C + ch];
                        if (west) sum += _column[(fc - 1) * C + ch];
                        if (east) sum += _column[(fc + 1) * C + ch];
                        float linear = sum * inv;
                        row[c * C + ch] = linear;
                        _srgb[c * C + ch] = Pack(ch, linear);
                    }
                }
            });
        }
    }

    private sealed class NodeRowPager
    {
        private readonly int _level, _across, _down, _offsetX, _offsetY;
        private readonly Action<TerrainNodeId, byte[]> _sink;
        private readonly Func<TerrainNodeId, bool>? _keep;
        private readonly byte[][] _pages;

        public NodeRowPager(int level, int across, int down, Action<TerrainNodeId, byte[]> sink, int offsetX = 0, int offsetY = 0,
                            Func<TerrainNodeId, bool>? keep = null)
        {
            _level = level;
            _across = across;
            _down = down;
            _sink = sink;
            _offsetX = offsetX;
            _offsetY = offsetY;
            _keep = keep;
            _pages = new byte[across][];
            for (int x = 0; x < across; x++) _pages[x] = new byte[PageBytes];
        }

        public void Add(int gridRow, byte[] srgb)
        {
            int y = gridRow / Q, r = gridRow % Q;
            if (r == 0 && y > 0 && y - 1 < _down)
            {
                Put(Q, srgb);
                for (int x = 0; x < _across; x++)
                {
                    var id = new TerrainNodeId(_level, x + _offsetX, y - 1 + _offsetY);
                    if (_keep == null || _keep(id)) _sink(id, _pages[x]);
                }
            }
            if (y < _down) Put(r, srgb);
        }

        private void Put(int row, byte[] srgb) => ForChunks(_across, NodeChunk, (x0, x1) =>
        {
            for (int x = x0; x < x1; x++)
            {
                var page = _pages[x];
                srgb.AsSpan(x * Q * 4, V * 4).CopyTo(page.AsSpan(row * V * 4, V * 4));
            }
        });
    }
}
