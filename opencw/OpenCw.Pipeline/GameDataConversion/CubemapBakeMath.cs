using System.Collections.Concurrent;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Materials.OpenPbr;

namespace OpenCommonwealth.Services.Materials;

public sealed record CubemapBakedImage(
    string SourceRelPath,
    string Kind,
    string Key,
    int Width,
    int Height,
    bool HasAlpha,
    byte[] Pixels,
    bool HasMips = false);

public sealed record CubemapShapeBakes(
    CubemapBakedImage? Specular,
    float SpecularScale,
    CubemapBakedImage? Diffuse,
    bool HasCube,
    IReadOnlyDictionary<string, CubemapBakedImage>? PieceDiffuses = null,
    float OwnPeak = 1f,
    float[]? UniformTint = null)
{
    public CubemapBakedImage? DiffuseFor(string pieceId) =>
        pieceId.Length == 0 ? Diffuse : PieceDiffuses?.GetValueOrDefault(pieceId);
}

public sealed class CubemapBakePlan
{
    public Dictionary<JObject, CubemapShapeBakes> ByShape { get; } = new(ReferenceEqualityComparer.Instance);
}

public sealed class CubemapBakeCounters
{
    public int Baked;
    public int PaletteBaked;
    public int Failed;
    public int GuessedSize;
}

public readonly record struct CubemapLayerInput(
    byte[] Rgba,
    byte[] OutBytes,
    int Offset,
    int Width,
    int Height,
    Func<int, int, int, double> Delta,
    bool Downsample);

public readonly record struct CubemapAtlasLayerInput(
    PaletteAtlas Atlas,
    bool Clamp,
    byte[] Rgba,
    byte[] OutBytes,
    double[] Layer,
    int LayerWidth,
    int LayerHeight,
    int DiffuseWidth);

public readonly record struct CubemapDecodedRgba(int Width, int Height, byte[] Data);

public readonly record struct CubemapSpecTintResult(
    byte[] Spec,
    float[] Smoothness,
    double[][] DiffuseLayers,
    SpecularTintCompositor.UvGuard Guard);

public readonly record struct CubemapSpecTintInput(
    byte[] SmoothSpecData,
    int Width,
    int Height,
    List<SpecularTintCompositor.Part> Parts,
    int DiffuseCount,
    double Peak);

public readonly record struct CubemapDiffuseBakeInput(
    Fo4MaterialDef Def,
    string SourceDds,
    string ResolvedNifPath,
    double[] Layer,
    (int Width, int Height) Size,
    CubemapBakeCounters Counters);

public sealed class CubemapBakeHooks
{
    public Func<string, string, string?> ResolveDds { get; init; } =
        static (nif, rel) => Ba2AssetResolver.ResolveDdsPath(nif, rel, "");
    public Func<string, CubemapDecodedRgba?>? DecodeDds { get; init; }
    public Func<string, string, Vector3?>? CubeParityRatio { get; init; }
    public Func<string, string, Vector3?>? CubeStoredMean { get; init; }
    public Func<CubemapSpecTintInput, CubemapSpecTintResult?>? TryNativeSpecTint { get; init; }
    public Func<float[], double[], double[]?>? TryNativeFullLayer { get; init; }
    public Func<CubemapDiffuseBakeInput, CubemapBakedImage?>? BakeDiffuse { get; init; }
    public Func<CubemapDiffuseBakeInput, CubemapBakedImage?>? BakePaletteDiffuse { get; init; }
    public Action<string, string>? LogInfo { get; init; } =
        static (summary, detail) => DebugLog.Info("CubemapBake", summary, detail);
}

public readonly record struct CubemapBakeRequest
{
    public CubemapBakeRequest() { }
    public required JArray Shapes { get; init; }
    public required string ResolvedNifPath { get; init; }
    public IReadOnlyDictionary<JObject, List<PalettePiece>>? Pieces { get; init; }
    public IReadOnlyDictionary<JObject, Hkx.PlainNifPart>? Parts { get; init; }
    public IReadOnlyList<Fo4MaterialDef?>? ResolvedDefs { get; init; }
    public Action<Fo4MaterialDef>? AdjustDef { get; init; }
    public bool BakeDiffuses { get; init; } = true;
}

public sealed record CubemapGroupResult(
    CubemapBakedImage Spec,
    double Peak,
    Dictionary<string, CubemapBakedImage> DiffuseBakes,
    Dictionary<string, Dictionary<string, CubemapBakedImage>> PieceBakes,
    CubemapBakeCounters Counters,
    SpecularTintCompositor.UvGuard Guard)
{
    public long Bytes => Spec.Pixels.LongLength
                         + DiffuseBakes.Values.Sum(b => b.Pixels.LongLength)
                         + PieceBakes.Values.SelectMany(p => p.Values).Sum(b => b.Pixels.LongLength);
}

public sealed class CubemapBakeRunCache(long maxBytes)
{
    private readonly object _gate = new();
    private long _bytes;
    public ConcurrentDictionary<string, CubemapGroupResult> Groups { get; } = new(StringComparer.Ordinal);

    public void TryAdd(string key, CubemapGroupResult result)
    {
        long size = result.Bytes;
        lock (_gate)
        {
            if (_bytes + size > maxBytes) return;
            if (Groups.TryAdd(key, result)) _bytes += size;
        }
    }

    public void Clear()
    {
        lock (_gate) { Groups.Clear(); _bytes = 0; }
    }
}

public static class CubemapBakeMath
{
    public static bool TryComputeUniformTint(IReadOnlyList<double[]> tints, out float[]? normalizedTint, out float peak)
    {
        normalizedTint = null;
        peak = 1f;
        if (tints.Count == 0) return false;
        var first = tints[0];
        for (int i = 1; i < tints.Count; i++)
        {
            var t = tints[i];
            if (Math.Abs(t[0] - first[0]) > 1e-4 || Math.Abs(t[1] - first[1]) > 1e-4 || Math.Abs(t[2] - first[2]) > 1e-4)
                return false;
        }
        double p = SpecularTintCompositor.GroupPeak(tints);
        peak = (float)p;
        double inv = p > 1e-6 ? 1.0 / p : 1.0;
        normalizedTint = [(float)Math.Clamp(first[0] * inv, 0.0, 1.0), (float)Math.Clamp(first[1] * inv, 0.0, 1.0), (float)Math.Clamp(first[2] * inv, 0.0, 1.0)];
        return true;
    }

    public static void FillLayer(float[] s, int pixelCount, double[] weight, double[] destination)
    {
        double w0 = weight[0], w1 = weight[1], w2 = weight[2];
        for (int i = 0; i < pixelCount; i++)
        {
            double v = s[i];
            int o = i * 3;
            destination[o] = v * w0;
            destination[o + 1] = v * w1;
            destination[o + 2] = v * w2;
        }
    }

    public static void ExtractSmoothnessChannel(byte[] ssRgba, int pixelCount, float[] destination)
    {
        for (int i = 0; i < pixelCount; i++) destination[i] = ssRgba[i * 4] / 255f;
    }

    public static bool AddLayerChain(byte[] rgba, byte[] outBytes, (int Width, int Height) size, Func<int, int, int, double> delta)
    {
        int offset = 0, w = size.Width, h = size.Height;
        while (true)
        {
            if (offset + w * h * 4 > rgba.Length) return false;
            var next = AddLayer(new CubemapLayerInput(rgba, outBytes, offset, w, h, delta, Downsample: true));
            offset += w * h * 4;
            if (next == null) break;
            int nw = Math.Max(1, w / 2);
            delta = (x, y, c) => next[(y * nw + x) * 3 + c];
            w = nw;
            h = Math.Max(1, h / 2);
        }
        return offset == rgba.Length;
    }

    public static bool AddAtlasLayer(in CubemapAtlasLayerInput request)
    {
        var atlas = request.Atlas;
        int sw = request.LayerWidth, sh = request.LayerHeight;
        var pyramid = new List<(double[] Px, int W, int H)> { (request.Layer, sw, sh) };
        int shift = (int)Math.Round(Math.Log2((double)sw / Math.Max(1, request.DiffuseWidth)));
        int p = 0;
        for (int level = 0; ; level++)
        {
            int lw = Math.Max(1, atlas.Width >> level), lh = Math.Max(1, atlas.Height >> level);
            if (p + lw * lh * 4 > request.Rgba.Length) return false;
            int want = Math.Max(0, atlas.SourceLevel(level) + shift);
            while (pyramid.Count <= want && (pyramid[^1].W > 1 || pyramid[^1].H > 1)) pyramid.Add(Half(pyramid[^1]));
            ComposeAtlasLevel(request, pyramid[Math.Min(want, pyramid.Count - 1)], atlas.Map(level), (p, lw, lh));
            p += lw * lh * 4;
            if (lw == 1 && lh == 1) return p == request.Rgba.Length;
        }
    }

    public static Func<int, int, int, double> Bilinear(double[] layer, (int Width, int Height) src, (int Width, int Height) dst)
    {
        var (y0s, y1s, fys) = Axis(dst.Height, src.Height);
        var (x0s, x1s, fxs) = Axis(dst.Width, src.Width);
        return (x, y, c) =>
        {
            double a = layer[(y0s[y] * src.Width + x0s[x]) * 3 + c];
            double b = layer[(y0s[y] * src.Width + x1s[x]) * 3 + c];
            double cc = layer[(y1s[y] * src.Width + x0s[x]) * 3 + c];
            double d = layer[(y1s[y] * src.Width + x1s[x]) * 3 + c];
            return (a * (1 - fxs[x]) + b * fxs[x]) * (1 - fys[y]) + (cc * (1 - fxs[x]) + d * fxs[x]) * fys[y];
        };
    }

    public static double[]? AddLayer(in CubemapLayerInput input)
    {
        int w = input.Width, h = input.Height;
        int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
        var next = input.Downsample && (w > 1 || h > 1) ? new double[nw * nh * 3] : null;
        double weight = 0.25 * (w == 1 ? 2 : 1) * (h == 1 ? 2 : 1);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = input.Offset + (y * w + x) * 4;
            int n = next != null && x / 2 < nw && y / 2 < nh ? ((y / 2) * nw + x / 2) * 3 : -1;
            for (int c = 0; c < 3; c++)
            {
                double dl = input.Delta(x, y, c);
                input.OutBytes[o + c] = To8(input.Rgba[o + c] / 255.0 + dl);
                if (n >= 0) next![n + c] += dl * weight;
            }
            input.OutBytes[o + 3] = input.Rgba[o + 3];
        }
        return next;
    }

    public static string DiffuseHash(byte[] bytes, string stampTag)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(bytes);
        hash.AppendData(Encoding.ASCII.GetBytes(stampTag));
        return Sha256Hex.Hex(hash.GetHashAndReset(), 8);
    }

    private static void ComposeAtlasLevel(in CubemapAtlasLayerInput request, (double[] Px, int W, int H) pyr, PaletteAtlas.LevelMap map, (int Start, int Lw, int Lh) dst)
    {
        bool clamp = request.Clamp;
        var rgba = request.Rgba;
        var outBytes = request.OutBytes;
        Parallel.For(0, dst.Lw * dst.Lh, i =>
        {
            int o = dst.Start + i * 4;
            var (u, v) = map.SourceUv(i);
            var (x0, x1, fx) = Tap(u, pyr.W, clamp);
            var (y0, y1, fy) = Tap(v, pyr.H, clamp);
            for (int c = 0; c < 3; c++)
            {
                double top = pyr.Px[(y0 * pyr.W + x0) * 3 + c] * (1 - fx) + pyr.Px[(y0 * pyr.W + x1) * 3 + c] * fx;
                double bottom = pyr.Px[(y1 * pyr.W + x0) * 3 + c] * (1 - fx) + pyr.Px[(y1 * pyr.W + x1) * 3 + c] * fx;
                outBytes[o + c] = To8(rgba[o + c] / 255.0 + top * (1 - fy) + bottom * fy);
            }
            outBytes[o + 3] = rgba[o + 3];
        });
    }

    private static (int, int, double) Tap(double t, int n, bool clamp)
    {
        double s = double.IsFinite(t) ? t * n - 0.5 : 0, f = Math.Floor(s);
        if (clamp) return ((int)Math.Clamp(f, 0, n - 1), (int)Math.Clamp(f + 1, 0, n - 1), Math.Clamp(s - f, 0, 1));
        int i = (int)(f - n * Math.Floor(f / n));
        return (i, i + 1 == n ? 0 : i + 1, s - f);
    }

    private static (double[] Px, int W, int H) Half((double[] Px, int W, int H) level)
    {
        var (px, w, h) = level;
        int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
        var half = new double[nw * nh * 3];
        for (int y = 0; y < nh; y++) HalfRow(px, half, (w, h, nw, y));
        return (half, nw, nh);
    }

    private static void HalfRow(double[] px, double[] half, (int W, int H, int Nw, int Y) g)
    {
        int ya = Math.Min(2 * g.Y, g.H - 1) * g.W, yb = Math.Min(2 * g.Y + 1, g.H - 1) * g.W;
        for (int x = 0; x < g.Nw; x++)
        {
            int xa = Math.Min(2 * x, g.W - 1), xb = Math.Min(2 * x + 1, g.W - 1);
            for (int c = 0; c < 3; c++)
                half[(g.Y * g.Nw + x) * 3 + c] = 0.25 * (px[(ya + xa) * 3 + c] + px[(ya + xb) * 3 + c] + px[(yb + xa) * 3 + c] + px[(yb + xb) * 3 + c]);
        }
    }

    private static (int[] I0, int[] I1, double[] F) Axis(int n, int sn)
    {
        var i0 = new int[n];
        var i1 = new int[n];
        var f = new double[n];
        for (int i = 0; i < n; i++)
        {
            double p = (i + 0.5) * sn / n - 0.5, fl = Math.Floor(p);
            int lower = (int)fl;
            i0[i] = Math.Clamp(lower, 0, sn - 1);
            i1[i] = Math.Clamp(lower + 1, 0, sn - 1);
            f[i] = Math.Clamp(p - fl, 0.0, 1.0);
        }
        return (i0, i1, f);
    }

    private static byte To8(double v) => (byte)Math.Clamp(Math.Round(v * 255.0, MidpointRounding.ToEven), 0, 255);
}
