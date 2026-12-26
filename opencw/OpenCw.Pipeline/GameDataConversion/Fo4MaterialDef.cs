namespace OpenCommonwealth.Services.Materials;

public enum Fo4AlphaMode
{
    Opaque,

    Test,
    Blend,
}

public enum Fo4BlendOp
{

    Mix,

    Add,

    Multiply,
}

public sealed class Fo4MaterialDef
{
    public const int ShaderTypeFace = 4;
    public const int ShaderTypeSkinTint = 5;
    public const int ShaderTypeHairTint = 6;

    public bool IsEffect { get; set; }

    public string? ShapeName { get; set; }

    public string? MaterialPath { get; set; }
    public string? AlbedoPath { get; set; }
    public string? NormalPath { get; set; }
    public string? WrinklesPath { get; set; }
    public string? SmoothSpecPath { get; set; }
    public string? GlowPath { get; set; }
    public string? GreyscalePath { get; set; }
    public string? CubePath { get; set; }
    public string? EnvMaskPath { get; set; }

    public bool GrayscaleToPalette { get; set; }
    public string? PalettePath { get; set; }
    public float PaletteScale { get; set; } = 1f;
    public string? PaletteMaterialPath { get; set; }
    public float PaletteVertexRed { get; set; } = 1f;
    public bool PaletteRedVaries { get; set; }
    public PaletteUvRows? PaletteUvRows { get; set; }
    public PaletteAtlas? PaletteAtlas { get; set; }
    public (float Colour, float Alpha)? EffectPaletteRows { get; set; }
    public bool IsHairPalette => ShaderType == ShaderTypeHairTint
        || (GrayscaleToPalette && IsHairPalettePath(PalettePath));
    public float PaletteRow => IsHairPalette ? PaletteScale : PaletteScale - (1f - PaletteVertexRed);

    private static bool IsHairPalettePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string normalized = path.Replace('\\', '/');
        if (normalized.Contains("/hair/", StringComparison.OrdinalIgnoreCase)) return true;
        int slash = normalized.LastIndexOf('/');
        string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        return file.StartsWith("hair", StringComparison.OrdinalIgnoreCase);
    }

    public float[] UvOffset { get; set; } = { 0f, 0f };
    public float[] UvScale { get; set; } = { 1f, 1f };
    public bool ClampUV { get; set; }

    public Fo4AlphaMode AlphaMode { get; set; } = Fo4AlphaMode.Opaque;
    public Fo4BlendOp BlendOp { get; set; } = Fo4BlendOp.Mix;

    public float AlphaThreshold { get; set; } = 0.5f;

    public float Alpha { get; set; } = 1f;

    public bool TwoSided { get; set; }
    public bool Decal { get; set; }
    public bool DepthBias { get; set; }
    public bool ZWrite { get; set; } = true;
    public bool CastShadows { get; set; } = true;
    public bool ModelSpaceNormals { get; set; }
    public int ShaderType { get; set; }
    public float[]? SkinTintColor { get; set; }
    public float? SkinTintAlpha { get; set; }
    public float[]? HairTintColor { get; set; }

    public bool UseVertexColor { get; set; }
    public bool UseVertexAlpha { get; set; }

    public float[] EmissiveColor { get; set; } = { 0f, 0f, 0f };
    public float EmissiveMultiple { get; set; }
    public bool EmitEnabled { get; set; }
    public bool GlowMap { get; set; }
    public bool ExternalEmittance { get; set; }

    public float Smoothness { get; set; } = 0.5f;
    public float[] SpecularColor { get; set; } = { 1f, 1f, 1f };
    public float SpecularStrength { get; set; } = 1f;
    public bool SpecularEnabled { get; set; } = true;
    public float FresnelPower { get; set; } = 5f;
    public float EnvMapScale { get; set; }
    public bool EnvMapEnabled { get; set; }
    public bool EnvironmentMappingEye { get; set; }
    public float? BgsmEnvGain { get; set; }

    public bool Translucent { get; set; }
    public float[] SubsurfaceColor { get; set; } = { 1f, 1f, 1f };
    public float TransmissiveScale { get; set; } = 1f;
    public float BacklightPower { get; set; }
    public float RimPower { get; set; }
    public float? SoftLightingRolloff { get; set; }
    public float BackLightingPower { get; set; }

    public float[] BaseColor { get; set; } = { 1f, 1f, 1f, 1f };
    public float BaseColorScale { get; set; } = 1f;
    public bool UseFalloff { get; set; }
    public float FalloffStartAngle { get; set; } = 1f;
    public float FalloffStopAngle { get; set; } = 1f;
    public float FalloffStartOpacity { get; set; } = 1f;
    public float FalloffStopOpacity { get; set; } = 1f;
    public float SoftDepth { get; set; }
    public bool SoftEnabled { get; set; }
    public bool EffectLighting { get; set; }
    public float LightingInfluence { get; set; }
    public float EffectLightInfluence => EffectLighting || Decal ? Math.Clamp(LightingInfluence, 0f, 1f) : 0f;
    public bool EffectLightFacing => BlendOp != Fo4BlendOp.Add && !SoftEnabled;
    public bool EffectPaletteColor { get; set; }
    public bool EffectPaletteAlpha { get; set; }

    public Fo4MaterialDef Clone() => (Fo4MaterialDef)MemberwiseClone();
}

public static class Fo4HiddenShapeRules
{
    public const uint RefractionShaderFlag1 = 1u << 15;

    public static bool DrawsNothing(Fo4MaterialDef def) =>
        !def.IsEffect && string.IsNullOrWhiteSpace(def.AlbedoPath) && IsOverlay(def);

    public static bool IsOverlay(Fo4MaterialDef def) =>
        def.Decal || def.DepthBias || def.UseVertexAlpha || def.AlphaMode != Fo4AlphaMode.Opaque;

    public static bool IsMultiplyBlend(Fo4MaterialDef def) =>
        def.AlphaMode == Fo4AlphaMode.Blend && def.BlendOp == Fo4BlendOp.Multiply;

    public static int Classify(bool isEffect, bool isLighting, uint shaderFlags1, Fo4MaterialDef? def)
    {
        if (isEffect)
            return (shaderFlags1 & RefractionShaderFlag1) != 0 ? 3 : 0;
        if (!isLighting)
            return 1;
        if (def == null) return 0;
        if (def.AlphaMode == Fo4AlphaMode.Opaque && def.Alpha <= 0f) return 2;
        if ((shaderFlags1 & RefractionShaderFlag1) != 0) return 3;
        if (DrawsNothing(def)) return 5;
        return IsMultiplyBlend(def) ? 4 : 0;
    }
}

public enum ShadowlessReason
{
    None,
    Decal,
    Emissive,
    Blend,
    Effect,
}

public static class ShadowCasting
{
    public const string MeshMetaKey = "fo4_cast_shadows";

    public static ShadowlessReason Shadowless(Fo4MaterialDef def)
    {
        if (def.IsEffect)
        {
            if (EffectShader.WritesDepth(def)) return ShadowlessReason.Effect;
            return def.AlphaMode == Fo4AlphaMode.Blend ? ShadowlessReason.Blend : ShadowlessReason.None;
        }
        if (def.CastShadows) return ShadowlessReason.None;
        if (def.Decal || def.DepthBias) return ShadowlessReason.Decal;
        if (Emits(def)) return ShadowlessReason.Emissive;
        return def.AlphaMode == Fo4AlphaMode.Blend ? ShadowlessReason.Blend : ShadowlessReason.None;
    }

    public static bool Casts(Fo4MaterialDef def) => def.PaletteAtlas != null || Shadowless(def) == ShadowlessReason.None;

    private static bool Emits(Fo4MaterialDef def)
        => def.EmitEnabled && def.EmissiveMultiple > 0f && (def.ExternalEmittance || def.EmissiveColor.Take(3).Any(c => c > 0f));
}
