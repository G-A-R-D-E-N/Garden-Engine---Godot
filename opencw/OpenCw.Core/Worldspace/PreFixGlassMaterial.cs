namespace OpenCommonwealth.Services.Worldspace;

/// <summary>
/// Identifies pre-fix compiled Fallout 4 falloff window and door glass materials
/// baked with <c>openpbr_alpha_blend*.gdshader</c> and an opaque near-black utility
/// texture so they can be upgraded at runtime to thin-walled OpenPBR transmission.
/// </summary>
public static class PreFixGlassMaterial
{
    public const string AlphaBlendToken = "openpbr_alpha_blend";
    public const string TransmissionToken = "openpbr_transmission";
    public const string TransmissionBasePath = "res://shaders/openpbr/openpbr_transmission";
    public const string CubeTextureMetaKey = "cube_texture_path";
    public const string EnvMapScaleMetaKey = "env_map_scale";
    public const float DefaultClearTransmissionWeight = 0.88f;
    public const float DefaultIor = 1.5f;

    /// <summary>
    /// Returns true when a compiled shader material matches the pre-fix falloff
    /// glass bake (opaque utility base texture or untextured surface with cubemap
    /// metadata on an <c>openpbr_alpha_blend*</c> shader and no glass metadata tag yet).
    /// </summary>
    public static bool IsPreFixFalloffGlass(
        string? shaderPath,
        bool usesBaseColorTexture,
        string? baseColorTexturePath,
        string? cubeTexturePath,
        float geometryOpacity,
        bool useVertexAlpha,
        bool alreadyGlass)
    {
        if (alreadyGlass || useVertexAlpha)
            return false;
        if (geometryOpacity < 0.99f)
            return false;
        if (!IsAlphaBlendShader(shaderPath))
            return false;
        if (string.IsNullOrWhiteSpace(cubeTexturePath))
            return false;
        return !usesBaseColorTexture || IsOpaqueBlackUtilityTexture(baseColorTexturePath);
    }

    /// <summary>
    /// Returns true when a compiled window surface is a pre-fix untextured
    /// <c>openpbr_alpha_blend*</c> glow sheet baked with full opacity and no vertex
    /// alpha, which renders as an opaque white sheet blocking the view through
    /// cleared window glass.
    /// </summary>
    public static bool IsOpaqueWindowGlowBlocker(
        string? shaderPath,
        bool usesBaseColorTexture,
        bool useVertexAlpha,
        float geometryOpacity,
        string? cubeTexturePath,
        string? surfaceName,
        string? scenePath)
    {
        if (usesBaseColorTexture || useVertexAlpha || geometryOpacity < 0.99f)
            return false;
        if (!string.IsNullOrWhiteSpace(cubeTexturePath))
            return false;
        if (!IsAlphaBlendShader(shaderPath))
            return false;
        if (!string.IsNullOrEmpty(surfaceName)
            && surfaceName.StartsWith("WindowGlow", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return !string.IsNullOrEmpty(scenePath)
            && scenePath.Contains("window", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(surfaceName)
            && surfaceName.EndsWith(":31", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAlphaBlendShader(string? shaderPath)
    {
        if (string.IsNullOrWhiteSpace(shaderPath))
            return false;
        if (shaderPath.Contains(TransmissionToken, StringComparison.OrdinalIgnoreCase))
            return false;
        return shaderPath.Contains(AlphaBlendToken, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsOpaqueBlackUtilityTexture(string? texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
            return false;
        string normalized = texturePath.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        int dot = file.LastIndexOf('.');
        if (dot > 0)
            file = file[..dot];
        return string.Equals(file, "colorgrey35-naturalblack-utility", StringComparison.OrdinalIgnoreCase)
            || (file.StartsWith("colorgrey", StringComparison.OrdinalIgnoreCase)
                && file.Contains("black-utility", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Maps an <c>openpbr_alpha_blend*</c> shader path to its matching
    /// <c>openpbr_transmission*</c> variant, preserving double-sided and emissive flags.
    /// </summary>
    public static string? TransmissionShaderPathFor(string? alphaBlendShaderPath)
    {
        if (!IsAlphaBlendShader(alphaBlendShaderPath))
            return null;
        string path = alphaBlendShaderPath!;
        bool doubleSided = path.Contains("_double_sided", StringComparison.OrdinalIgnoreCase);
        bool emissive = path.Contains("_emissive", StringComparison.OrdinalIgnoreCase);
        return TransmissionBasePath
            + (doubleSided ? "_double_sided" : string.Empty)
            + (emissive ? "_emissive" : string.Empty)
            + ".gdshader";
    }
}
