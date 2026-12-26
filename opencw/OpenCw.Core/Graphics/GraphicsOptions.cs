namespace OpenCommonwealth.Services.Graphics;

public enum AntiAliasingChoice
{
    Off,
    Fxaa,
    Smaa,
    Taa,
    Msaa2X,
    Msaa4X,
    Msaa8X,
    Auto,
}

public enum UpscalerChoice
{
    Bilinear,
    Fsr1,
    Fsr2,
}

public enum ShadowQualityChoice
{
    Low,
    Medium,
    High,
    Ultra,
    Off,
}

public enum WaterTextureQualityChoice
{
    Auto,
    Low,
    Medium,
    High,
    Ultra,
}

public enum WindowModeChoice
{
    Windowed,
    Borderless,
    Fullscreen,
}

public enum AmbientOcclusionChoice
{
    Auto,
    Off,
    Low,
    Medium,
    High,
}

public enum GlobalIlluminationChoice
{
    Auto,
    Off,
    Ssgi,
    Ddgi,
    High,
}

public enum GraphicsQualityPreset
{
    Low,
    Medium,
    High,
    Ultra,
    Custom,
}

public sealed record GraphicsPresetValues(
    int LightingTierIndex,
    AntiAliasingChoice AntiAliasing,
    ShadowQualityChoice ShadowQuality,
    AmbientOcclusionChoice AmbientOcclusion,
    GlobalIlluminationChoice GlobalIllumination,
    WaterTextureQualityChoice WaterTextureQuality,
    int VolumetricClouds,
    int VolumetricFog);

public readonly record struct GraphicsPlan(int Msaa, int ScreenSpaceAa, bool Taa, bool Fsr2, UpscalerChoice Upscaler, float Scale);

public static class GraphicsOptions
{
    public const double MinRenderScale = 0.5;
    public const double MaxRenderScale = 1.0;
    public const double DefaultVerticalFov = 75.0;
    public const double MinHorizontalFov = 80.0;
    public const double MaxHorizontalFov = 120.0;
    public const double ReferenceAspect = 16.0 / 9.0;

    public static readonly IReadOnlySet<string> MenuOwnedIds = new HashSet<string>
    {
        "display.mode", "display.vsync", "display.render_scale", "graphics.shadows", "graphics.ambient_occlusion", "graphics.global_illumination", "graphics.anti_aliasing",
    };

    public static readonly string[] AdvancedLightingSettingIds =
    {
        "ssr_enabled",
        "ssr_mode",
        "rtgi_enabled",
        "restir_gi_enabled",
        "sun_pcss",
        "contact_shadows",
        "far_shadows",
        "shadowed_local_lights",
        "volumetric_fog_resolution",
        "glow_enabled",
        "strand_hair",
        "direct_ray_shadows",
        "ray_alpha_test",
    };

    private static readonly GraphicsQualityPreset[] ExplicitPresets =
    [
        GraphicsQualityPreset.Low,
        GraphicsQualityPreset.Medium,
        GraphicsQualityPreset.High,
        GraphicsQualityPreset.Ultra,
    ];

    public static GraphicsPresetValues PresetValues(GraphicsQualityPreset preset) => preset switch
    {
        GraphicsQualityPreset.Low => new(1, AntiAliasingChoice.Fxaa, ShadowQualityChoice.Low, AmbientOcclusionChoice.Low, GlobalIlluminationChoice.Off, WaterTextureQualityChoice.Low, 1, 1),
        GraphicsQualityPreset.Medium => new(2, AntiAliasingChoice.Smaa, ShadowQualityChoice.Medium, AmbientOcclusionChoice.Medium, GlobalIlluminationChoice.Ssgi, WaterTextureQualityChoice.Medium, 1, 2),
        GraphicsQualityPreset.High => new(3, AntiAliasingChoice.Taa, ShadowQualityChoice.High, AmbientOcclusionChoice.High, GlobalIlluminationChoice.Ddgi, WaterTextureQualityChoice.High, 2, 2),
        GraphicsQualityPreset.Ultra => new(4, AntiAliasingChoice.Taa, ShadowQualityChoice.Ultra, AmbientOcclusionChoice.High, GlobalIlluminationChoice.High, WaterTextureQualityChoice.Ultra, 2, 2),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "PresetValues only applies to explicit presets (Low, Medium, High, Ultra)."),
    };

    public static GraphicsQualityPreset DetectPreset(Func<string, double> readValue)
    {
        ArgumentNullException.ThrowIfNull(readValue);
        foreach (var advId in AdvancedLightingSettingIds)
        {
            if ((int)Math.Round(readValue(advId)) != 0)
                return GraphicsQualityPreset.Custom;
        }

        int tier = (int)Math.Round(readValue("lighting_tier"));
        int aa = (int)Math.Round(readValue("anti_aliasing"));
        int shadows = (int)Math.Round(readValue("shadow_quality"));
        int ao = (int)Math.Round(readValue("ambient_occlusion"));
        int gi = (int)Math.Round(readValue("global_illumination"));
        int water = (int)Math.Round(readValue("water_texture_quality"));
        int clouds = (int)Math.Round(readValue("volumetric_clouds"));
        int fog = (int)Math.Round(readValue("volumetric_fog"));

        foreach (var candidate in ExplicitPresets)
        {
            var p = PresetValues(candidate);
            if (tier == p.LightingTierIndex
                && aa == (int)p.AntiAliasing
                && shadows == (int)p.ShadowQuality
                && ao == (int)p.AmbientOcclusion
                && gi == (int)p.GlobalIllumination
                && water == (int)p.WaterTextureQuality
                && clouds == p.VolumetricClouds
                && fog == p.VolumetricFog)
                return candidate;
        }

        return GraphicsQualityPreset.Custom;
    }

    public static readonly double DefaultHorizontalFov = HorizontalFov(DefaultVerticalFov);

    public static GraphicsPlan Plan(AntiAliasingChoice antiAliasing, UpscalerChoice upscaler, double renderScale)
    {
        float scale = (float)ClampRenderScale(renderScale);
        if (upscaler == UpscalerChoice.Fsr2) return new GraphicsPlan(0, 0, false, true, upscaler, scale);
        int msaa = antiAliasing switch
        {
            AntiAliasingChoice.Msaa2X => 1,
            AntiAliasingChoice.Msaa4X => 2,
            AntiAliasingChoice.Msaa8X => 3,
            _ => 0,
        };
        int screenSpace = antiAliasing switch
        {
            AntiAliasingChoice.Fxaa => 1,
            AntiAliasingChoice.Smaa => 2,
            _ => 0,
        };
        return new GraphicsPlan(msaa, screenSpace, antiAliasing == AntiAliasingChoice.Taa, false, upscaler, scale);
    }

    public static double ClampRenderScale(double scale) =>
        double.IsFinite(scale) ? Math.Clamp(scale, MinRenderScale, MaxRenderScale) : MaxRenderScale;

    public static IReadOnlyList<KeyValuePair<string, string>> ShadowOverrides(ShadowQualityChoice quality) => quality switch
    {
        ShadowQualityChoice.Off => ShadowMenuOverrides(0),
        ShadowQualityChoice.Low => Shadows(2048, 2048, 1, 1, false, 2),
        ShadowQualityChoice.High => Shadows(8192, 8192, 3, 3, true, 8),
        ShadowQualityChoice.Ultra => Shadows(8192, 8192, 5, 5, true, 16),
        _ => [],
    };

    public static IReadOnlyList<KeyValuePair<string, string>> ShadowMenuOverrides(int shadowLevel) => shadowLevel switch
    {
        0 => new KeyValuePair<string, string>[]
        {
            new("directional_shadows", "false"),
            Pair("directional_shadow_size", 256),
            Pair("positional_shadow_size", 256),
            Pair("directional_shadow_filter", 0),
            Pair("positional_shadow_filter", 0),
            new("sun_pcss", "false"),
            Pair("shadowed_local_lights", 0),
            Pair("pcss_local_lights", 0),
            new("contact_shadows", "false"),
            new("direct_shadows", "false"),
            new("far_shadows", "false"),
        },
        1 => ShadowOverrides(ShadowQualityChoice.Low),
        3 => ShadowOverrides(ShadowQualityChoice.High),
        _ => ShadowOverrides(ShadowQualityChoice.Medium),
    };

    public static IReadOnlyList<KeyValuePair<string, string>> AmbientOcclusionOverrides(AmbientOcclusionChoice choice) => choice switch
    {
        AmbientOcclusionChoice.Off => [new KeyValuePair<string, string>("ao", "false")],
        AmbientOcclusionChoice.Low => Gtao(halfSize: true, slices: 2, steps: 2, denoisePasses: 1, bentNormals: false),
        AmbientOcclusionChoice.Medium => Gtao(halfSize: false, slices: 3, steps: 3, denoisePasses: 2, bentNormals: false),
        AmbientOcclusionChoice.High => Gtao(halfSize: false, slices: 4, steps: 4, denoisePasses: 2, bentNormals: true),
        _ => [],
    };

    public static IReadOnlyList<KeyValuePair<string, string>> GlobalIlluminationOverrides(GlobalIlluminationChoice choice) => choice switch
    {
        GlobalIlluminationChoice.Off =>
        [
            new KeyValuePair<string, string>("gi", "off"),
            new KeyValuePair<string, string>("ssil", "false"),
            new KeyValuePair<string, string>("ssgi", "false"),
            new KeyValuePair<string, string>("sdfgi", "false"),
            new KeyValuePair<string, string>("sdfgi_occlusion", "false"),
        ],
        GlobalIlluminationChoice.Ssgi =>
        [
            new KeyValuePair<string, string>("ssil", "false"),
            new KeyValuePair<string, string>("ssgi", "true"),
            new KeyValuePair<string, string>("ssgi_half_size", "true"),
            Pair("ssgi_rays", 1),
            Pair("ssgi_steps", 48),
            new KeyValuePair<string, string>("ddgi", "false"),
            new KeyValuePair<string, string>("surfels", "false"),
            new KeyValuePair<string, string>("rtgi", "false"),
            new KeyValuePair<string, string>("restir_gi", "false"),
            new KeyValuePair<string, string>("sdfgi", "false"),
            new KeyValuePair<string, string>("sdfgi_occlusion", "false"),
            new KeyValuePair<string, string>("gi_where", "everywhere"),
        ],
        GlobalIlluminationChoice.Ddgi =>
        [
            new KeyValuePair<string, string>("gi", "medium"),
            new KeyValuePair<string, string>("sdfgi", "false"),
            new KeyValuePair<string, string>("sdfgi_occlusion", "false"),
        ],
        GlobalIlluminationChoice.High =>
        [
            new KeyValuePair<string, string>("gi", "high"),
            new KeyValuePair<string, string>("sdfgi", "false"),
            new KeyValuePair<string, string>("sdfgi_occlusion", "false"),
        ],
        _ => [],
    };

    public static IReadOnlyList<KeyValuePair<string, string>> WaterTextureOverrides(WaterTextureQualityChoice quality) => quality switch
    {
        WaterTextureQualityChoice.Low => WaterTextures(256, 256, 256, 512, 128, 256, 256, 512),
        WaterTextureQualityChoice.Medium => WaterTextures(256, 256, 512, 512, 256, 512, 512, 1024),
        WaterTextureQualityChoice.High => WaterTextures(512, 512, 1024, 1024, 256, 512, 512, 2048),
        WaterTextureQualityChoice.Ultra => WaterTextures(512, 512, 1024, 2048, 512, 1024, 1024, 4096),
        _ => [],
    };

    public static IReadOnlyList<KeyValuePair<string, string>> LightingOverrides(
        ShadowQualityChoice shadows,
        AmbientOcclusionChoice ao,
        GlobalIlluminationChoice gi,
        WaterTextureQualityChoice waterTextures = WaterTextureQualityChoice.Auto) =>
        StartupLightingOverrides(ShadowOverrides(shadows), ao, gi, waterTextures);

    public static IReadOnlyList<KeyValuePair<string, string>> StartupLightingOverrides(
        IEnumerable<KeyValuePair<string, string>> shadows,
        AmbientOcclusionChoice ao,
        GlobalIlluminationChoice gi,
        WaterTextureQualityChoice waterTextures = WaterTextureQualityChoice.Auto)
    {
        var list = new List<KeyValuePair<string, string>>();
        list.AddRange(shadows);
        list.AddRange(AmbientOcclusionOverrides(ao));
        list.AddRange(GlobalIlluminationOverrides(gi));
        list.AddRange(WaterTextureOverrides(waterTextures));
        return list.ToArray();
    }

    public static IReadOnlyList<KeyValuePair<string, string>> BuildAdvancedLightingOverrides(Func<string, double> readValue)
    {
        ArgumentNullException.ThrowIfNull(readValue);
        var list = new List<KeyValuePair<string, string>>();

        void AddToggle(string settingId, string engineKey)
        {
            int choice = (int)Math.Round(readValue(settingId));
            if (choice == 1) list.Add(new(engineKey, "false"));
            else if (choice == 2) list.Add(new(engineKey, "true"));
        }

        AddToggle("ssr_enabled", "ssr");
        int ssrMode = (int)Math.Round(readValue("ssr_mode"));
        if (ssrMode == 1) list.Add(new("ssr_backend", "mirror"));
        else if (ssrMode == 2) list.Add(new("ssr_backend", "stochastic"));

        AddToggle("rtgi_enabled", "rtgi");
        AddToggle("restir_gi_enabled", "restir_gi");
        AddToggle("sun_pcss", "sun_pcss");
        AddToggle("contact_shadows", "contact_shadows");
        AddToggle("far_shadows", "far_shadows");

        int localLights = (int)Math.Round(readValue("shadowed_local_lights")) switch
        {
            1 => 2,
            2 => 4,
            3 => 8,
            4 => 16,
            _ => -1,
        };
        if (localLights > 0) list.Add(Pair("shadowed_local_lights", localLights));

        int fogRes = (int)Math.Round(readValue("volumetric_fog_resolution")) switch
        {
            1 => 48,
            2 => 64,
            3 => 96,
            4 => 128,
            _ => -1,
        };
        if (fogRes > 0)
        {
            list.Add(Pair("volumetric_fog_size", fogRes));
            list.Add(Pair("volumetric_fog_depth", fogRes));
        }

        AddToggle("glow_enabled", "glow");
        AddToggle("glow_enabled", "image_space_bloom");
        AddToggle("strand_hair", "strand_hair");
        AddToggle("direct_ray_shadows", "direct_shadows");
        AddToggle("ray_alpha_test", "ray_alpha_test");

        return list;
    }

    public static double HorizontalFov(double verticalDeg, double aspect = ReferenceAspect) =>
        2.0 * double.RadiansToDegrees(Math.Atan(Math.Tan(double.DegreesToRadians(verticalDeg) / 2.0) * aspect));

    public static double VerticalFov(double horizontalDeg, double aspect = ReferenceAspect) =>
        2.0 * double.RadiansToDegrees(Math.Atan(Math.Tan(double.DegreesToRadians(horizontalDeg) / 2.0) / aspect));

    public static double PoseFov(double poseFov, double baseFov) =>
        2.0 * double.RadiansToDegrees(Math.Atan(Math.Tan(double.DegreesToRadians(poseFov) / 2.0)
            * Math.Tan(double.DegreesToRadians(baseFov) / 2.0) / Math.Tan(double.DegreesToRadians(DefaultVerticalFov) / 2.0)));

    private static KeyValuePair<string, string>[] Shadows(
        int directional, int positional, int directionalFilter, int positionalFilter, bool sunPcss, int shadowedLocalLights) => new[]
    {
        Pair("directional_shadow_size", directional),
        Pair("positional_shadow_size", positional),
        Pair("directional_shadow_filter", directionalFilter),
        Pair("positional_shadow_filter", positionalFilter),
        new KeyValuePair<string, string>("sun_pcss", sunPcss ? "true" : "false"),
        Pair("shadowed_local_lights", shadowedLocalLights),
    };

    private static KeyValuePair<string, string>[] Gtao(
        bool halfSize, int slices, int steps, int denoisePasses, bool bentNormals) => new[]
    {
        new KeyValuePair<string, string>("ao", "true"),
        new KeyValuePair<string, string>("ao_backend", "gtao"),
        new KeyValuePair<string, string>("gtao_half_size", halfSize ? "true" : "false"),
        Pair("gtao_slices", slices),
        Pair("gtao_steps", steps),
        Pair("gtao_denoise_passes", denoisePasses),
        new KeyValuePair<string, string>("gtao_bent_normals", bentNormals ? "true" : "false"),
    };

    private static KeyValuePair<string, string>[] WaterTextures(
        int spectrum, int farNormal, int causticMap, int skyPanorama, int offscreenFace, int wakeMax, int trail, int detailMax) => new[]
    {
        Pair("water_spectrum_size", spectrum),
        Pair("water_far_normal_size", farNormal),
        Pair("water_caustic_map_size", causticMap),
        Pair("water_sky_panorama_width", skyPanorama),
        Pair("water_reflection_offscreen_face_px", offscreenFace),
        Pair("water_wake_max_size", wakeMax),
        Pair("water_trail_size", trail),
        Pair("water_detail_texture_size", detailMax),
    };

    private static KeyValuePair<string, string> Pair(string name, int value) =>
        new(name, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
