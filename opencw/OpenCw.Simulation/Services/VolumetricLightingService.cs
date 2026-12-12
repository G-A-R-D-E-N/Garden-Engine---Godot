using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Lighting;

public sealed class VolumetricLightingService : IVolumetricLightingService
{
    private readonly Func<IRecordReader?> _readerSource;

    public VolumetricLightingService(Func<IRecordReader?> readerSource)
    {
        _readerSource = readerSource ?? throw new ArgumentNullException(nameof(readerSource));
    }

    public VolumetricLightingSnapshot? Current { get; private set; }

    public VolumetricLightingSnapshot? GetCurrentVolumetricLighting() => Current;

    public bool TryGetVolumetricLightingForWeather(string weatherKey, out VolumetricLightingSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(weatherKey)) return false;
        var reader = _readerSource();
        if (reader is null) return false;
        if (VolumetricLightingSet.ReadForWeather(reader, weatherKey) is not { } set) return false;
        snapshot = ToSnapshot(set, weatherKey, Current?.IsInterior ?? false);
        return true;
    }

    public bool TryGetVolumetricLighting(string volumetricKey, out VolumetricLightingSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(volumetricKey)) return false;
        var reader = _readerSource();
        if (reader is null) return false;
        if (VolumetricLightingSet.Read(reader, volumetricKey) is not { } set) return false;
        snapshot = ToSnapshot(set, Current?.WeatherFormKey, Current?.IsInterior ?? false);
        return true;
    }

    public bool RefreshVolumetricLightingForWeather(string weatherKey)
    {
        if (!TryGetVolumetricLightingForWeather(weatherKey, out var snapshot) || snapshot is null) return false;
        Current = snapshot;
        WeatherHistory.Add(weatherKey);
        return true;
    }

    public void ClearVolumetricLighting()
    {
        Current = null;
        WeatherHistory.Clear();
    }

    public void SetInterior(bool interior)
    {
        if (Current is { } snapshot) Current = snapshot with { IsInterior = interior };
    }

    public List<string> WeatherHistory { get; } = [];

    public static VolumetricLightingSnapshot ToSnapshot(VolumetricLightingSet set, string? weatherKey, bool isInterior)
    {
        ArgumentNullException.ThrowIfNull(set);
        return new VolumetricLightingSnapshot(set.FormKey, weatherKey, set.Color, set.Scattering, set.Attenuation, isInterior);
    }

    public static VolumetricLightingSnapshot ToSnapshot(VolumetricLightingSnapshot source, bool isInterior) => source with { IsInterior = isInterior };
}
