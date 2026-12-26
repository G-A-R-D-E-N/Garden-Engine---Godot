using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Lighting;

public sealed class VolumetricLightingTests
{
    private static readonly VolumetricLightingPaths Paths = new(
        new VolumetricColorPaths("VOLI\\CustomColorContribution", "VOLI\\ColorRed", "VOLI\\ColorGreen", "VOLI\\ColorBlue"),
        new VolumetricScatteringPaths("VOLI\\Intensity", "VOLI\\DensityContribution", "VOLI\\Density", "VOLI\\PhaseFunctionContribution", "VOLI\\PhaseFunction", "VOLI\\SamplingRepartitionRangeFactor"),
        new VolumetricAttenuationPaths("VOLI\\AttenuationSkyContribution", "VOLI\\AttenuationSunlightContribution", "VOLI\\AttenuationHorizonContribution"));

    private const string WeatherLink = "WTHR\\VolumetricLighting";

    private static FakeRecordReader ReaderWith()
    {
        var reader = new FakeRecordReader();
        var weather = reader.Add("00010001:Fallout4.esm", "WTHR", "WeatherClear");
        weather.Links[WeatherLink] = ["00020001:Fallout4.esm"];
        var voli = reader.Add("00020001:Fallout4.esm", "VOLI", "VoliClear");
        voli.Scalars[Paths.Scattering.Intensity] = "1.5";
        voli.Scalars[Paths.Color.Contribution] = "0.25";
        voli.Scalars[Paths.Color.Red] = "0.8";
        voli.Scalars[Paths.Color.Green] = "0.7";
        voli.Scalars[Paths.Color.Blue] = "0.6";
        voli.Scalars[Paths.Scattering.DensityContribution] = "0.1";
        voli.Scalars[Paths.Scattering.Density] = "0.4";
        voli.Scalars[Paths.Scattering.PhaseFunctionContribution] = "0.05";
        voli.Scalars[Paths.Scattering.PhaseFunction] = "0.6";
        voli.Scalars[Paths.Scattering.SamplingRepartitionRangeFactor] = "2.0";
        voli.Scalars[Paths.Attenuation.Sky] = "0.3";
        voli.Scalars[Paths.Attenuation.Sunlight] = "0.5";
        voli.Scalars[Paths.Attenuation.Horizon] = "0.2";
        return reader;
    }

    [Fact]
    public void Read_parses_every_volumetric_field()
    {
        var set = VolumetricLightingSet.Read(ReaderWith(), "00020001:Fallout4.esm", Paths);
        Assert.NotNull(set);
        Assert.Equal("VoliClear", set.EditorId);
        Assert.Equal(1.5, set.Scattering.Intensity);
        Assert.Equal(0.25, set.Color.Contribution);
        Assert.Equal(0.8, set.Color.Red);
        Assert.Equal(0.7, set.Color.Green);
        Assert.Equal(0.6, set.Color.Blue);
        Assert.Equal(0.1, set.Scattering.DensityContribution);
        Assert.Equal(0.4, set.Scattering.Density);
        Assert.Equal(0.05, set.Scattering.PhaseFunctionContribution);
        Assert.Equal(0.6, set.Scattering.PhaseFunction);
        Assert.Equal(2.0, set.Scattering.SamplingRepartitionRangeFactor);
        Assert.Equal(0.3, set.Attenuation.SkyContribution);
        Assert.Equal(0.5, set.Attenuation.SunlightContribution);
        Assert.Equal(0.2, set.Attenuation.HorizonContribution);
    }

    [Fact]
    public void Read_rejects_non_voli_records()
    {
        var reader = ReaderWith();
        Assert.Null(VolumetricLightingSet.Read(reader, "00010001:Fallout4.esm", Paths));
        Assert.Null(VolumetricLightingSet.Read(reader, "missing", Paths));
    }

    [Fact]
    public void ReadForWeather_follows_the_weather_link()
    {
        var set = VolumetricLightingSet.ReadForWeather(ReaderWith(), "00010001:Fallout4.esm", Paths, WeatherLink);
        Assert.NotNull(set);
        Assert.Equal("00020001:Fallout4.esm", set.FormKey);
    }

    [Fact]
    public void ReadForWeather_rejects_non_weather_and_missing_link()
    {
        var reader = ReaderWith();
        Assert.Null(VolumetricLightingSet.ReadForWeather(reader, "00020001:Fallout4.esm", Paths, WeatherLink));
        Assert.Null(VolumetricLightingSet.ReadForWeather(reader, "00010001:Fallout4.esm", Paths, null));
        Assert.Null(VolumetricLightingSet.ReadForWeather(reader, "00010001:Fallout4.esm", Paths, "WTHR\\\\Missing"));
    }

    [Fact]
    public void Number_returns_null_for_garbage_and_missing()
    {
        var reader = ReaderWith();
        Assert.Null(VolumetricLightingSet.Number(reader, "00020001:Fallout4.esm", "VOLI\\\\Missing"));
        Assert.Equal(1.5, VolumetricLightingSet.Number(reader, "00020001:Fallout4.esm", Paths.Scattering.Intensity));
        Assert.Null(VolumetricLightingSet.Number(reader, "00020001:Fallout4.esm", ""));
    }

    [Fact]
    public void Snapshot_effective_values_follow_contributions()
    {
        var set = VolumetricLightingSet.Read(ReaderWith(), "00020001:Fallout4.esm", Paths);
        var snapshot = VolumetricLightingService.ToSnapshot(set!, "00010001:Fallout4.esm", false);
        Assert.True(snapshot.IsVolumetricEnabled());
        Assert.Equal(0.4 * 1.1 * 1.5, snapshot.EffectiveDensity(), 9);
        Assert.Equal(0.65, snapshot.EffectivePhase(), 9);
        Assert.Equal(0.5, snapshot.EffectiveSkyAffect(), 9);
        Assert.Equal(0.45, snapshot.EffectiveAmbientInject(), 9);
        Assert.Equal(0.75, snapshot.EffectiveGiInject(), 9);
        Assert.Equal((0.8, 0.7, 0.6), snapshot.EffectiveAlbedo());
        var interior = snapshot with { IsInterior = true };
        Assert.False(interior.IsVolumetricEnabled());
        Assert.Equal(0.0, interior.EffectiveDensity());
    }

    [Fact]
    public void Service_resolves_and_caches_weather_volumetric()
    {
        var reader = ReaderWith();
        var service = new VolumetricLightingService(() => reader);
        Assert.True(service.RefreshVolumetricLightingForWeather("00010001:Fallout4.esm"));
        Assert.NotNull(service.GetCurrentVolumetricLighting());
        Assert.Equal("00020001:Fallout4.esm", service.Current!.Value.VolumetricFormKey);
        Assert.True(service.TryGetVolumetricLightingForWeather("00010001:Fallout4.esm", out var snapshot));
        Assert.NotNull(snapshot);
        service.ClearVolumetricLighting();
        Assert.Null(service.GetCurrentVolumetricLighting());
    }

    [Fact]
    public void Service_handles_missing_reader_and_bad_keys()
    {
        var empty = new VolumetricLightingService(() => null);
        Assert.False(empty.TryGetVolumetricLightingForWeather("00010001:Fallout4.esm", out var snapshot));
        Assert.Null(snapshot);
        Assert.False(empty.TryGetVolumetricLighting("", out _));
        var missing = new VolumetricLightingService(() => ReaderWith());
        Assert.False(missing.RefreshVolumetricLightingForWeather("missing"));
        Assert.Null(missing.Current);
    }

    [Fact]
    public void Missing_service_is_inert()
    {
        IVolumetricLightingService service = MissingVolumetricLightingService.Instance;
        Assert.Null(service.GetCurrentVolumetricLighting());
        Assert.False(service.TryGetVolumetricLightingForWeather("x", out var snapshot));
        Assert.Null(snapshot);
        Assert.False(service.RefreshVolumetricLightingForWeather("x"));
        service.ClearVolumetricLighting();
    }

    [Fact]
    public void Paths_all_lists_every_field()
    {
        var all = Paths.All();
        Assert.Equal(13, all.Count);
        Assert.Contains(Paths.Scattering.Intensity, all);
        Assert.Contains(Paths.Attenuation.Horizon, all);
    }

    [Fact]
    public void Paths_ok_requires_intensity()
    {
        Assert.True(Paths.Ok);
        var broken = Paths with { Scattering = Paths.Scattering with { Intensity = "" } };
        Assert.False(broken.Ok);
    }
}
