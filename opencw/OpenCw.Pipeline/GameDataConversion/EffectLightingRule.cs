namespace OpenCommonwealth.Services.Materials;

public static class EffectLightingRule
{
    public const float EmissiveBandStart = 1f;
    public const float EmissiveBandEnd = 2f;
    public const uint DefaultClampWord = 0xFF03u;

    public static readonly IReadOnlySet<(string Texture, int Influence)> ListedScatterers = new HashSet<(string, int)>
    {
        ("mistjet01_d", 229),
        ("misttilelight_d", 178),
        ("misttilelight_d", 229),
        ("misttilelight_d", 242),
        ("misttilelightwave_d", 178),
        ("smokeburstpuffanim", 242),
        ("smokecloudroundtile01_d", 191),
        ("smokecloudtile", 191),
        ("smokecloudtile", 229),
        ("smokegreyuniform_d", 204),
        ("smokepuffy02_d", 204),
        ("smokepuffy02_d", 229),
        ("smoketracervaportile", 204),
        ("smokevapor01tile", 242),
    };

    public static float InfluenceFromClampWord(uint word)
    {
        var influence = (word >> 8) & 0xFFu;
        return influence == 0 ? 1f : influence / 255f;
    }

    public static float InfluenceFromBgem(float influence) => unchecked((byte)(int)(influence * 255f)) / 255f;

    public static float Brightness(float[] baseColor, float scale)
    {
        float peak = 0f;
        for (int i = 0; i < Math.Min(3, baseColor.Length); i++) peak = Math.Max(peak, baseColor[i]);
        return peak * scale;
    }

    public static float EmissiveGrade(float brightness) =>
        1f - Math.Clamp((brightness - EmissiveBandStart) / (EmissiveBandEnd - EmissiveBandStart), 0f, 1f);

    public static bool IsSkyCard(Fo4MaterialDef def)
    {
        if (!def.IsEffect || def.BlendOp == Fo4BlendOp.Add || def.AlbedoPath == null) return false;
        var path = def.AlbedoPath.Replace('\\', '/').TrimStart('/');
        if (path.StartsWith("textures/", StringComparison.OrdinalIgnoreCase)) path = path["textures/".Length..];
        return path.StartsWith("sky/", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsListedScatterer(Fo4MaterialDef def)
    {
        if (!def.IsEffect || def.BlendOp == Fo4BlendOp.Add || def.AlbedoPath == null) return false;
        var influence = def.EffectLightInfluence;
        if (influence <= 0f) return false;
        var path = def.AlbedoPath.Replace('\\', '/');
        var file = path[(path.LastIndexOf('/') + 1)..];
        var dot = file.LastIndexOf('.');
        if (dot >= 0) file = file[..dot];
        return ListedScatterers.Contains((file.ToLowerInvariant(), (int)MathF.Round(influence * 255f)));
    }

    public static float LitInfluence(Fo4MaterialDef def) => IsListedScatterer(def) ? 1f : def.EffectLightInfluence;

    public static float Response(Fo4MaterialDef def)
    {
        if (IsSkyCard(def)) return 1f;
        if (!def.IsEffect || !def.EffectLighting || def.BlendOp == Fo4BlendOp.Add) return 0f;
        return Math.Clamp(def.LightingInfluence, 0f, 1f) * EmissiveGrade(Brightness(def.BaseColor, def.BaseColorScale));
    }
}
