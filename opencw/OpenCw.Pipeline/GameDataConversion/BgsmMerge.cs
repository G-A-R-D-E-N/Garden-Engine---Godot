namespace OpenCommonwealth.Services.Materials;

public static class BgsmMerge
{
    private const uint BlendOne = 0;
    private const uint BlendZero = 1;
    private const uint BlendSrcColor = 2;
    private const uint BlendDestColor = 4;

    public static void Apply(Fo4MaterialDef def, BgsmData mat, bool ownMaterial, Func<string, bool> textureExists)
    {
        if (ownMaterial) UseMaterialTextures(def, mat, textureExists);
        else FillEmptyTextures(def, mat);

        ApplyEmittance(def, mat, ownMaterial);
        ApplySpecular(def, mat, ownMaterial);
        ApplySurfaceAndUv(def, mat, ownMaterial);
        ApplySubsurface(def, mat, ownMaterial);
        ApplyShaderType(def, mat);

        if (ownMaterial) UseMaterialAlphaMode(def, mat.Header);
        else if (def.AlphaMode == Fo4AlphaMode.Opaque && (mat.Header.AlphaBlendMode0 != 0 || mat.Header.AlphaTest))
            UseMaterialAlphaMode(def, mat.Header);
    }

    private static void ApplyEmittance(Fo4MaterialDef def, BgsmData mat, bool ownMaterial)
    {
        if (ownMaterial)
        {
            def.EmitEnabled = mat.EmitEnabled;
            def.GlowMap = mat.Glowmap;
            def.ExternalEmittance = mat.ExternalEmittance;
        }
        if (!mat.EmitEnabled) return;
        def.EmitEnabled = true;
        if (mat.EmittanceColor is { Length: 3 }) def.EmissiveColor = mat.EmittanceColor;
        def.EmissiveMultiple = mat.EmittanceMult;
    }

    private static void ApplySurfaceAndUv(Fo4MaterialDef def, BgsmData mat, bool ownMaterial)
    {
        def.FresnelPower = mat.FresnelPower;
        if (mat.Header.EnvMapping is { } envMapping) def.EnvMapEnabled = envMapping;
        if (mat.EnvironmentMappingEye is { } eye) def.EnvironmentMappingEye = eye;
        if (mat.Header.EnvMappingMaskScale is { } envMaskScale) def.EnvMapScale = envMaskScale;
        def.BgsmEnvGain = mat.SpecularMult * (mat.Header.EnvMappingMaskScale ?? 1f);
        def.ModelSpaceNormals |= mat.ModelSpaceNormals;
        def.CastShadows = ownMaterial ? mat.CastShadows : def.CastShadows || mat.CastShadows;
        def.TwoSided |= mat.Header.TwoSided;
        def.Decal = mat.Header.Decal || (!ownMaterial && def.Decal);
        def.DepthBias = mat.Header.DepthBias == true || (!ownMaterial && def.DepthBias);
        def.ZWrite &= mat.Header.ZBufferWrite;
        def.Alpha = ownMaterial ? UnitAlpha(mat.Header.Alpha) : UnitAlpha(def.Alpha * UnitAlpha(mat.Header.Alpha));
        def.UvOffset = new[] { mat.Header.UOffset, mat.Header.VOffset };
        def.UvScale = new[] { mat.Header.UScale, mat.Header.VScale };
        def.ClampUV = !mat.Header.TileU && !mat.Header.TileV;
    }

    private static void ApplySubsurface(Fo4MaterialDef def, BgsmData mat, bool ownMaterial)
    {
        if (mat.Translucency == true)
        {
            def.Translucent = true;
            if (mat.TranslucencySubsurfaceColor is { Length: 3 }) def.SubsurfaceColor = mat.TranslucencySubsurfaceColor;
            def.TransmissiveScale = mat.TranslucencyTransmissiveScale ?? 1f;
        }
        if (mat.SubsurfaceLighting is { } soft) def.SoftLightingRolloff = soft ? mat.SubsurfaceLightingRolloff ?? 0f : null;
        if (mat.BackLighting is { } back) def.BackLightingPower = back ? mat.BackLightPower ?? 0f : 0f;
        if (IsBaseMaleHead(def, ownMaterial))
        {
            if (mat.SubsurfaceLighting == false) def.SoftLightingRolloff = 0.5f;
            if (def.BackLightingPower <= 0f) def.BackLightingPower = 0.05f;
        }
        def.RimPower = RimLight.FromMaterial(mat, def.RimPower);
    }

    private static bool IsBaseMaleHead(Fo4MaterialDef def, bool ownMaterial) =>
        ownMaterial
        && string.Equals(def.ShapeName, "BaseMaleHead:0", StringComparison.OrdinalIgnoreCase)
        && string.Equals(def.MaterialPath?.Replace('/', '\\'), @"Materials\Actors\Character\BaseHumanMale\basehumanskinHead.bgsm", StringComparison.OrdinalIgnoreCase);

    private static void ApplyShaderType(Fo4MaterialDef def, BgsmData mat)
    {
        if (mat.Hair)
        {
            def.ShaderType = Fo4MaterialDef.ShaderTypeHairTint;
            if (def.HairTintColor == null && mat.HairTintColor is { Length: 3 } hairTint && hairTint.Any(c => c > 0f))
                def.HairTintColor = new[] { hairTint[0], hairTint[1], hairTint[2], 1f };
        }
        else if (mat.SkinTint && def.ShaderType == 0) def.ShaderType = Fo4MaterialDef.ShaderTypeSkinTint;
        else if (mat.Facegen && def.ShaderType == 0) def.ShaderType = Fo4MaterialDef.ShaderTypeFace;
    }

    public static Fo4BlendOp BlendOp(uint src, uint dst)
    {
        if (dst == BlendOne) return Fo4BlendOp.Add;
        if ((src == BlendZero && dst == BlendSrcColor) || (src == BlendDestColor && dst == BlendZero)) return Fo4BlendOp.Multiply;
        return Fo4BlendOp.Mix;
    }

    public static void GateGlow(Fo4MaterialDef def)
    {
        if (!def.EmitEnabled || !def.GlowMap) def.GlowPath = null;
    }

    public static void ApplyHairFade(Fo4MaterialDef def, bool hair)
    {
        if ((hair || def.ShaderType == Fo4MaterialDef.ShaderTypeHairTint) && !string.IsNullOrWhiteSpace(def.AlbedoPath))
            def.UseVertexAlpha = true;
    }

    public static float UnitAlpha(float alpha) => float.IsNaN(alpha) ? 1f : Math.Clamp(alpha, 0f, 1f);

    public static bool IsWetMaterial(string? path)
        => Clean(path)?.TrimEnd().EndsWith("_wet.bgsm", StringComparison.OrdinalIgnoreCase) ?? false;

    public static string? MaterialTexture(string? materialTexture, string? nifTexture, Func<string, bool> textureExists)
    {
        var own = Clean(materialTexture);
        if (own == null) return nifTexture;
        if (nifTexture == null) return own;
        if (SameTexture(own, nifTexture)) return nifTexture;
        return textureExists(own) || !textureExists(nifTexture) ? own : nifTexture;
    }

    public static bool SameTexture(string a, string b)
        => string.Equals(TextureKey(a), TextureKey(b), StringComparison.OrdinalIgnoreCase);

    public static string? Clean(string? s)
    {
        var t = s?.TrimEnd('\0');
        return string.IsNullOrWhiteSpace(t) ? null : t;
    }

    private static void ApplySpecular(Fo4MaterialDef def, BgsmData mat, bool ownMaterial)
    {
        def.SpecularEnabled = mat.SpecularEnabled || (!ownMaterial && def.SpecularEnabled);
        if (!ownMaterial && !mat.SpecularEnabled) return;
        def.SpecularColor = mat.SpecularColor;
        def.SpecularStrength = mat.SpecularMult;
        def.Smoothness = mat.Smoothness;
    }

    public static void UseMaterialAlphaMode(Fo4MaterialDef def, MaterialHeader header)
    {
        def.AlphaMode = header.AlphaBlendMode0 != 0 ? Fo4AlphaMode.Blend
            : header.AlphaTest ? Fo4AlphaMode.Test
            : Fo4AlphaMode.Opaque;
        def.BlendOp = def.AlphaMode == Fo4AlphaMode.Blend
            ? BlendOp(header.AlphaBlendMode1, header.AlphaBlendMode2)
            : Fo4BlendOp.Mix;
        if (def.AlphaMode == Fo4AlphaMode.Test) def.AlphaThreshold = header.AlphaTestRef / 255f;
    }

    private static void UseMaterialTextures(Fo4MaterialDef def, BgsmData mat, Func<string, bool> textureExists)
    {
        def.AlbedoPath = MaterialTexture(mat.DiffuseTexture, def.AlbedoPath, textureExists);
        def.NormalPath = MaterialTexture(mat.NormalTexture, def.NormalPath, textureExists);
        def.WrinklesPath = MaterialTexture(mat.WrinklesTexture, def.WrinklesPath, textureExists);
        def.SmoothSpecPath = MaterialTexture(mat.SmoothSpecTexture, def.SmoothSpecPath, textureExists);
        def.GlowPath = MaterialTexture(mat.GlowTexture, def.GlowPath, textureExists);
        def.GreyscalePath = MaterialTexture(mat.GreyscaleTexture, def.GreyscalePath, textureExists);
        def.CubePath = MaterialTexture(mat.EnvmapTexture, def.CubePath, textureExists);
    }

    private static void FillEmptyTextures(Fo4MaterialDef def, BgsmData mat)
    {
        def.AlbedoPath ??= Clean(mat.DiffuseTexture);
        def.NormalPath ??= Clean(mat.NormalTexture);
        def.WrinklesPath ??= Clean(mat.WrinklesTexture);
        def.SmoothSpecPath ??= Clean(mat.SmoothSpecTexture);
        def.GlowPath ??= Clean(mat.GlowTexture);
        def.GreyscalePath ??= Clean(mat.GreyscaleTexture);
        def.CubePath ??= Clean(mat.EnvmapTexture);
    }

    private static string TextureKey(string path)
    {
        var p = path.Replace('/', '\\').Trim().TrimStart('\\');
        if (p.StartsWith(@"data\", StringComparison.OrdinalIgnoreCase)) p = p[@"data\".Length..];
        if (p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase)) p = p[@"textures\".Length..];
        return p;
    }
}
