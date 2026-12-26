using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct OcclusionMix(float CutoffHz, float FilterDb, float VolumeOffsetDb);

public sealed record OcclusionSettings(float CutoffHz, float FilterExtraDb, float VolumeDb, float PerBlocker, float FadeSeconds)
{
    public static OcclusionSettings Default { get; } = new(
        SoundOcclusionRules.BlockedCutoffHz, SoundOcclusionRules.BlockedFilterExtraDb,
        SoundOcclusionRules.BlockedVolumeDb, 1f, SoundOcclusionRules.FadeSeconds);
}

public readonly record struct OcclusionProfile(float CutoffHz, float FilterExtraDb, float VolumeOffsetDb, float StaticAttenuationDb)
{
    public static OcclusionProfile Default => new(SoundOcclusionRules.BlockedCutoffHz, SoundOcclusionRules.BlockedFilterExtraDb, SoundOcclusionRules.BlockedVolumeDb, 0f);

    public static OcclusionProfile FromStaticAttenuation(float staticDb) =>
        new(Default.CutoffHz, Default.FilterExtraDb, Default.VolumeOffsetDb, SoundOcclusionRules.ClampAttenuation(staticDb));

    public bool IsDefault => CutoffHz <= 0f && FilterExtraDb == 0f && VolumeOffsetDb == 0f && StaticAttenuationDb == 0f;
}

public static class SoundOcclusionRules
{
    public const float ProbeSeconds = 0.25f;
    public const float FadeSeconds = 0.3f;
    public const float SourceClearance = 0.3f;
    public const float ActorLiftMeters = 1f;
    public const int MaxCasts = 3;
    public const float BlockedCutoffHz = 800f;
    public const float BlockedFilterExtraDb = -12f;
    public const float BlockedVolumeDb = -8f;
    public const float UnderwaterOpenHz = 20500f;
    public const float UnderwaterCutoffHz = 600f;

    public static float Target(bool blocked) => blocked ? 1f : 0f;

    public static float ClampAttenuation(float db) => float.IsFinite(db) ? Math.Min(0f, db) : 0f;

    public static float AmountFor(int blockers, OcclusionSettings settings)
    {
        if (blockers <= 0) return 0f;
        float per = settings is { PerBlocker: > 0f } wanted && float.IsFinite(wanted.PerBlocker) ? wanted.PerBlocker : 1f;
        return Clamp01(blockers * per);
    }

    public static float AmountFor(int blockers, OcclusionProfile profile) =>
        AmountFor(blockers, OcclusionSettings.Default);

    public static float Step(float amount, float target, float seconds) =>
        Step(amount, target, seconds, OcclusionSettings.Default);

    public static OcclusionMix Mix(float amount, float openCutoffHz, float openFilterDb) =>
        Mix(amount, openCutoffHz, openFilterDb, OcclusionSettings.Default);

    public static OcclusionMix Mix(float amount, float openCutoffHz, float openFilterDb, OcclusionProfile profile) =>
        Mix(amount, openCutoffHz, openFilterDb, profile, OcclusionSettings.Default);

    public static OcclusionMix Mix(float amount, float openCutoffHz, float openFilterDb, OcclusionSettings settings)
    {
        float blend = Clamp01(amount);
        var wanted = settings ?? OcclusionSettings.Default;
        float cutoff = wanted.CutoffHz > 0f && float.IsFinite(wanted.CutoffHz) ? wanted.CutoffHz : BlockedCutoffHz;
        float filter = float.IsFinite(wanted.FilterExtraDb) ? wanted.FilterExtraDb : BlockedFilterExtraDb;
        float volume = float.IsFinite(wanted.VolumeDb) ? wanted.VolumeDb : BlockedVolumeDb;
        return new OcclusionMix(
            LogLerp(openCutoffHz, Math.Min(openCutoffHz, cutoff), blend),
            openFilterDb + filter * blend,
            volume * blend);
    }

    public static OcclusionMix Mix(float amount, float openCutoffHz, float openFilterDb, OcclusionProfile profile, OcclusionSettings settings)
    {
        float blend = Clamp01(amount);
        var wanted = profile.IsDefault ? OcclusionProfile.Default : profile;
        var baseSettings = settings ?? OcclusionSettings.Default;
        float cutoff = ResolveCutoff(wanted.CutoffHz, baseSettings.CutoffHz);
        float filterExtra = ResolveOverride(wanted.FilterExtraDb, OcclusionProfile.Default.FilterExtraDb, baseSettings.FilterExtraDb, BlockedFilterExtraDb);
        float volumeBlocked = ResolveOverride(wanted.VolumeOffsetDb, OcclusionProfile.Default.VolumeOffsetDb, baseSettings.VolumeDb, BlockedVolumeDb);
        return new OcclusionMix(
            LogLerp(openCutoffHz, Math.Min(openCutoffHz, cutoff), blend),
            openFilterDb + filterExtra * blend,
            ClampAttenuation(wanted.StaticAttenuationDb) + volumeBlocked * blend);
    }

    private static float ResolveCutoff(float profileValue, float settingsValue)
    {
        if (profileValue > 0f && float.IsFinite(profileValue) && profileValue != OcclusionProfile.Default.CutoffHz) return profileValue;
        return settingsValue > 0f && float.IsFinite(settingsValue) ? settingsValue : BlockedCutoffHz;
    }

    private static float ResolveOverride(float profileValue, float defaultProfile, float settingsValue, float fallback)
    {
        if (float.IsFinite(profileValue) && profileValue != defaultProfile) return profileValue;
        return float.IsFinite(settingsValue) ? settingsValue : fallback;
    }

    public static float Step(float amount, float target, float seconds, OcclusionSettings settings)
    {
        float fade = settings is { FadeSeconds: > 0f } wanted && float.IsFinite(wanted.FadeSeconds) ? wanted.FadeSeconds : FadeSeconds;
        float current = Clamp01(amount);
        float goal = Clamp01(target);
        float reach = Math.Max(0f, seconds) / fade;
        return goal > current ? Math.Min(goal, current + reach) : Math.Max(goal, current - reach);
    }

    public static float LowPassCutoff(float amount, float closedHz) => LogLerp(UnderwaterOpenHz, Math.Min(UnderwaterOpenHz, closedHz), Clamp01(amount));

    public static float ProbeLength(float distance, float maxDistance) =>
        float.IsFinite(distance) && (maxDistance <= 0f || distance <= maxDistance) ? Math.Max(0f, distance - SourceClearance) : 0f;

    private static float LogLerp(float from, float to, float blend) =>
        from > 0f && to > 0f ? (float)Math.Exp(Math.Log(from) + (Math.Log(to) - Math.Log(from)) * blend) : from;

    private static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
}

public static class LoopRules
{
    public const int MaxLoops = 8;
    public const float HearMeters = 80f;
    public const float DropMeters = 100f;

    public static bool Repeats(bool looping, float? min, float? max) =>
        !looping && min is { } low && max is { } high && float.IsFinite(low) && float.IsFinite(high) && Math.Max(low, high) > 0f;

    public static float RepeatDelay(float min, float max, double unit)
    {
        float low = float.IsFinite(min) ? Math.Max(0f, min) : 0f;
        float high = float.IsFinite(max) ? Math.Max(low, max) : low;
        double draw = double.IsFinite(unit) ? Math.Clamp(unit, 0.0, 1.0) : 0.5;
        return (float)(low + (high - low) * draw);
    }

    public static IReadOnlyList<string> Admit(IEnumerable<(string Key, float Distance)> candidates, int free)
    {
        if (free <= 0) return Array.Empty<string>();
        return Admit(WithDefaultReach(candidates), free);

        static IEnumerable<(string Key, float Distance, float Reach)> WithDefaultReach(IEnumerable<(string Key, float Distance)> items)
        {
            foreach (var c in items) yield return (c.Key, c.Distance, HearMeters);
        }
    }

    public static IReadOnlyList<string> Admit(IEnumerable<(string Key, float Distance, float Reach)> candidates, int free)
    {
        if (free <= 0) return Array.Empty<string>();
        var eligible = new List<(string Key, float Distance, int Order)>();
        int order = 0;
        foreach (var c in candidates)
        {
            float limit = c.Reach > 0f ? c.Reach : HearMeters;
            if (float.IsFinite(c.Distance) && c.Distance <= limit)
                eligible.Add((c.Key, c.Distance, order++));
        }
        if (eligible.Count == 0) return Array.Empty<string>();
        eligible.Sort(static (a, b) =>
        {
            int cmp = a.Distance.CompareTo(b.Distance);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        int take = Math.Min(free, eligible.Count);
        var result = new string[take];
        for (int i = 0; i < take; i++) result[i] = eligible[i].Key;
        return result;
    }

    public static bool ShouldDrop(float distance) => !float.IsFinite(distance) || distance > DropMeters;
}
