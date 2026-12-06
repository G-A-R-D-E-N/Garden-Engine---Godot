using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Hlod;

public readonly record struct ProxyCell(int Layer, int X, int Y, int Size)
{
    public (float U, float V) LayerUv(double u, double v, int layerSize) =>
        ((float)((X + u * Size) / layerSize), (float)((Y + v * Size) / layerSize));
}

public sealed record ProxyPacking(ProxyCell?[] Cells, int Layers);

public static class ProxyAtlas
{
    public const int Gutter = 4;
    public const double LargeRadiusMetres = 20;

    public static int CellSize(double radiusMetres, int baseCell, int layerSize) =>
        Math.Min(layerSize, radiusMetres > LargeRadiusMetres ? 2 * baseCell : baseCell);

    public static bool ValidCell(int size, int layerSize) =>
        size > 2 * Gutter && size <= layerSize && (size & (size - 1)) == 0 && (layerSize & (layerSize - 1)) == 0;

    public static double Inner(double u, int cell) => (Gutter + Math.Clamp(u, 0, 1) * (cell - 2 * Gutter)) / cell;

    public static float[] FitUnwrap(IReadOnlyList<float> uv2, int atlasWidth, int atlasHeight, int cell)
    {
        double m = Math.Max(1, Math.Max(atlasWidth, atlasHeight));
        double su = atlasWidth / m, sv = atlasHeight / m;
        var uvs = new float[uv2.Count];
        for (int i = 0; i + 1 < uv2.Count; i += 2)
        {
            uvs[i] = (float)Inner(uv2[i] * su, cell);
            uvs[i + 1] = (float)Inner(uv2[i + 1] * sv, cell);
        }
        return uvs;
    }

    public static ProxyPacking Pack(IReadOnlyList<int> sizes, int layerSize, int maxLayers)
    {
        var cells = new ProxyCell?[sizes.Count];
        long capacity = (long)Math.Max(0, maxLayers) * layerSize * layerSize, used = 0;
        var chosen = new List<int>();
        for (int i = 0; i < sizes.Count; i++)
        {
            if (!ValidCell(sizes[i], layerSize)) continue;
            long area = (long)sizes[i] * sizes[i];
            if (used + area > capacity) continue;
            used += area;
            chosen.Add(i);
        }
        if (chosen.Count == 0) return new ProxyPacking(cells, 0);
        int unit = chosen.Min(i => sizes[i]);
        long perLayer = (long)(layerSize / unit) * (layerSize / unit);
        long cursor = 0;
        foreach (int i in chosen.OrderByDescending(i => sizes[i]).ThenBy(i => i))
        {
            int s = sizes[i];
            long z = cursor % perLayer;
            var (x, y) = Morton(z);
            cells[i] = new ProxyCell((int)(cursor / perLayer), x * unit, y * unit, s);
            cursor += (long)(s / unit) * (s / unit);
        }
        return new ProxyPacking(cells, (int)((cursor + perLayer - 1) / perLayer));
    }

    public static void Blit<T>(T[] layer, int layerSize, ProxyCell cell, T[] image)
    {
        for (int j = 0; j < cell.Size; j++)
            Array.Copy(image, j * cell.Size * 4, layer, ((cell.Y + j) * layerSize + cell.X) * 4, cell.Size * 4);
    }

    private static (int X, int Y) Morton(long z)
    {
        int x = 0, y = 0;
        for (int bit = 0; bit < 31; bit++)
        {
            x |= (int)((z >> (2 * bit)) & 1) << bit;
            y |= (int)((z >> (2 * bit + 1)) & 1) << bit;
        }
        return (x, y);
    }
}

public readonly record struct ProxyChainStep(int Step, int Triangles, double Error, bool Holes, bool Silhouette, double Lost = 0)
{
    public bool Gated => Holes || Silhouette;
}

public static class ProxyChainSteps
{
    public static readonly double[] Targets = { 1, 2, 4, 10 };

    public static bool KeepsParts(double lost, double startLost, double target) => lost <= System.Math.Max(target, startLost);

    public static double Rating(double surface, double lost, double target) => System.Math.Max(surface, System.Math.Min(lost, target));

    public static int Pick(IReadOnlyList<ProxyChainStep> steps, double target, bool gates, bool lost = false)
    {
        double start = steps.Count > 0 ? steps[0].Lost : 0;
        for (int k = steps.Count - 1; k > 0; k--)
            if (steps[k].Error <= target && !(gates && steps[k].Gated) && (!lost || KeepsParts(steps[k].Lost, start, target))) return k;
        return steps.Count > 0 ? 0 : -1;
    }
}

public readonly record struct AtlasRect(int X, int Y, int Width, int Height)
{
    public bool Overlaps(AtlasRect o, int gutter) =>
        X < o.X + o.Width + gutter && o.X < X + Width + gutter && Y < o.Y + o.Height + gutter && o.Y < Y + Height + gutter;
}

public sealed record AtlasPacking(double TexelsPerUnit, AtlasRect[] Rects);

public static class AtlasPacker
{
    public const int DefaultGutter = 4;
    private const int Iterations = 48;

    public static AtlasPacking? Pack(IReadOnlyList<(double Width, double Height)> sizes, int size, int gutter = DefaultGutter)
    {
        if (sizes.Count == 0 || size <= 2 * gutter) return null;
        double largest = sizes.Max(s => Math.Max(s.Width, s.Height));
        if (!(largest > 0)) return null;
        double lo = 0, hi = (size - 2 * gutter) / largest;
        AtlasRect[]? best = Shelf(sizes, 1e-9, size, gutter);
        if (best == null) return null;
        double bestDensity = 1e-9;
        for (int i = 0; i < Iterations; i++)
        {
            double mid = (lo + hi) / 2;
            var rects = Shelf(sizes, mid, size, gutter);
            if (rects != null) { lo = mid; best = rects; bestDensity = mid; }
            else hi = mid;
        }
        return new AtlasPacking(bestDensity, best);
    }

    public static AtlasRect[]? Shelf(IReadOnlyList<(double Width, double Height)> sizes, double density, int size, int gutter = DefaultGutter)
    {
        var dims = new (int W, int H)[sizes.Count];
        for (int i = 0; i < sizes.Count; i++)
            dims[i] = (Math.Max(1, (int)Math.Ceiling(sizes[i].Width * density - 1e-9)),
                       Math.Max(1, (int)Math.Ceiling(sizes[i].Height * density - 1e-9)));
        var order = Enumerable.Range(0, sizes.Count).OrderByDescending(i => dims[i].H).ThenByDescending(i => dims[i].W).ThenBy(i => i);
        var rects = new AtlasRect[sizes.Count];
        int x = gutter, y = gutter, shelf = 0;
        foreach (int i in order)
        {
            var (w, h) = dims[i];
            if (w + 2 * gutter > size) return null;
            if (x + w + gutter > size)
            {
                y += shelf + gutter;
                x = gutter;
                shelf = 0;
            }
            if (y + h + gutter > size) return null;
            rects[i] = new AtlasRect(x, y, w, h);
            x += w + gutter;
            shelf = Math.Max(shelf, h);
        }
        return rects;
    }
}
