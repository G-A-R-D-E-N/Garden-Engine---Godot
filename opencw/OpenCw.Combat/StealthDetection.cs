using System;

namespace OpenCommonwealth.Services.Combat;

public enum StealthState
{
    Hidden,
    Caution,
    Danger,
}

public readonly record struct SightQuery(
    float LightLevel,
    float TargetSpeed,
    float DistanceMeters,
    float SightRangeMeters,
    bool FromPlayer,
    bool TargetSneaking,
    bool Exterior);

public readonly record struct HearingQuery(
    float Loudness,
    float DistanceMeters,
    bool LineOfSight,
    bool FromPlayer);

internal static class TunableMath
{
    internal static float PositiveOr(float value, float fallback)
        => float.IsFinite(value) && value > 0f ? value : fallback;

    internal static float FiniteOr(float value, float fallback)
        => float.IsFinite(value) ? value : fallback;

    internal static float Clamp01(float value)
        => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}

public readonly record struct SightBaseTunables(
    float BaseValue,
    float VisualMinValue,
    float AlertMod,
    float MaxDistance)
{
    public static SightBaseTunables Sanitize(SightBaseTunables value, SightBaseTunables fallback)
        => new(
            TunableMath.PositiveOr(value.BaseValue, fallback.BaseValue),
            TunableMath.PositiveOr(value.VisualMinValue, fallback.VisualMinValue),
            TunableMath.FiniteOr(value.AlertMod, fallback.AlertMod),
            TunableMath.PositiveOr(value.MaxDistance, fallback.MaxDistance));

    public float AlertFactor => AlertMod > 0f ? 1f + AlertMod / 100f : 1f;

    public float BaseRate => BaseValue / VisualMinValue * AlertFactor;

    public float CautionThreshold() => float.IsFinite(VisualMinValue) && VisualMinValue > 0f
        ? TunableMath.Clamp01(BaseValue / VisualMinValue)
        : 0f;
}

public readonly record struct SightFactorTunables(
    float LightMult,
    float RunningMult,
    float DistanceAttenuationExponent,
    float DetectionSneakLightMod)
{
    public static SightFactorTunables Sanitize(SightFactorTunables value, SightFactorTunables fallback)
        => new(
            TunableMath.PositiveOr(value.LightMult, fallback.LightMult),
            TunableMath.PositiveOr(value.RunningMult, fallback.RunningMult),
            TunableMath.PositiveOr(value.DistanceAttenuationExponent, fallback.DistanceAttenuationExponent),
            TunableMath.FiniteOr(value.DetectionSneakLightMod, fallback.DetectionSneakLightMod));

    public float DarkFloor => TunableMath.Clamp01(1f - LightMult);
}

public readonly record struct SightTunables(SightBaseTunables Base, SightFactorTunables Factors)
{
    public static SightTunables Sanitize(SightTunables value, SightTunables fallback)
        => new(
            SightBaseTunables.Sanitize(value.Base, fallback.Base),
            SightFactorTunables.Sanitize(value.Factors, fallback.Factors));

    public float DecayPerSecond => Base.BaseRate * Factors.DarkFloor;
}

public readonly record struct SoundBaseTunables(
    float SoundsMult,
    float SoundLosMult,
    float SoundThreshold,
    float PlayerDetectionMult)
{
    public static SoundBaseTunables Sanitize(SoundBaseTunables value, SoundBaseTunables fallback)
        => new(
            TunableMath.PositiveOr(value.SoundsMult, fallback.SoundsMult),
            TunableMath.PositiveOr(value.SoundLosMult, fallback.SoundLosMult),
            TunableMath.PositiveOr(value.SoundThreshold, fallback.SoundThreshold),
            TunableMath.PositiveOr(value.PlayerDetectionMult, fallback.PlayerDetectionMult));
}

public readonly record struct SoundRangeTunables(
    float ExteriorDistanceMult,
    float LightExteriorMult,
    float SplashSoundMedium,
    float SplashSoundHeavy)
{
    public static SoundRangeTunables Sanitize(SoundRangeTunables value, SoundRangeTunables fallback)
        => new(
            TunableMath.PositiveOr(value.ExteriorDistanceMult, fallback.ExteriorDistanceMult),
            TunableMath.PositiveOr(value.LightExteriorMult, fallback.LightExteriorMult),
            TunableMath.PositiveOr(value.SplashSoundMedium, fallback.SplashSoundMedium),
            TunableMath.PositiveOr(value.SplashSoundHeavy, fallback.SplashSoundHeavy));
}

public readonly record struct SoundTunables(SoundBaseTunables Base, SoundRangeTunables Range)
{
    public static SoundTunables Sanitize(SoundTunables value, SoundTunables fallback)
        => new(
            SoundBaseTunables.Sanitize(value.Base, fallback.Base),
            SoundRangeTunables.Sanitize(value.Range, fallback.Range));
}

public readonly record struct StealthTunables(SightTunables Sight, SoundTunables Sound)
{
    public static StealthTunables Default => StealthTunablesFactory.Default;

    public float BaseValue => Sight.Base.BaseValue;
    public float LightMult => Sight.Factors.LightMult;
    public float RunningMult => Sight.Factors.RunningMult;
    public float DistanceAttenuationExponent => Sight.Factors.DistanceAttenuationExponent;
    public float DetectionSneakLightMod => Sight.Factors.DetectionSneakLightMod;
    public float VisualMinValue => Sight.Base.VisualMinValue;
    public float MaxDistance => Sight.Base.MaxDistance;
    public float AlertMod => Sight.Base.AlertMod;
    public float SoundLosMult => Sound.Base.SoundLosMult;
    public float SoundsMult => Sound.Base.SoundsMult;
    public float ExteriorDistanceMult => Sound.Range.ExteriorDistanceMult;
    public float LightExteriorMult => Sound.Range.LightExteriorMult;
    public float PlayerDetectionMult => Sound.Base.PlayerDetectionMult;
    public float SplashSoundMedium => Sound.Range.SplashSoundMedium;
    public float SplashSoundHeavy => Sound.Range.SplashSoundHeavy;
    public float SoundThreshold => Sound.Base.SoundThreshold;

    public float CombatLoudness => SoundThreshold;

    public float FootstepLoudness => SoundThreshold * SoundsMult;

    public float SneakFootstepLoudness => FootstepLoudness;

    public float RunFootstepLoudness => FootstepLoudness * RunningMult;

    public const string BaseValueSetting = "fSneakBaseValue";
    public const string PlayerDetectionBaseSetting = "fPlayerDetectionSneakBase";
    public const string LightMultSetting = "fSneakLightMult";
    public const string RunningMultSetting = "fSneakRunningMult";
    public const string DistanceAttenuationSetting = "fSneakDistanceAttenuationExponent";
    public const string DetectionSneakLightModSetting = "fDetectionSneakLightMod";
    public const string SoundLosMultSetting = "fSneakSoundLosMult";
    public const string SoundsMultSetting = "fSneakSoundsMult";
    public const string VisualMinValueSetting = "fSneakVisualMinValue";
    public const string MaxDistanceSetting = "fSneakMaxDistance";
    public const string AlertModSetting = "fSneakAlertMod";
    public const string ExteriorDistanceMultSetting = "fSneakExteriorDistanceMult";
    public const string LightExteriorMultSetting = "fSneakLightExteriorMult";
    public const string PlayerDetectionMultSetting = "fPlayerDetectionSneakMult";
    public const string SplashSoundMediumSetting = "fSplashSoundMedium";
    public const string SplashSoundHeavySetting = "fSplashSoundHeavy";
    public const string CombatStealthSoundThresholdSetting = "fCombatStealthPointSoundThreshold";

    public float AlertFactor => Sight.Base.AlertFactor;

    public static StealthTunables FromGmst(Func<string, float?> read)
        => StealthTunablesFactory.FromGmst(read);

    public float DecayPerSecond => Sight.DecayPerSecond;

    public float AwarenessDecayPerSecond => DecayPerSecond;

    public float CautionThreshold => Sight.Base.CautionThreshold();

    public bool IsCaution(float awareness) => awareness >= CautionThreshold;

    internal StealthTunables Sanitized()
    {
        StealthTunables fallback = Default;
        return new StealthTunables(
            SightTunables.Sanitize(Sight, fallback.Sight),
            SoundTunables.Sanitize(Sound, fallback.Sound));
    }
}

internal static class StealthTunablesFactory
{
    public static readonly StealthTunables Default = new(
        new SightTunables(
            new SightBaseTunables(
                BaseValue: 10f,
                VisualMinValue: 25f,
                AlertMod: 0f,
                MaxDistance: 4096f),
            new SightFactorTunables(
                LightMult: 0.33f,
                RunningMult: 2f,
                DistanceAttenuationExponent: 1f,
                DetectionSneakLightMod: 15f)),
        new SoundTunables(
            new SoundBaseTunables(
                SoundsMult: 1f,
                SoundLosMult: 0.4f,
                SoundThreshold: 25f,
                PlayerDetectionMult: 0.4f),
            new SoundRangeTunables(
                ExteriorDistanceMult: 1.25f,
                LightExteriorMult: 0.5f,
                SplashSoundMedium: 20f,
                SplashSoundHeavy: 35f)));

    public static StealthTunables FromGmst(Func<string, float?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        StealthTunables fallback = Default;
        float baseValue = Pick(read, StealthTunables.BaseValueSetting, float.NaN);
        if (float.IsNaN(baseValue))
            baseValue = Pick(read, StealthTunables.PlayerDetectionBaseSetting, fallback.BaseValue);
        return new StealthTunables(
            SightFrom(read, fallback.Sight, baseValue),
            SoundFrom(read, fallback.Sound));
    }

    private static SightTunables SightFrom(Func<string, float?> read, SightTunables fallback, float baseValue)
        => new(
            new SightBaseTunables(
                BaseValue: baseValue,
                VisualMinValue: Pick(read, StealthTunables.VisualMinValueSetting, fallback.Base.VisualMinValue),
                AlertMod: Pick(read, StealthTunables.AlertModSetting, fallback.Base.AlertMod),
                MaxDistance: Pick(read, StealthTunables.MaxDistanceSetting, fallback.Base.MaxDistance)),
            new SightFactorTunables(
                LightMult: Pick(read, StealthTunables.LightMultSetting, fallback.Factors.LightMult),
                RunningMult: Pick(read, StealthTunables.RunningMultSetting, fallback.Factors.RunningMult),
                DistanceAttenuationExponent: Pick(read, StealthTunables.DistanceAttenuationSetting, fallback.Factors.DistanceAttenuationExponent),
                DetectionSneakLightMod: Pick(read, StealthTunables.DetectionSneakLightModSetting, fallback.Factors.DetectionSneakLightMod)));

    private static SoundTunables SoundFrom(Func<string, float?> read, SoundTunables fallback)
        => new(
            new SoundBaseTunables(
                SoundsMult: Pick(read, StealthTunables.SoundsMultSetting, fallback.Base.SoundsMult),
                SoundLosMult: Pick(read, StealthTunables.SoundLosMultSetting, fallback.Base.SoundLosMult),
                SoundThreshold: Pick(read, StealthTunables.CombatStealthSoundThresholdSetting, fallback.Base.SoundThreshold),
                PlayerDetectionMult: Pick(read, StealthTunables.PlayerDetectionMultSetting, fallback.Base.PlayerDetectionMult)),
            new SoundRangeTunables(
                ExteriorDistanceMult: Pick(read, StealthTunables.ExteriorDistanceMultSetting, fallback.Range.ExteriorDistanceMult),
                LightExteriorMult: Pick(read, StealthTunables.LightExteriorMultSetting, fallback.Range.LightExteriorMult),
                SplashSoundMedium: Pick(read, StealthTunables.SplashSoundMediumSetting, fallback.Range.SplashSoundMedium),
                SplashSoundHeavy: Pick(read, StealthTunables.SplashSoundHeavySetting, fallback.Range.SplashSoundHeavy)));

    private static float Pick(Func<string, float?> read, string name, float fallback)
        => read(name) is { } value && float.IsFinite(value) ? value : fallback;
}

internal static class StealthFormula
{
    public static float SightGainPerSecond(StealthTunables tunables, SightQuery query)
    {
        if (!float.IsFinite(query.DistanceMeters) || query.DistanceMeters < 0f
            || !float.IsFinite(query.SightRangeMeters) || query.SightRangeMeters <= 0f)
            return 0f;
        float gain = tunables.Sight.Base.BaseRate
            * LightFactor(tunables, query)
            * MovementFactor(query.TargetSpeed, tunables.Sight.Factors.RunningMult)
            * ProximityFactor(tunables, query.DistanceMeters, SightRangeMeters(tunables, query));
        return float.IsFinite(gain) && gain > 0f ? gain : 0f;
    }

    public static float HearingGain(StealthTunables tunables, HearingQuery query)
    {
        if (!float.IsFinite(query.Loudness) || query.Loudness <= 0f
            || !float.IsFinite(query.DistanceMeters) || query.DistanceMeters < 0f)
            return 0f;
        float gain = LoudnessFactor(tunables, query) * DistanceFactor(tunables, query.DistanceMeters);
        return float.IsFinite(gain) && gain > 0f ? gain : 0f;
    }

    public static float MovementFactor(float speedMps, float runningMult)
    {
        if (!float.IsFinite(speedMps) || speedMps <= FootstepRules.SneakSpeed) return 1f;
        if (speedMps <= FootstepRules.RunSpeed) return 1f;
        return float.IsFinite(runningMult) && runningMult > 0f ? runningMult : 1f;
    }

    private static float SightRangeMeters(StealthTunables tunables, SightQuery query)
    {
        float range = query.SightRangeMeters * (query.FromPlayer ? tunables.Sound.Base.PlayerDetectionMult : 1f);
        if (query.Exterior) range *= tunables.Sound.Range.ExteriorDistanceMult;
        float cap = tunables.Sight.Base.MaxDistance / WorldScale.Fo4UnitsPerMeter;
        return Math.Min(range, cap);
    }

    private static float ProximityFactor(StealthTunables tunables, float distance, float range)
    {
        if (!float.IsFinite(range) || range <= 0f) return 0f;
        float normalized = Math.Clamp(distance / range, 0f, 1f);
        return 1f - MathF.Pow(normalized, tunables.Sight.Factors.DistanceAttenuationExponent);
    }

    private static float LightFactor(StealthTunables tunables, SightQuery query)
    {
        SightFactorTunables factors = tunables.Sight.Factors;
        float light = TunableMath.Clamp01(query.LightLevel);
        float factor = factors.DarkFloor + TunableMath.Clamp01(factors.LightMult) * light;
        if (query.Exterior) factor *= tunables.Sound.Range.LightExteriorMult;
        if (query.TargetSneaking) factor *= Math.Max(0f, 1f - factors.DetectionSneakLightMod / 100f);
        return TunableMath.Clamp01(factor);
    }

    private static float LoudnessFactor(StealthTunables tunables, HearingQuery query)
    {
        float mult = tunables.Sound.Base.SoundsMult;
        if (!query.LineOfSight) mult *= tunables.Sound.Base.SoundLosMult;
        if (query.FromPlayer) mult *= tunables.Sound.Base.PlayerDetectionMult;
        return TunableMath.Clamp01(query.Loudness * mult / tunables.Sound.Base.SoundThreshold);
    }

    private static float DistanceFactor(StealthTunables tunables, float distanceMeters)
        => SplashBand(tunables, distanceMeters * WorldScale.Fo4UnitsPerMeter);

    private static float SplashBand(StealthTunables tunables, float fo4Distance)
    {
        float medium = tunables.Sound.Range.SplashSoundMedium;
        float heavy = tunables.Sound.Range.SplashSoundHeavy;
        if (fo4Distance <= medium) return 1f;
        if (fo4Distance >= heavy) return medium / fo4Distance;
        return 1f + (medium / heavy - 1f) * ((fo4Distance - medium) / (heavy - medium));
    }
}

public sealed class StealthTracker
{
    public StealthTracker() : this(StealthTunables.Default) { }

    public StealthTracker(StealthTunables tunables) => Tunables = tunables.Sanitized();

    public StealthTunables Tunables { get; }

    public float Awareness { get; private set; }
    public StealthState State { get; private set; } = StealthState.Hidden;
    public string? Subject { get; private set; }

    public event Action<string?, StealthState, StealthState>? StateChanged;

    public bool IsAlert => Awareness >= 1f;

    public void Reset()
    {
        Awareness = 0f;
        Subject = null;
        RefreshState();
    }

    public void Tick(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f || Awareness <= 0f) return;
        Awareness = Math.Max(0f, Awareness - Tunables.DecayPerSecond * dt);
        if (Awareness <= 0f) Subject = null;
        RefreshState();
    }

    public void ObserveSight(float dt, string subject, SightQuery query)
    {
        if (string.IsNullOrWhiteSpace(subject) || !float.IsFinite(dt) || dt <= 0f) return;
        Focus(subject);
        float gain = StealthFormula.SightGainPerSecond(Tunables, query) * dt;
        if (gain <= 0f) return;
        Awareness = Math.Min(1f, Awareness + gain);
        RefreshState();
    }

    public void AddNoise(string? subject, float level)
    {
        if (string.IsNullOrWhiteSpace(subject) || !float.IsFinite(level) || level <= 0f) return;
        if (Subject is not null && !SubjectsEqual(Subject, subject)) return;
        Focus(subject);
        Awareness = Math.Min(1f, Awareness + Math.Min(1f, level));
        RefreshState();
    }

    public void Snap(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return;
        Focus(subject);
        Awareness = 1f;
        RefreshState();
    }

    public float MovementFactor(float speedMps)
        => StealthFormula.MovementFactor(speedMps, Tunables.Sight.Factors.RunningMult);

    public float SightGainPerSecond(SightQuery query)
        => StealthFormula.SightGainPerSecond(Tunables, query);

    public float HearingGain(HearingQuery query)
        => StealthFormula.HearingGain(Tunables, query);

    public static float SightGainPerSecond(StealthTunables tunables, SightQuery query)
        => StealthFormula.SightGainPerSecond(tunables.Sanitized(), query);

    public static float HearingGain(StealthTunables tunables, HearingQuery query)
        => StealthFormula.HearingGain(tunables.Sanitized(), query);

    private void Focus(string subject)
    {
        if (Subject is not null && SubjectsEqual(Subject, subject)) return;
        Subject = subject;
        Awareness = 0f;
        RefreshState();
    }

    private void RefreshState()
    {
        StealthState next = Awareness >= 1f
            ? StealthState.Danger
            : Tunables.IsCaution(Awareness) ? StealthState.Caution : StealthState.Hidden;
        if (next == State) return;
        StealthState previous = State;
        State = next;
        StateChanged?.Invoke(Subject, previous, next);
    }

    private static bool SubjectsEqual(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
