using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services.Materials;

public static partial class MaterialResolver
{
    public const uint F4SF1_VERTEX_ALPHA = 1u << 3;
    public const uint F4SF1_GREYSCALE_TO_PALETTE_COLOR = 1u << 4;
    public const uint F4SF1_GREYSCALE_TO_PALETTE_ALPHA = 1u << 5;
    public const uint F4SF1_USE_FALLOFF = 1u << 6;
    private const uint EffectEnvMapFlag = 1u << 7;
    public const uint F4SF1_DECAL = 1u << 26;
    public const uint F4SF1_SOFT_EFFECT = 1u << 30;
    public const uint F4SF2_ZBUFFER_WRITE = 1u << 0;
    public const uint F4SF2_DOUBLE_SIDED = 1u << 4;
    public const uint F4SF2_VERTEX_COLORS = 1u << 5;
    public const uint F4SF2_EFFECT_LIGHTING = 1u << 30;

    public const uint AlphaBlendSrcAlpha = 6;
    public const uint AlphaBlendInvSrcAlpha = 7;

    public static void ApplyAlpha(Fo4MaterialDef def, JObject? alpha)
    {
        if (alpha == null) return;
        var blend = (bool?)alpha["blend"] ?? false;
        var test = (bool?)alpha["test"] ?? false;
        if (blend)
        {
            def.AlphaMode = Fo4AlphaMode.Blend;
            def.BlendOp = BgsmMerge.BlendOp((uint?)alpha["srcBlend"] ?? AlphaBlendSrcAlpha,
                (uint?)alpha["dstBlend"] ?? AlphaBlendInvSrcAlpha);
        }
        else if (test)
        {
            def.AlphaMode = Fo4AlphaMode.Test;
        }

        def.AlphaThreshold = ((byte?)alpha["threshold"] ?? 128) / 255f;
    }

    public static void ApplyEffectNif(Fo4MaterialDef def, JObject? effect)
    {
        if (effect == null)
        {
            def.ZWrite = false;
            return;
        }
        var f1 = (uint?)effect["shaderFlags1"] ?? 0;
        var f2 = (uint?)effect["shaderFlags2"] ?? 0;
        def.TwoSided = (f2 & F4SF2_DOUBLE_SIDED) != 0;
        def.UseVertexColor = (f2 & F4SF2_VERTEX_COLORS) != 0;
        def.UseVertexAlpha = (f1 & F4SF1_VERTEX_ALPHA) != 0;
        def.ZWrite = (f2 & F4SF2_ZBUFFER_WRITE) != 0;
        def.EffectLighting = (f2 & F4SF2_EFFECT_LIGHTING) != 0;
        def.LightingInfluence = EffectLightingRule.InfluenceFromClampWord((uint?)effect["textureClampMode"] ?? EffectLightingRule.DefaultClampWord);
        def.EffectPaletteColor = (f1 & F4SF1_GREYSCALE_TO_PALETTE_COLOR) != 0;
        def.EffectPaletteAlpha = (f1 & F4SF1_GREYSCALE_TO_PALETTE_ALPHA) != 0;
        def.Decal = (f1 & F4SF1_DECAL) != 0;

        def.BaseColor = Floats(effect["baseColor"], def.BaseColor);
        def.BaseColorScale = (float?)effect["baseColorScale"] ?? 1f;
        def.UseFalloff = (f1 & F4SF1_USE_FALLOFF) != 0;
        def.FalloffStartAngle = (float?)effect["falloffStartAngle"] ?? 1f;
        def.FalloffStopAngle = (float?)effect["falloffStopAngle"] ?? 1f;
        def.FalloffStartOpacity = (float?)effect["falloffStartOpacity"] ?? 1f;
        def.FalloffStopOpacity = (float?)effect["falloffStopOpacity"] ?? 1f;
        def.SoftEnabled = (f1 & F4SF1_SOFT_EFFECT) != 0;
        def.SoftDepth = ((float?)effect["softFalloffDepth"] ?? 0f) / WorldScale.Fo4UnitsPerMeter;
        def.EmissiveColor = Floats(effect["emissiveColor"], def.EmissiveColor);
        def.EmissiveMultiple = (float?)effect["emissiveMultiple"] ?? 1f;
        def.UvOffset = Floats(effect["uvOffset"], def.UvOffset);
        def.UvScale = Floats(effect["uvScale"], def.UvScale);
        def.EnvMapEnabled = (f1 & EffectEnvMapFlag) != 0;
        def.EnvMapScale = (float?)effect["envMapScale"] ?? 0f;

        def.AlbedoPath ??= NullIfBlank((string?)effect["sourceTexture"]);
        def.NormalPath ??= NullIfBlank((string?)effect["normalTexture"]);
        def.GreyscalePath ??= NullIfBlank((string?)effect["greyscaleTexture"]);
        def.CubePath ??= NullIfBlank((string?)effect["envMapTexture"]);
        def.EnvMaskPath ??= NullIfBlank((string?)effect["envMaskTexture"]);
    }

    public static string? EffectMaterialPath(JObject? effect)
    {
        var path = (string?)effect?["materialName"];
        return string.IsNullOrWhiteSpace(path) ||
               !path!.EndsWith(".bgem", StringComparison.OrdinalIgnoreCase) &&
               !path.EndsWith(".bgsm", StringComparison.OrdinalIgnoreCase)
            ? null
            : path;
    }

    public static void ApplyEffectMaterial(Fo4MaterialDef def, object? resolved)
    {
        if (resolved is BgsmData lightingMaterial)
        {
            if (lightingMaterial.EnvironmentMappingEye is { } eye) def.EnvironmentMappingEye = eye;
            def.AlbedoPath ??= Clean(lightingMaterial.DiffuseTexture);
            def.GreyscalePath ??= Clean(lightingMaterial.GreyscaleTexture);
            def.CubePath ??= Clean(lightingMaterial.EnvmapTexture);
            def.NormalPath ??= Clean(lightingMaterial.NormalTexture);
            def.EffectPaletteColor = false;
            def.EffectPaletteAlpha = false;
            ApplyEffectHeader(def, lightingMaterial.Header);
            return;
        }
        if (resolved is not BgemData mat) return;

        def.AlbedoPath ??= Clean(mat.BaseTexture);
        def.GreyscalePath ??= Clean(mat.GrayscaleTexture);
        def.CubePath ??= Clean(mat.EnvmapTexture);
        def.NormalPath ??= Clean(mat.NormalTexture);
        def.EnvMaskPath ??= Clean(mat.EnvmapMaskTexture);

        def.BaseColor = new[] { mat.BaseColor[0], mat.BaseColor[1], mat.BaseColor[2], mat.Header.Alpha };
        def.BaseColorScale = mat.BaseColorScale;
        def.UseFalloff |= mat.FalloffEnabled;
        def.FalloffStartAngle = mat.FalloffStartAngle;
        def.FalloffStopAngle = mat.FalloffStopAngle;
        def.FalloffStartOpacity = mat.FalloffStartOpacity;
        def.FalloffStopOpacity = mat.FalloffStopOpacity;
        def.SoftEnabled = mat.SoftEnabled;
        def.SoftDepth = mat.SoftDepth / WorldScale.Fo4UnitsPerMeter;
        def.EffectLighting = mat.EffectLightingEnabled;
        def.LightingInfluence = EffectLightingRule.InfluenceFromBgem(mat.LightingInfluence);
        def.Decal = mat.Header.Decal;
        def.EffectPaletteColor = mat.Header.GrayscaleToPaletteColor;
        def.EffectPaletteAlpha = mat.GrayscaleToPaletteAlpha;
        ApplyEffectHeader(def, mat.Header);
    }

    private static void ApplyEffectHeader(Fo4MaterialDef def, MaterialHeader header)
    {
        def.TwoSided |= header.TwoSided;
        def.ZWrite = header.ZBufferWrite;
        if (header.EnvMapping is { } envMapping) def.EnvMapEnabled |= envMapping;
        if (header.EnvMappingMaskScale is { } envScale && envScale > 0f) def.EnvMapScale = envScale;
        BgsmMerge.UseMaterialAlphaMode(def, header);
    }

    private static string? Clean(string? s) => BgsmMerge.Clean(s);

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static float[] Floats(JToken? token, float[] fallback) =>
        token is JArray a && a.Count > 0 ? a.Select(v => (float)v!).ToArray() : fallback;
}
