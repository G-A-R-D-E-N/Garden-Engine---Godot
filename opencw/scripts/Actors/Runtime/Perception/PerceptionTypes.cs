using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public enum NoiseKind { Footstep, Combat }

public enum PerceptionSense { Sight, Hearing }

public readonly record struct NoiseEvent(Vector3 Position, float Loudness, NoiseKind Kind, string? SourceRefKey);

public readonly record struct PerceptionEvent(string ObserverRefKey, PerceptionSense Sense, Vector3 Position, string? SubjectRefKey, NoiseKind? Noise);

public static class PerceptionBus
{
    public const float FootstepLoudness = 8f;
    public const float SneakFootstepLoudness = 2f;
    public const float RunFootstepLoudness = 16f;
    public const float CombatLoudness = 35f;

    public static event Action<NoiseEvent>? Noise;
    public static event Action<PerceptionEvent>? Perceived;

    public static void EmitNoise(NoiseEvent noise)
    {
        if (!float.IsFinite(noise.Loudness) || noise.Loudness <= 0f) return;
        Noise?.Invoke(noise);
    }

    public static void Report(PerceptionEvent perceived) => Perceived?.Invoke(perceived);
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
    public const float AlertThreshold = 0.5f;
    public const float HearingAwarenessGain = 1f;
    public const float AwarenessDecayPerSecond = 0.1f;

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
}
