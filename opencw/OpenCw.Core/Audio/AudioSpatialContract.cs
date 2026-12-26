using System;
using System.Threading;

namespace OpenCommonwealth.Services.Audio;

public enum AudioSpatialClass
{
    DiegeticWorld,
    NonDiegeticMusic,
    NonDiegeticUi,
    NonDiegeticPipBoy,
    NonDiegeticVoice2D,
    NonDiegeticUnderwater,
}

public enum AudioRayPriority
{
    Tier1Critical,
    Tier2Standard,
    Tier3Ambient,
}

public enum SpatialAudioMode
{
    Off,
    BasicOcclusion,
    RayTraced,
}

public enum SpatialAudioQuality
{
    Low,
    Medium,
    High,
}

public static class AudioBusNames
{
    public const string Master = "Master";
    public const string Music = "Music";
    public const string Effects = "Effects";
    public const string EffectsDry = "EffectsDry";
    public const string Voice = "Voice";
    public const string Ui = "Ui";
    public const string PipBoy = "PipBoy";
    public const string Voice2D = "Voice2D";
    public const string Underwater = "Underwater";
    public const string Movie = "Movie";

    public static readonly string[] DiegeticBuses = [Effects, EffectsDry, Voice];

    public static readonly string[] BypassBuses = [Music, Ui, PipBoy, Voice2D, Underwater];
}

public readonly record struct AudioRayBudget(
    int MaxEmitterRaysPerFrame,
    int EnvironmentRaysPerFrame,
    int MaxWallPenetrations,
    int DiffractionProbes,
    float Tier1Hz,
    float Tier2Hz,
    float Tier3Hz,
    float CacheMoveThresholdMeters);

public readonly record struct AudioRayTelemetrySnapshot(
    SpatialAudioMode Mode,
    SpatialAudioQuality Quality,
    int ActiveTracedEmitters,
    int Tier1Count,
    int Tier2Count,
    int Tier3Count,
    long NonDiegeticBypassCount,
    int RaysCastLastFrame,
    float FrameCostMs,
    float EmaCostMs,
    float PeakCostMs,
    float OpenSkyRatio,
    float MeanFreePathMeters,
    float EstimatedVolumeM3,
    float EstimatedRt60Seconds,
    int ActiveReflectionTaps,
    float ShelterFactor);

public static class AudioSpatialPolicy
{
    public static bool IsRayTraced(AudioSpatialClass spatialClass) =>
        spatialClass == AudioSpatialClass.DiegeticWorld;

    public static bool IsDiegeticBus(string? busName) =>
        string.Equals(busName, AudioBusNames.Effects, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.EffectsDry, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.Voice, StringComparison.OrdinalIgnoreCase);

    public static bool IsBypassBus(string? busName) =>
        string.Equals(busName, AudioBusNames.Music, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.Ui, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.PipBoy, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.Voice2D, StringComparison.OrdinalIgnoreCase)
        || string.Equals(busName, AudioBusNames.Underwater, StringComparison.OrdinalIgnoreCase);

    public static string BusFor(AudioSpatialClass spatialClass, bool isVoice = false) => spatialClass switch
    {
        AudioSpatialClass.DiegeticWorld => isVoice ? AudioBusNames.Voice : AudioBusNames.Effects,
        AudioSpatialClass.NonDiegeticMusic => AudioBusNames.Music,
        AudioSpatialClass.NonDiegeticUi => AudioBusNames.Ui,
        AudioSpatialClass.NonDiegeticPipBoy => AudioBusNames.PipBoy,
        AudioSpatialClass.NonDiegeticVoice2D => AudioBusNames.Voice2D,
        AudioSpatialClass.NonDiegeticUnderwater => AudioBusNames.Underwater,
        _ => AudioBusNames.Ui,
    };

    public static bool TryValidateEmitter(AudioSpatialClass spatialClass, string? busName, bool is3D, out string reason)
    {
        if (string.IsNullOrWhiteSpace(busName))
        {
            reason = "Audio bus name is empty.";
            return false;
        }
        if (spatialClass == AudioSpatialClass.DiegeticWorld)
        {
            if (!IsDiegeticBus(busName))
            {
                reason = $"Diegetic emitter routed to non-diegetic bus '{busName}'.";
                return false;
            }
            reason = string.Empty;
            return true;
        }
        if (is3D)
        {
            reason = $"Non-diegetic class '{spatialClass}' must not use a 3D ray-traced emitter.";
            return false;
        }
        if (IsDiegeticBus(busName))
        {
            reason = $"Non-diegetic class '{spatialClass}' must never route to ray-traced bus '{busName}'.";
            return false;
        }
        string expected = BusFor(spatialClass);
        if (!string.Equals(busName, expected, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Non-diegetic class '{spatialClass}' expected bus '{expected}', got '{busName}'.";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    public static AudioRayBudget BudgetFor(SpatialAudioQuality quality) => quality switch
    {
        SpatialAudioQuality.Low => new AudioRayBudget(12, 2, 2, 2, 20f, 8f, 2f, 0.35f),
        SpatialAudioQuality.High => new AudioRayBudget(32, 6, 4, 4, 30f, 12f, 4f, 0.20f),
        _ => new AudioRayBudget(18, 4, 3, 3, 25f, 10f, 3f, 0.25f),
    };

    public static float IntervalSeconds(AudioRayPriority priority, in AudioRayBudget budget)
    {
        float hz = priority switch
        {
            AudioRayPriority.Tier1Critical => budget.Tier1Hz,
            AudioRayPriority.Tier2Standard => budget.Tier2Hz,
            _ => budget.Tier3Hz,
        };
        return hz > 0f ? 1f / hz : 0.25f;
    }

    public static AudioSpatialClass ClassifyBypassBus(string? busName)
    {
        if (string.Equals(busName, AudioBusNames.Music, StringComparison.OrdinalIgnoreCase))
            return AudioSpatialClass.NonDiegeticMusic;
        if (string.Equals(busName, AudioBusNames.PipBoy, StringComparison.OrdinalIgnoreCase))
            return AudioSpatialClass.NonDiegeticPipBoy;
        if (string.Equals(busName, AudioBusNames.Voice2D, StringComparison.OrdinalIgnoreCase))
            return AudioSpatialClass.NonDiegeticVoice2D;
        if (string.Equals(busName, AudioBusNames.Underwater, StringComparison.OrdinalIgnoreCase))
            return AudioSpatialClass.NonDiegeticUnderwater;
        return AudioSpatialClass.NonDiegeticUi;
    }
}

public sealed class AudioRayTelemetry
{
    public static AudioRayTelemetry Shared { get; } = new();

    private long _bypassCount;
    private AudioRayTelemetrySnapshot _snapshot = new(
        SpatialAudioMode.RayTraced,
        SpatialAudioQuality.Medium,
        0,
        0,
        0,
        0,
        0,
        0,
        0f,
        0f,
        0f,
        1f,
        30f,
        0f,
        0.1f,
        0,
        0f);

    public long NonDiegeticBypassCount => Interlocked.Read(ref _bypassCount);

    public AudioRayTelemetrySnapshot Snapshot => _snapshot;

    public void RecordNonDiegeticBypass(AudioSpatialClass spatialClass)
    {
        if (!AudioSpatialPolicy.IsRayTraced(spatialClass))
            Interlocked.Increment(ref _bypassCount);
    }

    public void Publish(in AudioRayTelemetrySnapshot snapshot)
    {
        _snapshot = snapshot with { NonDiegeticBypassCount = Interlocked.Read(ref _bypassCount) };
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _bypassCount, 0);
        _snapshot = new AudioRayTelemetrySnapshot(
            _snapshot.Mode,
            _snapshot.Quality,
            0,
            0,
            0,
            0,
            0,
            0,
            0f,
            0f,
            0f,
            1f,
            30f,
            0f,
            0.1f,
            0,
            0f);
    }
}
