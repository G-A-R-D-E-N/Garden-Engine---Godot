using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System;

namespace OpenCommonwealth.Services.Terrain.Horizon;

public sealed record HorizonInput(string DataDir, int MinCellX, int MinCellY, int WidthCells, int HeightCells,
                                  HorizonPlacement Place, HorizonSeam Seam, HorizonHarbour? Harbour)
{
    public static HorizonInput SouthPilot(string dataDir) =>
        new(dataDir, -224, -608, 512, 544, HorizonPlacement.Commonwealth(),
            new HorizonSeam(Land: new CellBox(-1_000_000, -77, 1_000_000, 1_000_000)), new HorizonHarbour());

    public static HorizonInput AllSides(string dataDir) =>
        new(dataDir, -608, -608, 1216, 1216, HorizonPlacement.Commonwealth(), new HorizonSeam(), new HorizonHarbour());

    public HorizonBuild Build(WorldHeightfield world, Action<string> log)
    {
        var sw = Stopwatch.StartNew();
        var (west, south, east, north) = HorizonLattice.Bounds(Place, MinCellX, MinCellY, WidthCells, HeightCells);
        var sources = HorizonSources.Load(DataDir, west, south, east, north);
        if (sources.ElevationTiles == 0 || sources.LandCoverTiles == 0)
            throw new InvalidOperationException($"{DataDir} has {sources.ElevationTiles} elevation and {sources.LandCoverTiles} land-cover " +
                                                $"tiles over {south:F3}..{north:F3} N, {west:F3}..{east:F3} E; the ring needs both");
        var lattice = HorizonLattice.Build(sources, Place, MinCellX, MinCellY, WidthCells, HeightCells);
        var build = HorizonRingBuilder.Build(lattice, Place, world, Seam, harbour: Harbour);
        int sea = Enumerable.Range(0, lattice.PointsX * lattice.PointsY).Count(lattice.IsSea);
        int measured = lattice.SeaFloorMetres.Count(d => !float.IsNaN(d));
        int land = Enumerable.Range(0, lattice.PointsX * lattice.PointsY).Count(k => !lattice.IsSea(k));
        int coloured = Enumerable.Range(0, lattice.PointsX * lattice.PointsY).Count(k => !lattice.IsSea(k) && lattice.AlbedoShare[k] > 0f);
        log($"  terrain LOD: horizon ring x {MinCellX}..{MinCellX + WidthCells - 1}, y {MinCellY}..{MinCellY + HeightCells - 1}: " +
            $"{lattice.PointsX}x{lattice.PointsY} points ({sea} sea, {measured} of them with a measured sea floor, " +
            $"{lattice.MissingPoints + build.MissingPoints} without heights) from {sources.ElevationTiles} elevation, " +
            $"{sources.LandCoverTiles} land-cover, {sources.SeaFloorTiles} sea-floor and {sources.AlbedoTiles} measured-albedo tiles " +
            $"({coloured} of {land} land points take measured colour) in {sw.Elapsed.TotalSeconds:F1} s; " +
            $"FO4's sea floor along its south border averages {build.FloorUnits:F0} units (the target where the border has no cell).");
        return build;
    }
}

public static class HorizonRingBuilder
{
    private const int Q = TerrainLodConstants.PatchQuads;
    private const double SeaFloorSlope = 0.02, MaxSeaDepthMetres = 15, ShallowSeaMetres = 0.5;

    public static readonly IReadOnlyDictionary<int, Vector3> Albedo = new Dictionary<int, Vector3>
    {
        [10] = new(0.035f, 0.07f, 0.025f),
        [20] = new(0.05f, 0.08f, 0.04f),
        [30] = new(0.05f, 0.09f, 0.04f),
        [40] = new(0.04f, 0.08f, 0.03f),
        [50] = new(0.10f, 0.10f, 0.08f),
        [60] = new(0.16f, 0.15f, 0.12f),
        [70] = new(0.80f, 0.80f, 0.80f),
        [80] = new(0.02f, 0.03f, 0.035f),
        [90] = new(0.04f, 0.075f, 0.03f),
        [95] = new(0.035f, 0.07f, 0.025f),
        [100] = new(0.12f, 0.12f, 0.10f),
    };

    public static HorizonBuild Build(HorizonLattice lattice, HorizonPlacement place, WorldHeightfield world,
                                     HorizonSeam? seam = null, HorizonHarbour? harbour = null)
    {
        seam ??= new HorizonSeam();
        int px = lattice.PointsX, py = lattice.PointsY, n = px * py;
        long i0 = (long)lattice.MinCellX * Q, j0 = (long)lattice.MinCellY * Q;
        var (bx0, by0, bx1, by1) = world.CellBounds();
        double cell = TerrainLodConstants.CellSizeFo4, m = HorizonPlacement.MetresPerUnit;
        float water = (float)HorizonPlacement.WaterPlaneUnits;

        var heights = new float[n];
        var colours = new float[n * HorizonRing.Channels];
        var land = new bool[n];
        var fo4 = new float[n];
        int missing = 0;
        Parallel.For(0, py, row =>
        {
            int rowMissing = 0;
            for (int col = 0; col < px; col++)
            {
                int k = row * px + col;
                long i = i0 + (long)col * HorizonRing.Stride, j = j0 + (long)row * HorizonRing.Stride;
                double x = i * TerrainLodConstants.SampleSpacingFo4, y = j * TerrainLodConstants.SampleSpacingFo4;
                bool isSea = lattice.IsSea(k);
                double metres = isSea ? SeaMetres(lattice, k) : lattice.LandMetres[k];
                if (double.IsNaN(metres)) { metres = 0; rowMissing++; }
                var colour = Mix(lattice, k, isSea);

                if (harbour != null)
                {
                    double past = Math.Sqrt(Sq(Math.Max(0, Math.Max(bx0 * cell - x, x - (bx1 + 1) * cell)))
                                            + Sq(Math.Max(0, Math.Max(by0 * cell - y, y - (by1 + 1) * cell)))) * m;
                    double z = HarbourWeight(harbour, Bearing(x - place.AnchorFo4X, y - place.AnchorFo4Y), past);
                    metres += (Math.Min(metres, -harbour.DepthMetres) - metres) * z;
                    colour = Vector3.Lerp(colour, Albedo[80], (float)z);
                }

                heights[k] = (float)HorizonPlacement.Fo4Height(metres);
                int c = k * HorizonRing.Channels;
                colours[c] = colour.X;
                colours[c + 1] = colour.Y;
                colours[c + 2] = colour.Z;
                bool inFo4 = world.TrySample(i, j, out float f);
                fo4[k] = inFo4 ? f : float.NaN;
                land[k] = inFo4 && f >= water;
            }
            System.Threading.Interlocked.Add(ref missing, rowMissing);
        });

        float floor = SeaFloor(world, water);
        var (distance, nearest) = LandDistance(world, land, px, py, i0, j0, water, lattice.SpacingMetres);
        long bi0 = (long)bx0 * Q, bj0 = (long)by0 * Q, bi1 = (long)(bx1 + 1) * Q, bj1 = (long)(by1 + 1) * Q;
        Parallel.For(0, n, k =>
        {
            if (land[k]) { heights[k] = fo4[k]; return; }
            float f = fo4[k];
            if (float.IsNaN(f))
            {
                long bi = Math.Clamp(i0 + (long)(k % px) * HorizonRing.Stride, bi0, bi1);
                long bj = Math.Clamp(j0 + (long)(k / px) * HorizonRing.Stride, bj0, bj1);
                f = world.TrySample(bi, bj, out float b) && b < water ? b : floor;
            }
            float r = heights[k];
            float g = f < water ? f + (water - f) * (float)Math.Clamp((r - water) * m / HorizonSeam.ShoreRiseMetres, 0, 1) : f;
            heights[k] = r + (g - r) * (1f - Ease(distance[k] / seam.ReachMetres));
            if (float.IsPositiveInfinity(distance[k])) distance[k] = float.MaxValue;
        });

        var ring = new HorizonRing(lattice.MinCellX, lattice.MinCellY, lattice.WidthCells, lattice.HeightCells, heights, colours);
        return new HorizonBuild(ring, distance, nearest, seam, seam.LandBox(world), floor, missing);
    }

    public static float Ease(double t)
    {
        double u = 1 - Math.Clamp(t, 0, 1);
        return (float)(1 - u * u);
    }

    private static double SeaMetres(HorizonLattice lattice, int k)
    {
        float floor = lattice.SeaFloorMetres[k];
        if (float.IsNaN(floor)) return -Math.Min(MaxSeaDepthMetres, SeaFloorSlope * lattice.ShoreMetres[k]);
        return Math.Min(floor, -ShallowSeaMetres);
    }

    private static (float[] Metres, (int Col, int Row)[] Nearest) LandDistance(WorldHeightfield world, bool[] land, int px, int py,
                                                                               long i0, long j0, float water, double spacing)
    {
        const int s = HorizonRing.Stride;
        var (bx0, by0, bx1, by1) = world.CellBounds();
        int c0 = (int)Math.Min(0, FloorDiv((long)bx0 * Q - i0, s)), r0 = (int)Math.Min(0, FloorDiv((long)by0 * Q - j0, s));
        int c1 = (int)Math.Max(px - 1, -FloorDiv(i0 - (long)(bx1 + 1) * Q, s));
        int r1 = (int)Math.Max(py - 1, -FloorDiv(j0 - (long)(by1 + 1) * Q, s));
        int w = c1 - c0 + 1, h = r1 - r0 + 1;
        var seeds = new bool[w * h];
        Parallel.For(0, h, r =>
        {
            int row = r + r0;
            for (int c = 0; c < w; c++)
            {
                int col = c + c0;
                seeds[r * w + c] = col >= 0 && col < px && row >= 0 && row < py
                    ? land[row * px + col]
                    : world.TrySample(i0 + (long)col * s, j0 + (long)row * s, out float f) && f >= water;
            }
        });
        var all = HorizonDistance.Metres(seeds, w, h, spacing, out var near);
        var result = new float[px * py];
        var nearest = new (int, int)[px * py];
        for (int row = 0; row < py; row++)
        {
            Array.Copy(all, (row - r0) * w - c0, result, row * px, px);
            for (int col = 0; col < px; col++)
            {
                int n = near[(row - r0) * w + col - c0];
                nearest[row * px + col] = n < 0 ? (int.MinValue, int.MinValue) : (n % w + c0, n / w + r0);
            }
        }
        return (result, nearest);
    }

    private static long FloorDiv(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    private static Vector3 Mix(HorizonLattice lattice, int k, bool isSea)
    {
        float weight = lattice.AlbedoShare[k];
        var sum = weight > 0f ? weight * new Vector3(lattice.Albedo[k * 3], lattice.Albedo[k * 3 + 1], lattice.Albedo[k * 3 + 2]) : Vector3.Zero;
        for (int c = 0; c < HorizonLattice.Classes.Length; c++)
        {
            float share = lattice.ClassShares[k * HorizonLattice.Classes.Length + c];
            if (share <= 0f) continue;
            sum += share * Albedo[HorizonLattice.Classes[c]];
            weight += share;
        }
        if (weight > 0f) return sum / weight;
        return isSea ? Albedo[80] : Albedo[30];
    }

    private static double Bearing(double east, double north)
    {
        double b = Math.Atan2(east, north) * 180 / Math.PI;
        return b < 0 ? b + 360 : b;
    }

    private static double HarbourWeight(HorizonHarbour h, double bearing, double pastMetres)
    {
        double across = Smooth((bearing - (h.FromDegrees - h.FadeDegrees)) / h.FadeDegrees)
                        * Smooth((h.ToDegrees + h.FadeDegrees - bearing) / h.FadeDegrees);
        return across * (1 - Smooth((pastMetres - (h.ReachMetres - h.FadeMetres)) / h.FadeMetres));
    }

    internal static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static double Sq(double v) => v * v;

    private static float SeaFloor(WorldHeightfield world, float water)
    {
        var (x0, y0, x1, _) = world.CellBounds();
        double sum = 0;
        int count = 0;
        for (long i = (long)x0 * Q; i <= (long)(x1 + 1) * Q; i++)
            if (world.TrySample(i, (long)y0 * Q, out float h) && h < water) { sum += h; count++; }
        return count > 0 ? (float)(sum / count) : world.DefaultHeight;
    }
}

public sealed record HorizonBuild(HorizonRing Ring, float[] LandDistanceMetres, (int Col, int Row)[] NearestLand, HorizonSeam Seam,
                                  CellBox Land, float FloorUnits, int MissingPoints)
{
    private const int Q = TerrainLodConstants.PatchQuads;

    public bool InBand(int gx, int gy) => !Land.Contains(gx, gy);

    public double BandWeight(long i, long j)
    {
        long inside = Math.Min(Math.Min(i - (long)Land.MinX * Q, (long)(Land.MaxX + 1) * Q - i),
                               Math.Min(j - (long)Land.MinY * Q, (long)(Land.MaxY + 1) * Q - j));
        if (inside <= 0) return 1;
        double metres = inside * TerrainLodConstants.SampleSpacingFo4 * HorizonPlacement.MetresPerUnit;
        return 1 - HorizonRingBuilder.Smooth(metres / Seam.BandFadeMetres);
    }

    private double CellWeight(int gx, int gy) =>
        Math.Max(Math.Max(BandWeight((long)gx * Q, (long)gy * Q), BandWeight((long)(gx + 1) * Q, (long)(gy + 1) * Q)),
                 Math.Max(BandWeight((long)gx * Q, (long)(gy + 1) * Q), BandWeight((long)(gx + 1) * Q, (long)gy * Q)));

    public Func<long, long, float> Heights(WorldHeightfield world)
    {
        float water = (float)HorizonPlacement.WaterPlaneUnits;
        return (i, j) =>
        {
            if (world.TrySample(i, j, out float h))
            {
                if (h >= water || !Ring.Covers(i, j)) return h;
                double w = BandWeight(i, j);
                return w >= 1 ? Ring.Sample(i, j) : (float)(h + (Ring.Sample(i, j) - h) * w);
            }
            return Ring.Covers(i, j) ? Ring.Sample(i, j) : world.DefaultHeight;
        };
    }

    private Dictionary<int, Vector3> ShoreColours(WorldHeightfield world, WorldColourfield colours, List<(int X, int Y)> cells)
    {
        const int s = HorizonRing.Stride, reach = s / 2, step = 2;
        float water = (float)HorizonPlacement.WaterPlaneUnits;
        var need = new HashSet<int>();
        foreach (var (gx, gy) in cells)
        {
            int col = (int)(((long)gx * Q - Ring.I0) / s), row = (int)(((long)gy * Q - Ring.J0) / s);
            for (int r = row; r <= Math.Min(row + Q / s, Ring.PointsY - 1); r++)
                for (int c = col; c <= Math.Min(col + Q / s, Ring.PointsX - 1); c++) need.Add(r * Ring.PointsX + c);
        }
        var keys = need.ToArray();
        var found = new Vector3?[keys.Length];
        Parallel.For(0, keys.Length, n =>
        {
            var (c, r) = NearestLand[keys[n]];
            if (c == int.MinValue) return;
            long ci = Ring.I0 + (long)c * s, cj = Ring.J0 + (long)r * s;
            Span<byte> rgb = stackalloc byte[3];
            var sum = Vector3.Zero;
            int count = 0;
            for (long j = cj - reach; j <= cj + reach; j += step)
                for (long i = ci - reach; i <= ci + reach; i += step)
                {
                    if (!world.TrySample(i, j, out float h) || h < water || !colours.TrySample(i, j, rgb)) continue;
                    sum += new Vector3(Srgb.ByteToLinear(rgb[0]), Srgb.ByteToLinear(rgb[1]), Srgb.ByteToLinear(rgb[2]));
                    count++;
                }
            if (count > 0) found[n] = sum / count;
        });
        var shore = new Dictionary<int, Vector3>(keys.Length);
        for (int n = 0; n < keys.Length; n++)
            if (found[n] is { } colour) shore[keys[n]] = colour;
        return shore;
    }

    private bool ShoreColour(Dictionary<int, Vector3> shore, long i, long j, Span<float> rgb)
    {
        double u = Math.Clamp((i - Ring.I0) / (double)HorizonRing.Stride, 0, Ring.PointsX - 1);
        double v = Math.Clamp((j - Ring.J0) / (double)HorizonRing.Stride, 0, Ring.PointsY - 1);
        int x0 = Math.Min((int)u, Ring.PointsX - 2), y0 = Math.Min((int)v, Ring.PointsY - 2);
        double fx = u - x0, fy = v - y0, weight = 0;
        var sum = Vector3.Zero;
        for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                double w = (dx == 0 ? 1 - fx : fx) * (dy == 0 ? 1 - fy : fy);
                if (w <= 0 || !shore.TryGetValue((y0 + dy) * Ring.PointsX + x0 + dx, out var colour)) continue;
                sum += colour * (float)w;
                weight += w;
            }
        if (weight <= 0) return false;
        sum /= (float)weight;
        (rgb[0], rgb[1], rgb[2]) = (sum.X, sum.Y, sum.Z);
        return true;
    }

    public List<(int X, int Y)> BlendBandColours(WorldHeightfield world, WorldColourfield colours)
    {
        const int v = TerrainLodConstants.PatchVerts;
        float water = (float)HorizonPlacement.WaterPlaneUnits;
        var cells = new List<(int X, int Y)>();
        foreach (var (gx, gy) in colours.CellCoords)
            if (CellWeight(gx, gy) > 0 && Ring.CoversCells(gx, gy, 1)) cells.Add((gx, gy));
        cells.Sort();
        var shores = ShoreColours(world, colours, cells);

        var blended = new byte[cells.Count][];
        var changed = new int[cells.Count];
        Parallel.For(0, cells.Count, n =>
        {
            var (gx, gy) = cells[n];
            colours.TryGetCell(gx, gy, out var old);
            var srgb = (byte[])old.Clone();
            Span<float> ring = stackalloc float[HorizonRing.Channels];
            Span<float> shore = stackalloc float[3];
            for (int y = 0; y < v; y++)
                for (int x = 0; x < v; x++)
                {
                    long i = (long)gx * Q + x, j = (long)gy * Q + y;
                    double w = BandWeight(i, j);
                    if (w <= 0 || !world.TrySample(i, j, out float h) || h >= water) continue;
                    float t = (float)(w * HorizonRingBuilder.Ease(Ring.Bilinear(LandDistanceMetres, 1, 0, i, j) / HorizonSeam.BandColourMetres));
                    Ring.SampleColour(i, j, ring);
                    int p = (y * v + x) * 3;
                    bool fromShore = ShoreColour(shores, i, j, shore);
                    for (int c = 0; c < 3; c++)
                    {
                        float start = Srgb.ByteToLinear(old[p + c]);
                        if (fromShore) start += (shore[c] - start) * (float)w;
                        srgb[p + c] = Srgb.LinearToByte(start * (1 - t) + ring[c] * t);
                        changed[n] = Math.Max(changed[n], Math.Abs(srgb[p + c] - old[p + c]) + 1);
                    }
                }
            blended[n] = srgb;
        });
        var stale = new List<(int X, int Y)>();
        for (int n = 0; n < cells.Count; n++)
        {
            bool band = InBand(cells[n].X, cells[n].Y);
            if (changed[n] == 0 || (!band && changed[n] <= HorizonSeam.StaleBytes)) continue;
            colours.ReplaceColours(cells[n].X, cells[n].Y, blended[n]);
            stale.Add(cells[n]);
        }
        return stale;
    }
}
