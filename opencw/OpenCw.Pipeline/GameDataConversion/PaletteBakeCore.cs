using System.Globalization;
using System.Numerics;

namespace OpenCommonwealth.Services.Materials;

public sealed record PalettePiece(string Id, int[] Tris, Fo4MaterialDef Def);

public readonly record struct PaletteSplitRequest(
    Fo4MaterialDef Def,
    int[] Tris,
    float[]? VertexRed,
    float[]? Uvs,
    Vector3[] Positions,
    (int W, int H)? DiffuseSize,
    float[]? VertexAlpha = null);

public readonly record struct PaletteRowBakeInput(
    byte[] Pixels,
    byte[] PaletteRgba,
    int PaletteWidth,
    int PaletteHeight,
    double Row);

public readonly record struct PaletteUvBakeInput(
    byte[] Pixels,
    int Width,
    int Height,
    byte[] PaletteRgba,
    int PaletteWidth,
    int PaletteHeight,
    float[] Rows,
    float[] Cover);

public readonly record struct PaletteAtlasSampleInput(
    PaletteAtlas.LevelMap Map,
    byte[] Diffuse,
    EffectPaletteSourceMip Source,
    byte[] PaletteRgba,
    (int Width, int Height) PaletteSize,
    byte[] Pixels,
    int OutputOffset);

public static class PaletteBakeCore
{
    public const int MaxUvLayers = 2;
    private const int Grid = 512;
    private const float RedTolerance = 1.5f / 255f;

    public static List<PalettePiece> Split(in PaletteSplitRequest req)
    {
        var def = req.Def;
        var tris = req.Tris;
        if (EffectPaletteCore.Applies(def)) return EffectPaletteCore.Split(req);
        var whole = new List<PalettePiece> { new("", tris, def) };
        var vertexRed = req.VertexRed;
        if (!def.GrayscaleToPalette || !def.PaletteRedVaries || vertexRed == null) return whole;
        int triCount = tris.Length / 3;
        if (triCount == 0 || tris.Length % 3 != 0 || tris.Any(v => v < 0 || v >= vertexRed.Length)) return whole;

        var (bytes, gradient) = ClassifyTriangles(tris, vertexRed, triCount);
        if (Array.IndexOf(gradient, true) < 0 || req.Uvs == null || req.DiffuseSize is not { } size)
            return ByRow(def, tris, bytes);
        if (UvLayers(req, gradient) is not { } layer) return SplitAtlasFallback(req, bytes, size);
        return SplitUvLayers(def, tris, req.Uvs, vertexRed, (bytes, gradient, layer));
    }

    private static (int[] Bytes, bool[] Gradient) ClassifyTriangles(int[] tris, float[] vertexRed, int triCount)
    {
        var bytes = new int[triCount];
        var gradient = new bool[triCount];
        for (int t = 0; t < triCount; t++)
        {
            float r0 = vertexRed[tris[t * 3]], r1 = vertexRed[tris[t * 3 + 1]], r2 = vertexRed[tris[t * 3 + 2]];
            int b0 = RedByte(r0);
            gradient[t] = b0 != RedByte(r1) || b0 != RedByte(r2);
            bytes[t] = gradient[t] ? RedByte((r0 + r1 + r2) / 3f) : b0;
        }
        return (bytes, gradient);
    }

    private static List<PalettePiece> SplitAtlasFallback(in PaletteSplitRequest req, int[] bytes, (int W, int H) size)
    {
        var def = req.Def;
        var uvs = req.Uvs!;
        var rows = Array.ConvertAll(req.VertexRed!, r => def.PaletteScale - (1f - r));
        if (PaletteAtlas.CreateAtlas(v => TextureUv(def, uvs, v), req.Tris, uvs, rows, req.Positions, size.W, size.H) is not { } atlas)
            return ByRow(def, req.Tris, bytes);
        for (int t = 0; t < bytes.Length; t++)
            if (!atlas.Outside[t]) bytes[t] = -1;
        var atlasDef = def.Clone();
        atlasDef.PaletteAtlas = atlas;
        return [.. ByRow(def, req.Tris, bytes), new PalettePiece("atlas", Gather(req.Tris, bytes, -1), atlasDef)];
    }

    private static List<PalettePiece> SplitUvLayers(
        Fo4MaterialDef def,
        int[] tris,
        float[] uvs,
        float[] vertexRed,
        (int[] Bytes, bool[] Gradient, int[] Layer) split)
    {
        for (int t = 0; t < split.Bytes.Length; t++)
            if (split.Gradient[t]) split.Bytes[t] = -1;
        var pieces = ByRow(def, tris, split.Bytes);
        for (int k = 0, layers = split.Layer.Max() + 1; k < layers; k++)
        {
            var layerTris = Gather(tris, split.Layer, k);
            var piece = def.Clone();
            piece.PaletteUvRows = new PaletteUvRows(layerTris, uvs, vertexRed);
            pieces.Add(new PalettePiece($"uv{k}", layerTris, piece));
        }
        return pieces;
    }

    public static (double U, double V) TextureUv(Fo4MaterialDef def, float[] uvs, int v) =>
        (uvs[v * 2] * (double)def.UvScale[0] + def.UvOffset[0], uvs[v * 2 + 1] * (double)def.UvScale[1] + def.UvOffset[1]);

    public static (float[] Rows, float[] Cover) RowMap(Fo4MaterialDef def, int w, int h)
    {
        var uv = def.PaletteUvRows!;
        var sum = new float[w * h];
        var weight = new float[w * h];
        var drawn = new List<PaletteRaster.UvTri>();
        double hugeSum = 0, hugeWeight = 0;
        for (int first = 0; first + 2 < uv.Tris.Length; first += 3)
        {
            var tri = Tri(def, uv.Tris, first, (uv.Uvs, uv.Reds), asRow: true);
            if (!tri.Finite) continue;
            if (tri.Huge) { hugeSum += tri.Mean * tri.Area; hugeWeight += tri.Area; continue; }
            RasterFill(sum, weight, (w, h), tri);
            drawn.Add(tri);
        }
        foreach (var tri in drawn) RasterEdge(sum, weight, (w, h), tri);
        return FinalizeRowMap(sum, weight, (w, h), (hugeSum, hugeWeight), def.PaletteRow);
    }

    private static void RasterFill(float[] sum, float[] weight, (int W, int H) size, in PaletteRaster.UvTri tri) =>
        PaletteRaster.Raster((i, v) => { sum[i] += (float)v; weight[i] += 1f; return true; }, size.W, size.H, tri);

    private static void RasterEdge(float[] sum, float[] weight, (int W, int H) size, in PaletteRaster.UvTri tri) =>
        PaletteRaster.Edges((i, v) =>
        {
            if (weight[i] > 0f) return true;
            sum[i] += (float)v;
            weight[i] -= 1f;
            return true;
        }, size.W, size.H, tri);

    private static (float[] Rows, float[] Cover) FinalizeRowMap(
        float[] sum,
        float[] weight,
        (int W, int H) size,
        (double Sum, double Weight) huge,
        float fallback)
    {
        double total = 0;
        int covered = 0;
        for (int i = 0; i < sum.Length; i++)
        {
            double wt = Math.Abs(weight[i]) + huge.Weight;
            if (wt > 0)
            {
                sum[i] = (float)((sum[i] + huge.Sum) / wt);
                weight[i] = 1f;
                total += sum[i];
                covered++;
            }
            else weight[i] = 0f;
        }
        PaletteRaster.Dilate(sum, weight, size.W, size.H, covered > 0 ? (float)(total / covered) : fallback);
        return (sum, weight);
    }

    private static List<PalettePiece> ByRow(Fo4MaterialDef def, int[] tris, int[] bytes)
    {
        var pieces = new List<PalettePiece>();
        foreach (var b in bytes.Distinct().Where(x => x >= 0).OrderBy(x => x))
        {
            var piece = def.Clone();
            piece.PaletteVertexRed = b / 255f;
            pieces.Add(new PalettePiece($"row{b}", Gather(tris, bytes, b), piece));
        }
        return pieces;
    }

    private static int[]? UvLayers(in PaletteSplitRequest req, bool[] gradient)
    {
        var layers = new List<Layer>();
        var group = new int[gradient.Length];
        for (int t = 0; t < group.Length; t++)
        {
            group[t] = -1;
            if (!gradient[t]) continue;
            var tri = Tri(req.Def, req.Tris, t * 3, (req.Uvs!, req.VertexRed!), asRow: false);
            int k = 0;
            if (tri.Finite) while (k < layers.Count && !layers[k].Fits(tri)) k++;
            if (k == MaxUvLayers) return null;
            if (k == layers.Count) layers.Add(new Layer());
            if (tri.Finite) layers[k].Take(tri);
            group[t] = k;
        }
        return group;
    }

    public static int[] Gather(int[] tris, int[] group, int g) => tris.Where((_, i) => group[i / 3] == g).ToArray();
    public static int RedByte(float r) => r > 0f ? (r < 1f ? (int)MathF.Round(r * 255f) : 255) : 0;

    private static bool Cover(Func<int, double, bool> add, in PaletteRaster.UvTri t)
    {
        double mean = t.Mean;
        if (t.Huge) return Enumerable.Range(0, Grid * Grid).All(i => add(i, mean));
        int n = PaletteRaster.Raster(add, Grid, Grid, t);
        return n > 0 || (n == 0 && PaletteRaster.Edges(add, Grid, Grid, t));
    }

    private static PaletteRaster.UvTri Tri(Fo4MaterialDef def, int[] tris, int first, (float[] Uvs, float[] Reds) data, bool asRow)
    {
        var (u0, v0, r0) = Corner(def, tris[first], data, asRow);
        var (u1, v1, r1) = Corner(def, tris[first + 1], data, asRow);
        var (u2, v2, r2) = Corner(def, tris[first + 2], data, asRow);
        return new PaletteRaster.UvTri(u0, v0, r0, u1, v1, r1, u2, v2, r2);
    }

    private static (double, double, double) Corner(Fo4MaterialDef def, int v, (float[] Uvs, float[] Reds) data, bool asRow)
    {
        var (u, w) = TextureUv(def, data.Uvs, v);
        return (u, w, asRow ? def.PaletteScale - (1f - data.Reds[v]) : data.Reds[v]);
    }

    private sealed class Layer
    {
        private readonly float[] _min = Enumerable.Repeat(float.PositiveInfinity, Grid * Grid).ToArray();
        private readonly float[] _max = Enumerable.Repeat(float.NegativeInfinity, Grid * Grid).ToArray();

        public bool Fits(in PaletteRaster.UvTri tri) => Cover((i, v) => !(_min[i] <= _max[i])
            || Math.Max(_max[i], v) - Math.Min(_min[i], v) <= RedTolerance, tri);

        public void Take(in PaletteRaster.UvTri tri) => Cover((i, v) =>
        {
            float f = (float)v;
            if (f < _min[i]) _min[i] = f;
            if (f > _max[i]) _max[i] = f;
            return true;
        }, tri);
    }
}

public static class PaletteDecoderCore
{
    public static string OutputRelNoExt(Fo4MaterialDef def)
    {
        if (EffectPaletteCore.Applies(def)) return EffectPaletteCore.OutputRelNoExt(def);
        var rel = NormalizeTextureRelPath(def.AlbedoPath!);
        var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
        var stem = Path.GetFileNameWithoutExtension(rel);
        var identity = $"{rel.ToLowerInvariant()}|{NormalizeTextureRelPath(def.PalettePath!).ToLowerInvariant()}|" +
                       def.PaletteRow.ToString("R", CultureInfo.InvariantCulture);
        if (def.PaletteUvRows is { } uvRows)
        {
            identity += $"|uv|{def.PaletteScale.ToString("R", CultureInfo.InvariantCulture)}|" +
                        PaletteHash.Sha256($"{uvRows.Tris.Length},{uvRows.Uvs.Length},{uvRows.Reds.Length}|", uvRows.Tris,
                            uvRows.Uvs, uvRows.Reds, def.UvScale, def.UvOffset);
        }
        if (def.PaletteAtlas is { } atlas) identity += $"|atlas|{atlas.Hash()}";
        var name = FormatOutputName(def, stem, Sha256Hex.OfText(identity, 5));
        return (dir.Length > 0 ? $"{dir}/{name}" : name).ToLowerInvariant();
    }

    private static string FormatOutputName(Fo4MaterialDef def, string stem, string hash)
    {
        if (string.IsNullOrWhiteSpace(def.PaletteMaterialPath)) return $"{stem}_palette_{hash}";
        int us = stem.LastIndexOf('_');
        var suffix = us > 0 ? stem[us..] : "_d";
        return $"{Path.GetFileNameWithoutExtension(def.PaletteMaterialPath.Replace('\\', '/'))}{suffix}_{hash}";
    }

    public static string NormalizeTextureRelPath(string path)
    {
        var rel = path.Replace('\\', '/').TrimStart('/');
        return rel.StartsWith("textures/", StringComparison.OrdinalIgnoreCase) ? rel["textures/".Length..] : rel;
    }

    public static (string? Diffuse, string? Palette) ResolveSources(Fo4MaterialDef def, string resolvedNifPath, string dataRoot) =>
        (Ba2AssetResolver.ResolveDdsPath(resolvedNifPath, def.AlbedoPath!, dataRoot),
            Ba2AssetResolver.ResolveDdsPath(resolvedNifPath, (EffectPaletteCore.Applies(def) ? def.GreyscalePath : def.PalettePath)!, dataRoot));

    public static void BakeRow(in PaletteRowBakeInput input, Func<PaletteRowBakeInput, byte[]?>? nativeBake = null)
    {
        if (input.Pixels.Length >= 1024 && nativeBake?.Invoke(input) is { } native)
        {
            Buffer.BlockCopy(native, 0, input.Pixels, 0, input.Pixels.Length);
            return;
        }
        var taps = PaletteRaster.Taps(Math.Clamp(input.Row, 0.0, 1.0), input.PaletteHeight);
        var lut = new byte[256 * 3];
        for (int g = 0; g < 256; g++)
        {
            var column = PaletteRaster.Taps(g / 255.0, input.PaletteWidth);
            for (int c = 0; c < 3; c++) lut[g * 3 + c] = PaletteRaster.Sample(input.PaletteRgba, input.PaletteWidth, column, taps, c);
        }
        for (int i = 0; i < input.Pixels.Length; i += 4) lut.AsSpan(input.Pixels[i + 1] * 3, 3).CopyTo(input.Pixels.AsSpan(i));
    }

    public static void BakeUv(in PaletteUvBakeInput input, Func<PaletteUvBakeInput, byte[]?>? nativeBake = null)
    {
        if (nativeBake?.Invoke(input) is { } native) { Buffer.BlockCopy(native, 0, input.Pixels, 0, input.Pixels.Length); return; }
        var columns = new (int, int, double)[256];
        for (int g = 0; g < 256; g++) columns[g] = PaletteRaster.Taps(g / 255.0, input.PaletteWidth);
        int w = input.Width, h = input.Height;
        var rows = input.Rows;
        var cover = input.Cover;
        for (int offset = 0; offset + w * h * 4 <= input.Pixels.Length;)
        {
            BakeUvLevel(input, columns, rows, (offset, w, h));
            offset += w * h * 4;
            if (w == 1 && h == 1) break;
            (rows, cover, w, h) = PaletteRaster.MipRows(rows, cover, w, h);
        }
    }

    private static void BakeUvLevel(in PaletteUvBakeInput input, (int, int, double)[] columns, float[] rows, (int Offset, int W, int H) level)
    {
        var paletteRgba = input.PaletteRgba;
        int pw = input.PaletteWidth, ph = input.PaletteHeight;
        var pixels = input.Pixels;
        Parallel.For(0, level.W * level.H, i =>
        {
            int p = level.Offset + i * 4;
            var row = PaletteRaster.Taps(Math.Clamp((double)rows[i], 0.0, 1.0), ph);
            var column = columns[pixels[p + 1]];
            for (int c = 0; c < 3; c++) pixels[p + c] = PaletteRaster.Sample(paletteRgba, pw, column, row, c);
        });
    }

    public static void BakeAtlasMip(in PaletteAtlasSampleInput input)
    {
        var map = input.Map;
        var diffuse = input.Diffuse;
        var source = input.Source;
        var paletteRgba = input.PaletteRgba;
        var (pw, ph) = input.PaletteSize;
        var pixels = input.Pixels;
        int outputOffset = input.OutputOffset;
        Parallel.For(0, map.Rows.Length, i =>
        {
            int q = outputOffset + i * 4;
            var (u, v) = map.SourceUv(i);
            var x = PaletteRaster.Texel(u, source.Width);
            var y = PaletteRaster.Texel(v, source.Height);
            var column = PaletteRaster.Taps(PaletteRaster.Bilinear(diffuse, source.Offset, source.Width, x, y, 1) / 255.0, pw);
            var row = PaletteRaster.Taps(Math.Clamp((double)map.Rows[i], 0.0, 1.0), ph);
            for (int c = 0; c < 3; c++) pixels[q + c] = PaletteRaster.Sample(paletteRgba, pw, column, row, c);
            pixels[q + 3] = (byte)Math.Clamp(Math.Round(PaletteRaster.Bilinear(diffuse, source.Offset, source.Width, x, y, 3)), 0, 255);
        });
    }
}
