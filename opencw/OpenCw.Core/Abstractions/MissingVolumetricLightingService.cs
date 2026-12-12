namespace OpenCommonwealth.Core;

public sealed class MissingVolumetricLightingService : IVolumetricLightingService
{
    public static readonly MissingVolumetricLightingService Instance = new();

    public VolumetricLightingSnapshot? GetCurrentVolumetricLighting() => null;

    public bool TryGetVolumetricLightingForWeather(string weatherKey, out VolumetricLightingSnapshot? snapshot)
    {
        snapshot = null;
        return false;
    }

    public bool TryGetVolumetricLighting(string volumetricKey, out VolumetricLightingSnapshot? snapshot)
    {
        snapshot = null;
        return false;
    }

    public bool RefreshVolumetricLightingForWeather(string weatherKey) => false;

    public void ClearVolumetricLighting()
    {
    }
}
