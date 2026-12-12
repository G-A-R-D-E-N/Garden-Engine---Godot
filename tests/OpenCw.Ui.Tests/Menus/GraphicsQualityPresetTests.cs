using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Graphics;
using Xunit;

namespace OpenCw.Ui.Tests;

public class GraphicsQualityPresetTests
{
    private static Dictionary<string, double> ValuesFor(GraphicsQualityPreset preset)
    {
        var p = GraphicsOptions.PresetValues(preset);
        var values = new Dictionary<string, double>
        {
            ["lighting_tier"] = p.LightingTierIndex,
            ["anti_aliasing"] = (int)p.AntiAliasing,
            ["shadow_quality"] = (int)p.ShadowQuality,
            ["ambient_occlusion"] = (int)p.AmbientOcclusion,
            ["global_illumination"] = (int)p.GlobalIllumination,
            ["water_texture_quality"] = (int)p.WaterTextureQuality,
            ["volumetric_clouds"] = p.VolumetricClouds,
            ["volumetric_fog"] = p.VolumetricFog,
        };
        foreach (var id in GraphicsOptions.AdvancedLightingSettingIds)
            values[id] = 0.0;
        return values;
    }

    [Theory]
    [InlineData(GraphicsQualityPreset.Low, 1, AntiAliasingChoice.Fxaa, ShadowQualityChoice.Low, AmbientOcclusionChoice.Low, GlobalIlluminationChoice.Off, WaterTextureQualityChoice.Low, 1, 1)]
    [InlineData(GraphicsQualityPreset.Medium, 2, AntiAliasingChoice.Smaa, ShadowQualityChoice.Medium, AmbientOcclusionChoice.Medium, GlobalIlluminationChoice.Ssgi, WaterTextureQualityChoice.Medium, 1, 2)]
    [InlineData(GraphicsQualityPreset.High, 3, AntiAliasingChoice.Taa, ShadowQualityChoice.High, AmbientOcclusionChoice.High, GlobalIlluminationChoice.Ddgi, WaterTextureQualityChoice.High, 2, 2)]
    [InlineData(GraphicsQualityPreset.Ultra, 4, AntiAliasingChoice.Taa, ShadowQualityChoice.Ultra, AmbientOcclusionChoice.High, GlobalIlluminationChoice.High, WaterTextureQualityChoice.Ultra, 2, 2)]
    public void PresetValuesMapEachExplicitTierAndRoundTripThroughDetectPreset(
        GraphicsQualityPreset preset,
        int tierIndex,
        AntiAliasingChoice aa,
        ShadowQualityChoice shadows,
        AmbientOcclusionChoice ao,
        GlobalIlluminationChoice gi,
        WaterTextureQualityChoice water,
        int clouds,
        int fog)
    {
        var p = GraphicsOptions.PresetValues(preset);
        Assert.Equal(tierIndex, p.LightingTierIndex);
        Assert.Equal(aa, p.AntiAliasing);
        Assert.Equal(shadows, p.ShadowQuality);
        Assert.Equal(ao, p.AmbientOcclusion);
        Assert.Equal(gi, p.GlobalIllumination);
        Assert.Equal(water, p.WaterTextureQuality);
        Assert.Equal(clouds, p.VolumetricClouds);
        Assert.Equal(fog, p.VolumetricFog);

        var values = ValuesFor(preset);
        Assert.Equal(preset, GraphicsOptions.DetectPreset(id => values[id]));
    }

    [Fact]
    public void PresetValuesRejectsCustom()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GraphicsOptions.PresetValues(GraphicsQualityPreset.Custom));
    }

    [Fact]
    public void DetectPresetReturnsCustomWhenAnyCoreOrAdvancedSettingDiffers()
    {
        var values = ValuesFor(GraphicsQualityPreset.High);
        values["shadow_quality"] = (int)ShadowQualityChoice.Low;
        Assert.Equal(GraphicsQualityPreset.Custom, GraphicsOptions.DetectPreset(id => values[id]));

        values = ValuesFor(GraphicsQualityPreset.Medium);
        values["rtgi_enabled"] = 2.0;
        Assert.Equal(GraphicsQualityPreset.Custom, GraphicsOptions.DetectPreset(id => values[id]));
    }
}
