using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public enum CrowdTier { Animated, Frozen, Hidden }

public enum NoiseKind { Footstep, Combat }

public enum PerceptionSense { Sight, Hearing }

public readonly record struct NoiseEvent(Vector3 Position, float Loudness, NoiseKind Kind, string? SourceRefKey, string? SoundKey = null);

public readonly record struct PerceptionEvent(string ObserverRefKey, PerceptionSense Sense, Vector3 Position, string? SubjectRefKey, NoiseKind? Noise);

public static class PerceptionBus
{
    public static float FootstepLoudness => PerceptionSettings.Current.FootstepLoudness;
    public static float SneakFootstepLoudness => PerceptionSettings.Current.SneakFootstepLoudness;
    public static float RunFootstepLoudness => PerceptionSettings.Current.RunFootstepLoudness;
    public static float CombatLoudness => PerceptionSettings.Current.CombatLoudness;

    public static event Action<NoiseEvent>? Noise;
    public static event Action<PerceptionEvent>? Perceived;

    public static void EmitNoise(NoiseEvent noise)
    {
        if (!float.IsFinite(noise.Loudness) || noise.Loudness <= 0f) return;
        Noise?.Invoke(noise);
    }

    public static void Report(PerceptionEvent perceived) => Perceived?.Invoke(perceived);
}

public static class PerceptionSettings
{
    private static StealthTunables _current = StealthTunables.Default;
    private static int _session = -1;

    public static StealthTunables Current
    {
        get
        {
            if (GameLoader.HasLoadOrder && GameLoader.SessionId != _session)
                Refresh();
            return _current;
        }
    }

    public static StealthTunables Refresh()
    {
        _session = GameLoader.SessionId;
        _current = PlayRecordAccess.TryReadActiveRecords(records => WeaponRecords.StealthTunables(records), out var tunables)
            ? tunables
            : StealthTunables.Default;
        return _current;
    }

    internal static void InstallForTests(StealthTunables tunables)
    {
        _current = tunables;
        _session = GameLoader.SessionId;
    }

    internal static void ResetForTests()
    {
        _current = StealthTunables.Default;
        _session = -1;
    }
}

public readonly record struct PerceptionProfile(float SightRange, float FovDegrees, float HearingScale, double MemorySeconds)
{
    public const float DefaultSightRange = 20f;
    public const float DefaultFovDegrees = 120f;
    public const float DefaultHearingScale = 1f;
    public const double DefaultMemorySeconds = 8.0;
    public const float OmniFovDegrees = 360f;

    public static readonly PerceptionProfile Humanoid = new(DefaultSightRange, DefaultFovDegrees, DefaultHearingScale, DefaultMemorySeconds);
}

public static class PerceptionMath
{
    public const double SightInterval = 0.25;
    public const double FrozenIntervalScale = 4.0;
    public const double HiddenIntervalScale = 16.0;
    public const float EyeHeight = 1.6f;
    public const float TargetHeight = 1.0f;
    public static float AlertThreshold => 1f;

    public static double IntervalScale(CrowdTier tier) => tier switch
    {
        CrowdTier.Frozen => FrozenIntervalScale,
        CrowdTier.Hidden => HiddenIntervalScale,
        _ => 1.0,
    };

    public static bool InFieldOfView(Vector3 eye, Vector3 forward, Vector3 aim, float fovDegrees)
    {
        if (fovDegrees >= PerceptionProfile.OmniFovDegrees) return true;
        if (fovDegrees <= 0f) return false;
        var toAim = aim - eye;
        if (toAim.LengthSquared() < 1e-6f || forward.LengthSquared() < 1e-6f) return true;
        return forward.Normalized().Dot(toAim.Normalized()) >= Mathf.Cos(Mathf.DegToRad(fovDegrees * 0.5f));
    }

    public static bool InSight(Vector3 eye, Vector3 forward, Vector3 aim, PerceptionProfile profile) =>
        eye.DistanceTo(aim) <= profile.SightRange && InFieldOfView(eye, forward, aim, profile.FovDegrees);

    public static float HeardLevel(float distance, float radius) =>
        radius <= 0f || distance >= radius ? 0f : 1f - distance / radius;

    public static float LightLevel(float sceneLight, float playerLightLevel)
    {
        float scene = float.IsFinite(sceneLight) ? Mathf.Clamp(sceneLight, 0f, 1f) : 0f;
        float player = float.IsFinite(playerLightLevel) ? Mathf.Clamp(playerLightLevel, 0f, 1f) : 0f;
        return Mathf.Max(scene, player);
    }

    public static float HeardLevel(StealthTunables tunables, HearingQuery query)
        => StealthTracker.HearingGain(tunables, query);
}
