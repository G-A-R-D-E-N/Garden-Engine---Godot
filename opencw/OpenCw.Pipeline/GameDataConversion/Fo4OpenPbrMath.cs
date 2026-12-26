using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Materials.OpenPbr.Packing;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

public readonly record struct Fo4SpecularTexel(float Weight, float ColorR, float ColorG, float ColorB);

public sealed record Fo4OpenPbrSlotImages(
    int Width,
    int Height,
    float[] Rmos,
    float[] SpecularColorIor);

public sealed record Fo4PackedSpecular(OpenPbrSpecularPacking Packing, int Width, int Height, float[] Roughness, float[]? ColorIor);

public enum Fo4CubeScaleMode
{
    Substance,
    Literal,
    Legacy,
}

public enum Fo4SpecularRule
{
    Cube,
    NonCube,
    None,
}

public readonly record struct Fo4SpecularOptions(Fo4CubeScaleMode CubeScale, float NonCubeIor, bool NonCubeCapped = true)
{
    public static Fo4SpecularOptions Default => new(Fo4CubeScaleMode.Substance, Fo4OpenPbrMath.StandardSpecularIor);

    public string Marker => "-" + CubeScale.ToString().ToLowerInvariant() + "cube" + (NonCubeIor == Fo4OpenPbrMath.StandardSpecularIor
        ? ""
        : "-noncubeior" + NonCubeIor.ToString(CultureInfo.InvariantCulture)) + (NonCubeCapped ? "" : "-noncubefull");

    public static bool? ParseNonCubeWeight(string? value) => value?.ToLowerInvariant() switch
    {
        null or "capped" => true,
        "full" => false,
        _ => null,
    };

    public static Fo4CubeScaleMode? ParseCubeScale(string? value) => value?.ToLowerInvariant() switch
    {
        null or "substance" => Fo4CubeScaleMode.Substance,
        "literal" => Fo4CubeScaleMode.Literal,
        "legacy" => Fo4CubeScaleMode.Legacy,
        _ => null,
    };

    public static float? ParseNonCubeIor(string? value)
    {
        if (value == null) return Fo4OpenPbrMath.StandardSpecularIor;
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float ior)) return null;
        return ior == Fo4OpenPbrMath.CubeSpecularIor ? Fo4OpenPbrMath.CubeSpecularIor
            : ior == Fo4OpenPbrMath.StandardSpecularIor ? Fo4OpenPbrMath.StandardSpecularIor
            : null;
    }
}

public readonly record struct Fo4GlowTint(float R, float G, float B, float Peak);

public readonly record struct Fo4SpecularLook(Fo4SpecularRule Rule, float Ior, float Weight, bool IndirectSpecularEnabled,
    bool SpecularAddsToDiffuse, float ColorScale = 1f);

public static class Fo4OpenPbrMath
{
    public const string MappingVersion = "fo4-openpbr-4";
    public const float CubeSpecularIor = 0f;
    public const float StandardSpecularIor = 1.5f;
    public const float SpecularIorAlpha = 0f;
    public const float MaxSpecularWeight = 4096f;
    public const float MaxLiteralPeak = 64f;
    public const float LegacyMaxCubeScale = 2f;
    public const float SubstanceMaxCubeWeight = 1f;

    private static readonly float[] SrgbByteToLinear = ByteTable(v => PackedMipChain.SrgbToLinear(v));
    private static readonly float[] LinearByteToSrgb = ByteTable(v => PackedMipChain.LinearToSrgb(v));

    public static Fo4SpecularLook SpecularLook(Fo4MaterialDef def, bool pairBound, bool tinted, float cubeScale,
        Fo4SpecularOptions options, out bool weightClamped, bool diffuseBaked = true)
    {
        weightClamped = false;
        bool cube = pairBound && tinted;
        bool substance = cube && options.CubeScale == Fo4CubeScaleMode.Substance;
        float weight = pairBound
            ? SpecularWeight(cube && !substance ? cubeScale : 1f, def.SpecularStrength, def.SpecularEnabled, out weightClamped)
            : 0f;
        float restore = substance && float.IsFinite(cubeScale) && cubeScale > 1f ? Math.Min(cubeScale, MaxLiteralPeak) : 1f;
        if (substance) weight = Math.Min(weight, SubstanceMaxCubeWeight) * restore;
        else if (!cube && options.NonCubeCapped) weight = Math.Min(weight, SubstanceMaxCubeWeight);
        if (!(weight > 0f))
            return new Fo4SpecularLook(Fo4SpecularRule.None, StandardSpecularIor, 0f, IndirectSpecularEnabled: true,
                SpecularAddsToDiffuse: false);
        return cube
            ? new Fo4SpecularLook(Fo4SpecularRule.Cube, CubeSpecularIor, weight, def.EnvMapEnabled, SpecularAddsToDiffuse: !substance || !diffuseBaked,
                ColorScale: restore)
            : new Fo4SpecularLook(Fo4SpecularRule.NonCube, options.NonCubeIor, weight, IndirectSpecularEnabled: true,
                SpecularAddsToDiffuse: false);
    }

    public static float SrgbEncode(float linear)
        => Srgb.FromLinear(linear);

    public static float Luminance(float linearR, float linearG, float linearB)
        => Rec709.Luma(linearR, linearG, linearB);

    public static float SoftLightingRolloff(float rolloff) => float.IsNaN(rolloff) ? 0f : Math.Max(rolloff, 0f);

    public static float SoftLight(float diffuse, float tint, float alpha)
    {
        double b = diffuse, s = tint;
        double r = s < 0.5 ? 2 * b * s + b * b * (1 - 2 * s) : 2 * b * (1 - s) + Math.Sqrt(b) * (2 * s - 1);
        return (float)(b + (r - b) * alpha);
    }

    public static float BackLightingWeight(float power) => float.IsNaN(power) ? 0f : Math.Clamp(power, 0f, 1f);

    public static float RimPower(float power) => float.IsFinite(power) && power > 0f ? Math.Clamp(power, 0f, 64f) : 0f;

    public static float Roughness(float smoothness, float gloss)
        => 1f - Math.Clamp(smoothness, 0f, 1f) * Math.Clamp(gloss, 0f, 1f);

    public static float CubeScale(float peak, Fo4CubeScaleMode mode, out bool clamped, float ownPeak = float.NaN)
    {
        clamped = false;
        if (mode == Fo4CubeScaleMode.Substance)
        {
            if (!(ownPeak >= 1f) || !(peak > ownPeak)) return 1f;
            clamped = peak / ownPeak > MaxLiteralPeak;
            return Math.Min(peak / ownPeak, MaxLiteralPeak);
        }
        bool legacy = mode == Fo4CubeScaleMode.Legacy;
        float p = Math.Clamp(float.IsNaN(peak) ? 1f : peak, 0f, legacy ? LegacyMaxCubeScale : MaxLiteralPeak);
        clamped = p != peak;
        return legacy ? p : p * p;
    }

    public static float SpecularWeight(float cubeScale, float specularMult, bool specularEnabled, out bool clamped)
    {
        clamped = false;
        if (!specularEnabled) return 0f;
        float scale = float.IsNaN(cubeScale) ? 0f : Math.Clamp(cubeScale, 0f, MaxSpecularWeight);
        float mult = float.IsNaN(specularMult) ? 0f : Math.Clamp(specularMult, 0f, MaxSpecularWeight);
        float weight = Math.Min(scale * mult, MaxSpecularWeight);
        clamped = weight != cubeScale * specularMult;
        return weight;
    }

    public static Fo4SpecularTexel SplitSpecular(byte spec, (byte R, byte G, byte B)? tint)
    {
        if (tint is not { } t)
        {
            float grey = LinearByteToSrgb[spec];
            return new Fo4SpecularTexel(spec / 255f, grey, grey, grey);
        }
        float y = Luminance(SrgbByteToLinear[t.R], SrgbByteToLinear[t.G], SrgbByteToLinear[t.B]);
        return new Fo4SpecularTexel(y, t.R / 255f, t.G / 255f, t.B / 255f);
    }

    public static Fo4OpenPbrSlotImages BuildSlots(byte[] smoothSpecRgba8, int width, int height, float smoothness,
        byte[]? specTintRgb8 = null)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        int count = width * height;
        if (smoothSpecRgba8.Length != count * 4)
            throw new ArgumentException($"_s pixels are {smoothSpecRgba8.Length} bytes, expected {count * 4} (RGBA8 {width}x{height})", nameof(smoothSpecRgba8));
        if (specTintRgb8 != null && specTintRgb8.Length != count * 3)
            throw new ArgumentException($"spectint pixels are {specTintRgb8.Length} bytes, expected {count * 3} (RGB8 {width}x{height})", nameof(specTintRgb8));

        var rmos = new float[count * 4];
        var spec = new float[count * 4];
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            (byte, byte, byte)? tint = specTintRgb8 == null
                ? null
                : (specTintRgb8[i * 3], specTintRgb8[i * 3 + 1], specTintRgb8[i * 3 + 2]);
            var texel = SplitSpecular(smoothSpecRgba8[p], tint);
            rmos[p] = Roughness(smoothness, smoothSpecRgba8[p + 1] / 255f);
            rmos[p + 1] = 0f;
            rmos[p + 2] = 1f;
            rmos[p + 3] = texel.Weight;
            spec[p] = texel.ColorR;
            spec[p + 1] = texel.ColorG;
            spec[p + 2] = texel.ColorB;
            spec[p + 3] = SpecularIorAlpha;
        }
        return new Fo4OpenPbrSlotImages(width, height, rmos, spec);
    }

    public static Fo4PackedSpecular PackSpecular(Fo4OpenPbrSlotImages slots)
    {
        int count = slots.Width * slots.Height;
        bool grey = IsGrey(slots.SpecularColorIor, count);
        var roughness = new float[count * 4];
        for (int i = 0; i < count; i++)
        {
            int p = i * 4;
            roughness[p] = slots.Rmos[p];
            roughness[p + 1] = grey ? slots.Rmos[p + 3] : 0f;
            roughness[p + 3] = 1f;
        }
        return grey
            ? new Fo4PackedSpecular(OpenPbrSpecularPacking.RoughnessWeight, slots.Width, slots.Height, roughness, null)
            : new Fo4PackedSpecular(OpenPbrSpecularPacking.Roughness, slots.Width, slots.Height, roughness, slots.SpecularColorIor);
    }

    private static bool IsGrey(float[] spec, int count)
    {
        for (int i = 0; i < count; i++)
            if (spec[i * 4] != spec[i * 4 + 1] || spec[i * 4] != spec[i * 4 + 2]) return false;
        return true;
    }

    public static string PackedKey(float[] rgba, int width, int height, int channels)
    {
        var bytes = new byte[width * height * channels * sizeof(float)];
        for (int i = 0; i < width * height; i++)
            for (int c = 0; c < channels; c++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan((i * channels + c) * sizeof(float)), rgba[i * 4 + c]);
        return ContentKey(bytes, width, height, channels);
    }

    public static string SlotKey(byte[] smoothSpecRgba8, int width, int height, float smoothness,
        byte[]? specTintRgb8 = null, float specTintPeak = 1f)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(MappingVersion));
        AppendInt(hash, width);
        AppendInt(hash, height);
        AppendFloat(hash, Math.Clamp(smoothness, 0f, 1f));
        hash.AppendData(smoothSpecRgba8);
        AppendInt(hash, specTintRgb8 == null ? 0 : 1);
        if (specTintRgb8 != null)
        {
            AppendFloat(hash, CubeScale(specTintPeak, Fo4CubeScaleMode.Legacy, out _));
            hash.AppendData(specTintRgb8);
        }
        return Hex16(hash.GetHashAndReset());
    }

    public static Fo4GlowTint? GlowTint(Fo4MaterialDef def)
    {
        if (!def.EmitEnabled || def.ExternalEmittance || def.GlowPath == null) return null;
        float r = ColorLinear(def.EmissiveColor, 0), g = ColorLinear(def.EmissiveColor, 1), b = ColorLinear(def.EmissiveColor, 2);
        float peak = Math.Max(r, Math.Max(g, b));
        if (!(peak > 0f) || !float.IsFinite(peak)) return null;
        var tint = new Fo4GlowTint(r / peak, g / peak, b / peak, peak);
        return tint.R == 1f && tint.G == 1f && tint.B == 1f ? null : tint;
    }

    public static float[] TintGlow(byte[] glowRgba8, Fo4GlowTint tint)
    {
        var rgba = new float[glowRgba8.Length];
        for (int p = 0; p + 3 < glowRgba8.Length; p += 4)
        {
            rgba[p] = SrgbEncode(SrgbByteToLinear[glowRgba8[p]] * tint.R);
            rgba[p + 1] = SrgbEncode(SrgbByteToLinear[glowRgba8[p + 1]] * tint.G);
            rgba[p + 2] = SrgbEncode(SrgbByteToLinear[glowRgba8[p + 2]] * tint.B);
            rgba[p + 3] = 1f;
        }
        return rgba;
    }

    public static int[] GlowTintKey(Fo4GlowTint? tint) => tint is { } t
        ? new[] { BitConverter.SingleToInt32Bits(t.R), BitConverter.SingleToInt32Bits(t.G), BitConverter.SingleToInt32Bits(t.B) }
        : Array.Empty<int>();

    private static float ColorLinear(float[] color, int channel)
        => channel < color.Length && float.IsFinite(color[channel]) ? PackedMipChain.SrgbToLinear(Math.Max(color[channel], 0f)) : 0f;

    public static bool HasTranslucentAlpha(byte[] rgba8)
    {
        for (int i = 3; i < rgba8.Length; i += 4)
            if (rgba8[i] != 255) return true;
        return false;
    }

    public static float[]? HazeRetroMask(byte[] rgba8, int width = 0, IReadOnlyList<(int Row0, int Row1, int Col0, int Col1)>? nonSheeting = null)
    {
        int texels = rgba8.Length / 4;
        var outside = new bool[texels];
        Array.Fill(outside, true);
        if (nonSheeting is { Count: > 0 } && width > 0)
        {
            int height = texels / width;
            foreach (var (row0, row1, col0, col1) in nonSheeting)
                for (int y = Math.Max(row0, 0); y < Math.Min(row1, height); y++)
                    for (int x = Math.Max(col0, 0); x < Math.Min(col1, width); x++)
                        outside[y * width + x] = false;
        }
        int min = 255, max = 0, maxOutside = 0;
        for (int i = 0; i < texels; i++)
        {
            int r = rgba8[i * 4];
            min = Math.Min(min, r);
            max = Math.Max(max, r);
            if (outside[i]) maxOutside = Math.Max(maxOutside, r);
        }
        if (max == 0 || min == max) return null;
        var mask = new float[rgba8.Length];
        for (int i = 0; i < texels; i++)
        {
            int r = rgba8[i * 4];
            mask[i * 4] = r / (float)max;
            mask[i * 4 + 1] = 1f;
            mask[i * 4 + 2] = outside[i] && maxOutside > 0 ? r / (float)maxOutside : 0f;
            mask[i * 4 + 3] = 1f;
        }
        return mask;
    }

    public static (int Row0, int Row1, int Col0, int Col1)[] TexelBoxes(IReadOnlyList<NonSheetingBox> boxes, int width, int height)
    {
        var texelBoxes = new (int, int, int, int)[boxes.Count];
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            texelBoxes[i] = ((int)MathF.Round(b.Row0 * height), (int)MathF.Round(b.Row1 * height),
                (int)MathF.Round(b.Col0 * width), (int)MathF.Round(b.Col1 * width));
        }
        return texelBoxes;
    }

    public static string ContentKey(byte[] bytes, params int[] header)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(MappingVersion));
        foreach (int v in header) AppendInt(hash, v);
        hash.AppendData(bytes);
        return Hex16(hash.GetHashAndReset());
    }

    private static float[] ByteTable(Func<float, float> map)
    {
        var table = new float[256];
        for (int i = 0; i < 256; i++) table[i] = map(i / 255f);
        return table;
    }

    private static void AppendInt(IncrementalHash hash, int value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, value);
        hash.AppendData(b);
    }

    private static void AppendFloat(IncrementalHash hash, float value)
        => AppendInt(hash, BitConverter.SingleToInt32Bits(value));

    private static string Hex16(byte[] digest) => Sha256Hex.Hex(digest, 8);
}
