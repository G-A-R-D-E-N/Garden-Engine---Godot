using Newtonsoft.Json.Linq;

namespace OpenCommonwealth.Services.Materials;

public static partial class MaterialResolver
{

    private const int SlotAlbedo = 0;
    private const int SlotNormal = 1;
    private const int SlotGlow = 2;
    private const int SlotGreyscale = 3;
    private const int SlotCube = 4;
    private const int SlotEnvMask = 5;
    private const int SlotSmoothSpec = 7;

    public const uint F4SF1_SPECULAR = 1u << 0;
    public const uint F4SF1_ENVIRONMENT_MAPPING = 1u << 7;
    public const uint F4SF1_CAST_SHADOWS = 1u << 9;
    public const uint F4SF1_MODEL_SPACE_NORMALS = 1u << 12;
    public const uint F4SF1_HAIR = 1u << 18;
    public const int ShaderTypeFace = Fo4MaterialDef.ShaderTypeFace;
    public const int ShaderTypeSkinTint = Fo4MaterialDef.ShaderTypeSkinTint;
    public const int ShaderTypeHairTint = Fo4MaterialDef.ShaderTypeHairTint;
    public const uint F4SF1_OWN_EMIT = 1u << 22;
    public const uint F4SF1_EXTERNAL_EMITTANCE = 1u << 29;
    public const uint F4SF2_GLOW_MAP = 1u << 6;

    public const int AlphaBlendOne = 0;

    public static Fo4MaterialDef Resolve(JObject shape, string resolvedNifPath)
    {
        var def = new Fo4MaterialDef { IsEffect = (bool?)shape["effectShader"] ?? false, ShapeName = (string?)shape["name"] };

        var slots = new Dictionary<int, string>();
        if (shape["textures"] is JArray textures)
            foreach (var t in textures)
            {
                var slot = (int?)t["slot"];
                var path = (string?)t["path"];
                if (slot != null && !string.IsNullOrWhiteSpace(path)) slots[slot.Value] = path!;
            }

        def.AlbedoPath = Get(slots, SlotAlbedo);
        def.NormalPath = Get(slots, SlotNormal);
        def.GlowPath = Get(slots, SlotGlow);
        def.GreyscalePath = Get(slots, SlotGreyscale);
        def.CubePath = Get(slots, SlotCube);
        def.EnvMaskPath = Get(slots, SlotEnvMask);
        def.SmoothSpecPath = Get(slots, SlotSmoothSpec);

        ApplyAlpha(def, shape["alpha"] as JObject);

        if (def.IsEffect) ApplyEffect(def, shape["effect"] as JObject, resolvedNifPath);
        else
        {
            var ownPath = OwnMaterialPath((string?)shape["materialPath"]);
            var own = ownPath != null ? Ba2AssetResolver.ResolveMaterial(resolvedNifPath, ownPath, "") : null;
            var template = own == null ? TemplateMaterial((string?)shape["bgsmPath"], resolvedNifPath) : null;
            def.MaterialPath = own != null ? ownPath : template != null ? NullIfBlank((string?)shape["bgsmPath"]) : null;
            ApplyLighting(def, shape["lighting"] as JObject, own ?? template, own != null, Fo4Nif(shape), resolvedNifPath);
            ApplyPalette(def, shape, own as BgsmData, ownPath, template as BgsmData);
        }
        AnalyzeVertexRed(def, shape);
        if ((float?)shape["colorRemappingIndex"] is { } colorRemappingIndex)
        {
            if (def.IsEffect) def.BaseColorScale = colorRemappingIndex;
            else if (def.GrayscaleToPalette) def.PaletteScale = colorRemappingIndex;
        }

        return def;
    }

    private static string? Get(Dictionary<int, string> slots, int slot) =>
        slots.TryGetValue(slot, out var v) ? v : null;

    private static void ApplyLighting(Fo4MaterialDef def, JObject? lighting, object? mat, bool ownMaterial,
        bool fo4Nif, string resolvedNifPath)
    {
        bool hair = false;
        if (lighting != null)
        {
            var f1 = (uint?)lighting["shaderFlags1"] ?? 0;
            var f2 = (uint?)lighting["shaderFlags2"] ?? 0;

            def.TwoSided = (f2 & F4SF2_DOUBLE_SIDED) != 0;
            def.UseVertexColor = (f2 & F4SF2_VERTEX_COLORS) != 0;
            def.UseVertexAlpha = (f1 & F4SF1_VERTEX_ALPHA) != 0;
            def.ZWrite = (f2 & F4SF2_ZBUFFER_WRITE) != 0;
            def.CastShadows = (f1 & F4SF1_CAST_SHADOWS) != 0;
            def.ModelSpaceNormals = (f1 & F4SF1_MODEL_SPACE_NORMALS) != 0;
            def.Decal = (f1 & F4SF1_DECAL) != 0;
            def.SpecularEnabled = (f1 & F4SF1_SPECULAR) != 0;
            def.EnvMapEnabled = (f1 & F4SF1_ENVIRONMENT_MAPPING) != 0;
            def.EmitEnabled = (f1 & F4SF1_OWN_EMIT) != 0;
            def.GlowMap = (f2 & F4SF2_GLOW_MAP) != 0;
            def.ExternalEmittance = (f1 & F4SF1_EXTERNAL_EMITTANCE) != 0;
            hair = (f1 & F4SF1_HAIR) != 0;
            def.ShaderType = (int?)lighting["shaderType"] ?? 0;
            if ((float?)lighting["skinTintAlpha"] is { } skinTintAlpha && float.IsFinite(skinTintAlpha) && skinTintAlpha > 0f)
                def.SkinTintAlpha = Math.Clamp(skinTintAlpha, 0f, 1f);
            if (def.ShaderType == ShaderTypeSkinTint && Floats(lighting["skinTintColor"], Array.Empty<float>()) is { Length: 3 } tint
                && tint.Any(c => c > 0f))
                def.SkinTintColor = new[] { tint[0], tint[1], tint[2], def.SkinTintAlpha ?? 1f };
            if (def.ShaderType == ShaderTypeHairTint && Floats(lighting["hairTintColor"], Array.Empty<float>()) is { Length: 3 } hairTint
                && hairTint.Any(c => c > 0f))
                def.HairTintColor = new[] { hairTint[0], hairTint[1], hairTint[2], 1f };

            def.UvOffset = Floats(lighting["uvOffset"], def.UvOffset);
            def.UvScale = Floats(lighting["uvScale"], def.UvScale);
            def.ClampUV = ((int?)lighting["textureClampMode"] ?? 3) == 0;
            def.EmissiveColor = Floats(lighting["emissiveColor"], def.EmissiveColor);
            def.EmissiveMultiple = (float?)lighting["emissiveMultiple"] ?? 1f;
            def.Alpha = (float?)lighting["alpha"] ?? 1f;
            def.Smoothness = (float?)lighting["glossiness"] ?? 0.5f;
            def.SpecularColor = Floats(lighting["specularColor"], def.SpecularColor);
            def.SpecularStrength = (float?)lighting["specularStrength"] ?? 1f;
            def.FresnelPower = (float?)lighting["fresnelPower"] ?? 5f;
            def.EnvMapScale = (float?)lighting["environmentMapScale"] ?? 0f;
            def.Translucent = (bool?)lighting["doTranslucency"] ?? false;
            def.SubsurfaceColor = Floats(lighting["subsurfaceColor"], def.SubsurfaceColor);
            def.TransmissiveScale = (float?)lighting["transmissiveScale"] ?? 1f;
            def.BacklightPower = (float?)lighting["backlightPower"] ?? 0f;
            def.RimPower = RimLight.FromNif(f2, (float?)lighting["rimlightPower"] ?? 0f, fo4Nif);
        }

        FinishLightingMaterial(def, mat, ownMaterial, hair, resolvedNifPath);
    }

    public static void FinishLightingMaterial(
        Fo4MaterialDef def,
        object? mat,
        bool ownMaterial,
        bool hair,
        string resolvedNifPath)
    {
        if (mat is BgsmData bgsm)
            BgsmMerge.Apply(def, bgsm, ownMaterial, path => Ba2AssetResolver.HasDds(resolvedNifPath, path, ""));
        else if (mat is BgemData effectMaterial)
        {
            def.AlbedoPath ??= Clean(effectMaterial.BaseTexture);
            def.NormalPath ??= Clean(effectMaterial.NormalTexture);
            def.GreyscalePath ??= Clean(effectMaterial.GrayscaleTexture);
            def.CubePath ??= Clean(effectMaterial.EnvmapTexture);
            def.EnvMaskPath ??= Clean(effectMaterial.EnvmapMaskTexture);
            ApplyLightingHeader(def, effectMaterial.Header);
        }
        def.Alpha = BgsmMerge.UnitAlpha(def.Alpha);
        BgsmMerge.GateGlow(def);
        if (hair)
        {
            def.GlowPath = null;
            if (def.ShaderType == 0) def.ShaderType = ShaderTypeHairTint;
        }
        BgsmMerge.ApplyHairFade(def, hair);
    }

    private static void ApplyLightingHeader(Fo4MaterialDef def, MaterialHeader header)
    {
        def.TwoSided |= header.TwoSided;
        def.Decal |= header.Decal;
        def.ZWrite &= header.ZBufferWrite;
        def.Alpha *= header.Alpha;
        def.UvOffset = new[] { header.UOffset, header.VOffset };
        def.UvScale = new[] { header.UScale, header.VScale };
        if (def.AlphaMode != Fo4AlphaMode.Opaque) return;
        if (header.AlphaBlendMode0 != 0)
        {
            def.AlphaMode = Fo4AlphaMode.Blend;
            def.BlendOp = header.AlphaBlendMode2 == AlphaBlendOne ? Fo4BlendOp.Add : Fo4BlendOp.Mix;
        }
        else if (header.AlphaTest)
        {
            def.AlphaMode = Fo4AlphaMode.Test;
            def.AlphaThreshold = header.AlphaTestRef / 255f;
        }
    }

    private static bool Fo4Nif(JObject shape) => shape.Root is not JObject geo || ((bool?)geo["fo4"] ?? true);

    public static string? OwnMaterialPath(string? materialPath)
    {
        var own = NullIfBlank(materialPath);
        if (own != null && own.Replace('/', '\\').StartsWith("data\\", StringComparison.OrdinalIgnoreCase)) own = own[5..];
        return own;
    }

    private static object? TemplateMaterial(string? bgsmPath, string resolvedNifPath)
        => string.IsNullOrWhiteSpace(bgsmPath) || BgsmMerge.IsWetMaterial(bgsmPath)
            ? null
            : Ba2AssetResolver.ResolveMaterial(resolvedNifPath, bgsmPath!, "");

    private static void ApplyPalette(Fo4MaterialDef def, JObject shape, BgsmData? own, string? ownPath, BgsmData? template)
    {
        if (own != null)
        {
            if (own.Header.GrayscaleToPaletteColor) UseMaterialPalette(def, own, ownPath!);
            return;
        }

        var lighting = shape["lighting"] as JObject;

        if ((((uint?)lighting?["shaderFlags1"] ?? 0) & F4SF1_GREYSCALE_TO_PALETTE_COLOR) != 0)
        {
            def.GrayscaleToPalette = true;
            def.PalettePath = def.GreyscalePath;
            def.PaletteScale = (float?)lighting?["grayscaleToPaletteScale"] ?? 1f;
        }

        if (template != null && template.Header.GrayscaleToPaletteColor) UseMaterialPalette(def, template, (string)shape["bgsmPath"]!);
    }

    private static void UseMaterialPalette(Fo4MaterialDef def, BgsmData material, string materialPath)
    {
        def.GrayscaleToPalette = true;
        def.PalettePath = Clean(material.GreyscaleTexture) ?? def.GreyscalePath;
        def.PaletteScale = material.GrayscaleToPaletteScale;
        def.PaletteMaterialPath = materialPath;
        def.AlbedoPath = Clean(material.DiffuseTexture) ?? def.AlbedoPath;
        def.NormalPath = Clean(material.NormalTexture) ?? def.NormalPath;
        def.SmoothSpecPath = Clean(material.SmoothSpecTexture) ?? def.SmoothSpecPath;
    }

    private static void AnalyzeVertexRed(Fo4MaterialDef def, JObject shape)
    {
        if (!def.GrayscaleToPalette || !def.UseVertexColor || def.IsHairPalette) return;
        float min = 1f, max = 0f;
        if (shape["_vertexRedMin"] is { } minTok && shape["_vertexRedMax"] is { } maxTok)
        {
            min = (float)minTok;
            max = (float)maxTok;
        }
        else
        {
            if (shape["vertexColors"] is not JArray colors || shape["verts"] is not JArray verts) return;
            if (colors.Count == 0 || colors.Count != verts.Count / 3 * 4) return;
            for (int i = 0; i < colors.Count; i += 4)
            {
                var r = colors[i].Type == JTokenType.Null ? 0f : (float)colors[i];
                if (r < min) min = r;
                if (r > max) max = r;
            }
        }
        if (max - min < 0.5f / 255f) def.PaletteVertexRed = MathF.Round((min + max) * 0.5f * 255f) / 255f;
        else def.PaletteRedVaries = true;
    }

    private static void ApplyEffect(Fo4MaterialDef def, JObject? effect, string resolvedNifPath)
    {
        ApplyEffectNif(def, effect);
        var materialPath = EffectMaterialPath(effect);
        if (materialPath != null) ApplyEffectMaterial(def, Ba2AssetResolver.ResolveMaterial(resolvedNifPath, materialPath, ""));
    }
}
