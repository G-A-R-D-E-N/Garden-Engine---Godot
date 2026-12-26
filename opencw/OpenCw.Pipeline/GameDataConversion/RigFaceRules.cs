using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Materials;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class RigFaceRules
{
    public const float MaxHeadHairAlphaThreshold = 0.18f;
    public const string HeadHairLayerMeta = "fo4_head_hair_layer";
    public const string HeadHairStrip = "strip";
    public const string HeadHairCard = "card";

    private const uint F4SF2DoubleSided = 1u << 4;

    private static readonly string[] FacialHairTokens =
        ["Beard", "Mustache", "Moustache", "FacialHair", "Goatee", "Sideburn", "Stubble", "Lash"];

    public static bool IsFacialHairName(string? name) =>
        name is not null && (HairMeshClassifier.IsBrow(name)
            || FacialHairTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)));

    public static bool IsHeadHairName(string? name) =>
        name is not null && name.Contains("Hair", StringComparison.OrdinalIgnoreCase)
        && !IsFacialHairName(name);

    public static float? HairRemap(ColorForm? hair) =>
        hair is { IsRemappingIndex: true } && float.IsFinite(hair.RemappingIndex) ? Math.Clamp(hair.RemappingIndex, 0f, 1f) : null;

    public static void ApplyHairRemap(JObject shape, float? hairRemap)
    {
        if (shape["lighting"] is not JObject lighting || !IsHeadHairName((string?)shape["name"])) return;
        if (hairRemap is { } remap) shape["colorRemappingIndex"] = remap;
        uint f2 = (uint?)lighting["shaderFlags2"] ?? 0u;
        lighting["shaderFlags2"] = f2 | F4SF2DoubleSided;
        int maxThresholdByte = (int)MathF.Round(MaxHeadHairAlphaThreshold * 255f);
        if (shape["alpha"] is JObject alpha && ((bool?)alpha["test"] ?? false)
            && (int?)alpha["threshold"] is { } threshold && threshold > maxThresholdByte)
            alpha["threshold"] = maxThresholdByte;
    }

    public static void ClampHeadHair(Fo4MaterialDef def)
    {
        if (!IsHeadHairName(def.ShapeName)) return;
        def.TwoSided = true;
        if (def.AlphaMode == Fo4AlphaMode.Test && def.AlphaThreshold > MaxHeadHairAlphaThreshold)
            def.AlphaThreshold = MaxHeadHairAlphaThreshold;
    }

    public static string? HeadHairLayer(Fo4MaterialDef def)
    {
        if (def.ShaderType != Fo4MaterialDef.ShaderTypeHairTint || !IsHeadHairName(def.ShapeName)) return null;
        return def.AlphaMode switch
        {
            Fo4AlphaMode.Blend => HeadHairStrip,
            Fo4AlphaMode.Test => HeadHairCard,
            _ => null,
        };
    }

    public static bool IsPreTintedFace(string? albedoPath) =>
        !string.IsNullOrWhiteSpace(albedoPath)
        && albedoPath.Contains("facecustomization", StringComparison.OrdinalIgnoreCase);

    public static bool IsPaletteHeadHair(Fo4MaterialDef def) =>
        def.GrayscaleToPalette && !string.IsNullOrWhiteSpace(def.PalettePath) && IsHeadHairName(def.ShapeName);

    public static float[]? ApplySkinTintAlpha(float[]? tint, float? materialAlpha)
    {
        if (tint == null || tint.Length < 3) return tint;
        if (materialAlpha is not { } alpha || !float.IsFinite(alpha) || alpha <= 0f || alpha >= 1f) return tint;
        float baseAlpha = tint.Length > 3 && float.IsFinite(tint[3]) ? Math.Clamp(tint[3], 0f, 1f) : 1f;
        return new[] { tint[0], tint[1], tint[2], baseAlpha * Math.Clamp(alpha, 0f, 1f) };
    }

    public static float[]? PieceTint(Fo4MaterialDef def, float[]? skinTint, float[]? hairTint, float[]? facialHairTint) =>
        def.ShaderType == MaterialResolver.ShaderTypeSkinTint ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha) ?? def.SkinTintColor
        : def.ShaderType == MaterialResolver.ShaderTypeFace && !IsPreTintedFace(def.AlbedoPath) ? ApplySkinTintAlpha(skinTint, def.SkinTintAlpha)
        : def.ShaderType == MaterialResolver.ShaderTypeHairTint && !IsPaletteHeadHair(def)
            ? (IsFacialHairName(def.ShapeName) ? facialHairTint ?? hairTint ?? def.HairTintColor : hairTint ?? def.HairTintColor)
            : null;

    public static IReadOnlyList<FaceTintLayer>? PieceFaceTintLayers(Fo4MaterialDef def, IReadOnlyList<FaceTintLayer>? layers) =>
        def.ShaderType == MaterialResolver.ShaderTypeFace && !IsPreTintedFace(def.AlbedoPath) && layers is { Count: > 0 }
            ? layers
            : null;

    public static Dictionary<string, float[]> HairTintsByShape(byte[] nifBytes)
    {
        var nif = NifFile.FromBytes(nifBytes);
        var result = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var shape in nif.Shapes)
        {
            if (shape.ShaderReference < 0) continue;
            NifLightingShaderInfo info;
            try { info = nif.ReadLightingShader(shape.ShaderReference); }
            catch (RadicleException) { continue; }
            if (info.HairTint is { Length: 3 } tint && tint.Any(c => c > 0f)) result[shape.Name] = tint;
        }
        return result;
    }

    public static void ApplyNifHairTint(JObject shape, IReadOnlyDictionary<string, float[]> tints)
    {
        if (shape["name"] is not { } name || !tints.TryGetValue((string)name!, out var tint) || shape["lighting"] is not JObject lighting) return;
        lighting["shaderType"] = MaterialResolver.ShaderTypeHairTint;
        lighting["hairTintColor"] = new JArray(tint);
    }

    public static void ApplyTextureSet(Fo4MaterialDef def, ResolvedHeadPartTextures set)
    {
        if (def.IsEffect || def.GrayscaleToPalette) return;
        def.AlbedoPath = Pick(set.Diffuse, def.AlbedoPath);
        def.NormalPath = Pick(set.Normal, def.NormalPath);
    }

    private static string? Pick(string? set, string? own) =>
        set == null || own != null && MeshesStageSupport.TextureVirtualPath(set) == MeshesStageSupport.TextureVirtualPath(own) ? own : set;
}
