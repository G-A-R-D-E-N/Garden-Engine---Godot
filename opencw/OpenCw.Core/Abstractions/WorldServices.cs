using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public readonly record struct WeatherAtmosphereSnapshot(
    string? WeatherFormKey,
    double CloudCoverage,
    double FogNear,
    double FogFar,
    double SunElevationDeg,
    double SunAzimuthDeg,
    double SunLux,
    double MoonLux,
    double SkyLuminance,
    bool IsInterior,
    double GameHour,
    EngineVector3 SurfaceWindMps = default,
    double FogDensityPerM = 0.0);

public readonly record struct CellLightDescriptor(
    string LightKey,
    EngineVector3 Position,
    double Range,
    double IntensityLux,
    uint ColorRgba,
    bool CastsShadows,
    bool IsEnabled,
    bool IsFlickering);

public readonly record struct PocketProbeDescriptor(
    string ProbeKey,
    EngineVector3 Center,
    EngineVector3 HalfExtents,
    double BlendDistance,
    bool IsInterior,
    bool IsOpen);

public readonly record struct WaterSurfaceSample(
    bool HasWater,
    double SurfaceHeight,
    double Depth,
    EngineVector3 FlowVelocity,
    string? WaterTypeKey);

public interface IWorldQueryService
{
    bool CellExists(string cellKey);
    string? GetCurrentCellKey();
    string? GetCurrentWorldspaceKey();
    bool TryGetReferencePosition(string refKey, out EngineVector3 position);
    bool TryGetReferenceTransform(string refKey, out EngineTransform transform);
    bool IsReferenceEnabled(string refKey);
    bool IsReferenceLoaded(string refKey);
    bool IsDoorLocked(string doorRefKey);
    int GetLockLevel(string doorRefKey);
    bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey);
    double GetDistance(string fromRefKey, string toRefKey);
    bool IsPluginInstalled(string pluginName);
    double GetGlobalValue(string globalKey);
    bool IsActivationBlocked(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldQueryService.IsActivationBlocked", "no activation block source is connected", RefusalReason.MissingService);
    bool IsNoFavorAllowed(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldQueryService.IsNoFavorAllowed", "no favor-allowed source is connected", RefusalReason.MissingService);
    bool CanFastTravelToMarker(string markerRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldQueryService.CanFastTravelToMarker", "no map marker source is connected", RefusalReason.MissingService);
    string? GetLinkedReference(string refKey, string? keywordKey = null) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldQueryService.GetLinkedReference", "no linked reference source is connected", RefusalReason.MissingService);
    int GetOpenState(string refKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldQueryService.GetOpenState", "no open state source is connected", RefusalReason.MissingService);
    IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null);
}

public interface IWorldMutationService
{
    bool SetReferenceEnabled(string refKey, bool enabled, bool fadeIn);
    bool MoveReferenceTo(string refKey, string targetRefKey, EngineVector3 offset, bool matchRotation);
    bool MoveReferenceToPosition(string refKey, string cellKey, EngineTransform transform);
    string? PlaceAtReference(string anchorRefKey, string formKey, int count, bool forcePersist, bool initiallyDisabled);
    bool DeleteReference(string refKey);
    bool SetDoorLocked(string doorRefKey, bool locked, bool isLockOperation);
    bool SetLockLevel(string doorRefKey, int lockLevel);
    bool MergeNamingRules(string targetKey, string sourceKey) => false;
    bool SetOpenState(string refKey, bool open, bool immediate);
    bool SetActivateTextOverride(string refKey, string? text);
    bool SetGlobalValue(string globalKey, double value);
    void PreloadTargetArea(string refKey);
    bool ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly);
    bool SetActivationBlocked(string refKey, bool blocked, bool hideActivateText) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldMutationService.SetActivationBlocked", "no activation block sink is connected", RefusalReason.MissingService);
    bool SetNoFavorAllowed(string refKey, bool noFavorAllowed) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldMutationService.SetNoFavorAllowed", "no favor-allowed sink is connected", RefusalReason.MissingService);
    bool RequestFastTravel(string destinationRefKey) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldMutationService.RequestFastTravel", "no fast travel sink is connected", RefusalReason.MissingService);
    bool AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldMutationService.AddMapMarkerToMap", "no map marker sink is connected", RefusalReason.MissingService);
    bool SetMapMarkerFastTravel(string markerRefKey, bool enabled) => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IWorldMutationService.SetMapMarkerFastTravel", "no map marker sink is connected", RefusalReason.MissingService);
}

public interface IEnvironmentAtmosphereQuery
{
    WeatherAtmosphereSnapshot GetCurrentAtmosphere();
    bool TryGetCurrentWeatherKey(out string? weatherKey);
    double GetCurrentGameHour();
    bool InteriorViewActive();
    EngineVector3 SurfaceWindVector() => GetCurrentAtmosphere().SurfaceWindMps;
    double FogDensityPerMeter() => GetCurrentAtmosphere().FogDensityPerM;
}

public interface ICellLightSink
{
    void RegisterCellLights(string cellKey, IReadOnlyList<CellLightDescriptor> lights);
    void UpdateCellLightState(string lightKey, bool enabled, double intensityScale = 1.0);
    void ClearCellLights(string cellKey);
}

public interface IPocketProbeSink
{
    void RegisterPocketProbes(string cellKey, IReadOnlyList<PocketProbeDescriptor> probes);
    void SetSkyStandInLuminance(double storageLuminance);
    void ResetSkyStandInLuminance();
    void InvalidatePocketProbes(bool interiorOnly);
}

public readonly record struct VolumetricColor(double Contribution, double Red, double Green, double Blue);

public readonly record struct VolumetricScattering(
    double Intensity,
    double DensityContribution,
    double Density,
    double PhaseFunctionContribution,
    double PhaseFunction,
    double SamplingRepartitionRangeFactor);

public readonly record struct VolumetricAttenuation(
    double SkyContribution,
    double SunlightContribution,
    double HorizonContribution);

public readonly record struct VolumetricLightingSnapshot(
    string? VolumetricFormKey,
    string? WeatherFormKey,
    VolumetricColor Color,
    VolumetricScattering Scattering,
    VolumetricAttenuation Attenuation,
    bool IsInterior)
{
    public double Intensity => Scattering.Intensity;

    public double AttenuationSkyContribution => Attenuation.SkyContribution;

    public double AttenuationSunlightContribution => Attenuation.SunlightContribution;

    public double AttenuationHorizonContribution => Attenuation.HorizonContribution;

    public double SamplingRepartitionRangeFactor => Scattering.SamplingRepartitionRangeFactor;

    public bool IsVolumetricEnabled() => !IsInterior && Scattering.Intensity > 0.0 && Scattering.Density > 0.0;

    public double EffectiveDensity() => IsVolumetricEnabled() ? Scattering.Density * (1.0 + Scattering.DensityContribution) * Scattering.Intensity : 0.0;

    public double EffectivePhase() => Scattering.PhaseFunction + Scattering.PhaseFunctionContribution;

    public double EffectiveSkyAffect() => Attenuation.SkyContribution + Attenuation.HorizonContribution;

    public double EffectiveAmbientInject() => Attenuation.SkyContribution * Scattering.Intensity;

    public double EffectiveGiInject() => Attenuation.SunlightContribution * Scattering.Intensity;

    public (double R, double G, double B) EffectiveAlbedo() => (Color.Red, Color.Green, Color.Blue);
}

public interface IVolumetricLightingService
{
    VolumetricLightingSnapshot? GetCurrentVolumetricLighting();
    bool TryGetVolumetricLightingForWeather(string weatherKey, out VolumetricLightingSnapshot? snapshot);
    bool TryGetVolumetricLighting(string volumetricKey, out VolumetricLightingSnapshot? snapshot);
    bool RefreshVolumetricLightingForWeather(string weatherKey);
    void ClearVolumetricLighting();
}

public interface IWaterSurfaceHost
{
    WaterSurfaceSample SampleWaterAt(EngineVector3 worldPosition);
    bool TryGetWaterHeight(double worldX, double worldZ, out double height);
    bool IsSubmerged(EngineVector3 worldPosition);
}
