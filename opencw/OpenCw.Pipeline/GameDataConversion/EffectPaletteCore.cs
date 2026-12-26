using System.Globalization;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth.Services.Materials;

public readonly record struct EffectPaletteSourceMip(int Offset, int Width, int Height);

public readonly record struct EffectPaletteAtlasMipInput(
    PaletteAtlas.LevelMap Map,
    byte[] Diffuse,
    EffectPaletteSourceMip Source,
    EffectPaletteLook Look,
    byte[] Pixels,
    int OutputOffset);

public sealed class EffectPaletteLook(Fo4MaterialDef def, byte[] palette, int width, int height)
{
    private readonly float[] _base =
    [
        Fo4Glass.Linear(EffectPaletteCore.Base(def, 0)),
        Fo4Glass.Linear(EffectPaletteCore.Base(def, 1)),
        Fo4Glass.Linear(EffectPaletteCore.Base(def, 2)),
        Math.Clamp(EffectPaletteCore.Base(def, 3), 0f, 1f),
    ];

    public bool PaletteColour { get; } = def.EffectPaletteColor;
    public bool PaletteAlpha { get; } = def.EffectPaletteAlpha;
    public byte[] PaletteBytes { get; } = palette;
    public int PaletteWidth { get; } = width;
    public int PaletteHeight { get; } = height;
    public float[] BaseLinear => _base;

    public byte Colour(double grey, float row, int c) => PaletteRaster.Sample(
        palette,
        width,
        PaletteRaster.Taps(grey, width),
        PaletteRaster.Taps(Math.Clamp(row, 0.0, 1.0), height),
        c);

    public byte AlphaByte(double alpha, float row) => def.EffectPaletteAlpha
        ? PaletteRaster.Sample(
            palette,
            width,
            PaletteRaster.Taps(alpha, width),
            PaletteRaster.Taps(Math.Clamp(row, 0.0, 1.0), height),
            3)
        : Byte(alpha * _base[3]);

    public byte TintedByte(double srgb, int c) =>
        Byte(Fo4OpenPbrMath.SrgbEncode(Math.Clamp(Fo4Glass.Linear((float)srgb) * _base[c], 0f, 1f)));

    private static byte Byte(double unit) => (byte)Math.Clamp(Math.Round(unit * 255.0), 0, 255);
}

public static class EffectPaletteCore
{
    private const double Gamma = 1.0 / 2.2;

    public static bool Applies(Fo4MaterialDef def) =>
        def.IsEffect && (def.EffectPaletteColor || def.EffectPaletteAlpha) && Fo4Glass.Is(def);

    public static float ColourRow(Fo4MaterialDef def, float red) => Base(def, 0) * (def.UseVertexColor ? red : 1f);

    public static float AlphaRow(Fo4MaterialDef def, float alpha) =>
        (float)Math.Pow(Math.Max(Base(def, 3), 0f), Gamma) * (def.UseVertexColor || def.UseVertexAlpha ? alpha : 1f);

    public static List<PalettePiece> Split(in PaletteSplitRequest req)
    {
        var def = req.Def;
        int vertexCount = req.Positions.Length;
        var (colour, alpha) = BuildVertexRows(def, vertexCount, req.VertexRed, req.VertexAlpha);
        int triCount = req.Tris.Length / 3;
        if (triCount == 0 || req.Tris.Length % 3 != 0 || req.Tris.Any(v => v < 0 || v >= vertexCount))
        {
            return [new PalettePiece("", req.Tris, WithRows(def,
                def.EffectPaletteColor ? ColourRow(def, 1f) : 0f,
                def.EffectPaletteAlpha ? AlphaRow(def, 1f) : 0f))];
        }

        var (keys, gradient) = ClassifyEffectTriangles(req.Tris, colour, alpha, triCount);
        var uvs = req.Uvs;
        if (!gradient || uvs == null || req.DiffuseSize is not { } size
            || PaletteAtlas.CreateAtlas(v => PaletteBakeCore.TextureUv(def, uvs, v), req.Tris, uvs, colour, req.Positions, size.W, size.H, alpha) is not { } atlas)
            return ByKey(def, req.Tris, keys);

        for (int t = 0; t < triCount; t++)
            if (!atlas.Outside[t]) keys[t] = -1;
        var atlasDef = def.Clone();
        atlasDef.PaletteAtlas = atlas;
        return [.. ByKey(def, req.Tris, keys), new PalettePiece("atlas", PaletteBakeCore.Gather(req.Tris, keys, -1), atlasDef)];
    }

    public static string OutputRelNoExt(Fo4MaterialDef def)
    {
        var rel = PaletteDecoderCore.NormalizeTextureRelPath(def.AlbedoPath!);
        var dir = Path.GetDirectoryName(rel)?.Replace('\\', '/') ?? "";
        var stem = Path.GetFileNameWithoutExtension(rel);
        var rows = def.EffectPaletteRows ?? (0f, 0f);
        var identity = $"effect|{rel.ToLowerInvariant()}|{PaletteDecoderCore.NormalizeTextureRelPath(def.GreyscalePath!).ToLowerInvariant()}|" +
                       $"{(def.EffectPaletteColor ? 1 : 0)}{(def.EffectPaletteAlpha ? 1 : 0)}|" +
                       string.Join(",", Enumerable.Range(0, 4).Select(c => Base(def, c).ToString("R", CultureInfo.InvariantCulture))) +
                       $"|{rows.Colour.ToString("R", CultureInfo.InvariantCulture)},{rows.Alpha.ToString("R", CultureInfo.InvariantCulture)}";
        if (def.PaletteAtlas is { } atlas) identity += $"|atlas|{atlas.Hash()}";
        var hash = Sha256Hex.OfText(identity, 5);
        var name = $"{stem}_palette_{hash}";
        return (dir.Length > 0 ? $"{dir}/{name}" : name).ToLowerInvariant();
    }

    public static void BakeRows(byte[] pixels, EffectPaletteLook look, float colourRow, float alphaRow)
    {
        var rgb = new byte[256 * 3];
        var tint = new byte[256 * 3];
        var a = new byte[256];
        for (int b = 0; b < 256; b++)
        {
            for (int c = 0; c < 3; c++)
            {
                rgb[b * 3 + c] = look.Colour(b / 255.0, colourRow, c);
                tint[c * 256 + b] = look.TintedByte(b / 255.0, c);
            }
            a[b] = look.AlphaByte(b / 255.0, alphaRow);
        }
        for (int i = 0; i + 3 < pixels.Length; i += 4)
        {
            if (look.PaletteColour) rgb.AsSpan(pixels[i + 1] * 3, 3).CopyTo(pixels.AsSpan(i));
            else
                for (int c = 0; c < 3; c++) pixels[i + c] = tint[c * 256 + pixels[i + c]];
            pixels[i + 3] = a[pixels[i + 3]];
        }
    }

    public static void BakeAtlasMip(in EffectPaletteAtlasMipInput input)
    {
        var map = input.Map;
        var diffuse = input.Diffuse;
        var source = input.Source;
        var look = input.Look;
        var pixels = input.Pixels;
        int outputOffset = input.OutputOffset;
        Parallel.For(0, map.Rows.Length, i =>
        {
            int q = outputOffset + i * 4;
            var (u, v) = map.SourceUv(i);
            var x = PaletteRaster.Texel(u, source.Width);
            var y = PaletteRaster.Texel(v, source.Height);
            BakeAtlasTexel(diffuse, source, look, (map, pixels, i, q, x, y));
        });
    }

    private static (float[] Colour, float[] Alpha) BuildVertexRows(Fo4MaterialDef def, int vertexCount, float[]? reds, float[]? alphas)
    {
        var colour = new float[vertexCount];
        var alpha = new float[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            colour[v] = def.EffectPaletteColor ? ColourRow(def, VertexValue(reds, v)) : 0f;
            alpha[v] = def.EffectPaletteAlpha ? AlphaRow(def, VertexValue(alphas, v)) : 0f;
        }
        return (colour, alpha);
    }

    private static (int[] Keys, bool Gradient) ClassifyEffectTriangles(int[] tris, float[] colour, float[] alpha, int triCount)
    {
        var keys = new int[triCount];
        bool gradient = false;
        for (int t = 0; t < triCount; t++)
        {
            int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
            int k = Key(colour[a], alpha[a]);
            if (k != Key(colour[b], alpha[b]) || k != Key(colour[c], alpha[c]))
            {
                gradient = true;
                k = Key((colour[a] + colour[b] + colour[c]) / 3f, (alpha[a] + alpha[b] + alpha[c]) / 3f);
            }
            keys[t] = k;
        }
        return (keys, gradient);
    }

    private static void BakeAtlasTexel(
        byte[] diffuse,
        EffectPaletteSourceMip source,
        EffectPaletteLook look,
        (PaletteAtlas.LevelMap Map, byte[] Pixels, int Index, int OutOffset, (int, int, double) X, (int, int, double) Y) t)
    {
        if (look.PaletteColour)
        {
            double grey = PaletteRaster.Bilinear(diffuse, source.Offset, source.Width, t.X, t.Y, 1) / 255.0;
            float row = t.Map.Rows[t.Index];
            for (int c = 0; c < 3; c++) t.Pixels[t.OutOffset + c] = look.Colour(grey, row, c);
        }
        else
        {
            for (int c = 0; c < 3; c++)
                t.Pixels[t.OutOffset + c] = look.TintedByte(PaletteRaster.Bilinear(diffuse, source.Offset, source.Width, t.X, t.Y, c) / 255.0, c);
        }
        t.Pixels[t.OutOffset + 3] = look.AlphaByte(
            PaletteRaster.Bilinear(diffuse, source.Offset, source.Width, t.X, t.Y, 3) / 255.0,
            t.Map.AlphaRows?[t.Index] ?? 0f);
    }

    private static List<PalettePiece> ByKey(Fo4MaterialDef def, int[] tris, int[] keys)
    {
        var distinct = keys.Distinct().Where(k => k >= 0).Order().ToList();
        return distinct.Select(k => new PalettePiece(
            distinct.Count == 1 && keys.All(x => x == k) ? "" : $"row{k >> 8}a{k & 255}",
            PaletteBakeCore.Gather(tris, keys, k),
            WithRows(def, (k >> 8) / 255f, (k & 255) / 255f))).ToList();
    }

    private static Fo4MaterialDef WithRows(Fo4MaterialDef def, float colour, float alpha)
    {
        var piece = def.Clone();
        piece.EffectPaletteRows = (colour, alpha);
        return piece;
    }

    private static int Key(float colour, float alpha) => PaletteBakeCore.RedByte(colour) << 8 | PaletteBakeCore.RedByte(alpha);

    private static float VertexValue(float[]? values, int v) => values != null && v < values.Length ? values[v] : 1f;

    internal static float Base(Fo4MaterialDef def, int c) => def.BaseColor.Length > c ? def.BaseColor[c] : 1f;
}
