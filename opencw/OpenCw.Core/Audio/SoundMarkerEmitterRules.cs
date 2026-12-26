using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Audio;

public enum SoundMarkerMixAction
{
    None,
    Stop,
    UpdateVolume,
    RestartLoop,
}

public readonly record struct SoundMarkerVoiceConfig(
    float MaxDistance,
    float UnitSize,
    int MaxPolyphony,
    bool NeedsGapTimer);

public static class SoundMarkerEmitterRules
{
    public const int DefaultMaxEmitters = 64;
    public const float DefaultMaxDistance = 60f;
    public const float DefaultUnitSize = 10f;
    public const int DefaultCacheCapacity = 256;
    public const int StackablePolyphony = 4;
    public const double GateRetrySeconds = 1.0;

    public static IEnumerable<T> MarkersFirst<T>(IEnumerable<T> pending, Func<T, bool> isMarker) => pending.OrderByDescending(isMarker);

    public static bool StreamLoops(SoundMarkerMode mode, bool shotLooping, bool anyLooping) =>
        mode == SoundMarkerMode.Loop && (shotLooping || !anyLooping);

    public static SoundMarkerVoiceConfig BuildVoiceConfig(
        float? rangeMaxMeters,
        float? rangeFullMeters,
        SoundMarkerMode mode,
        bool stackable,
        bool hasGate)
    {
        float maxDistance = rangeMaxMeters is > 0f ? rangeMaxMeters.Value : DefaultMaxDistance;
        float unitSize = rangeFullMeters is > 0f ? rangeFullMeters.Value : DefaultUnitSize;
        int maxPolyphony = stackable ? StackablePolyphony : 1;
        bool needsGapTimer = mode == SoundMarkerMode.Repeat || hasGate;
        return new SoundMarkerVoiceConfig(maxDistance, unitSize, maxPolyphony, needsGapTimer);
    }

    public static bool ShouldStartOnUnpause(bool started, SoundMarkerMode mode, bool canProcess)
    {
        return !started && mode != SoundMarkerMode.Repeat && canProcess;
    }

    public static SoundMarkerMixAction EvaluateMixUpdate(
        double volume,
        bool isPlaying,
        SoundMarkerMode mode,
        bool canProcess)
    {
        if (!(volume > 0.0))
        {
            return SoundMarkerMixAction.Stop;
        }
        if (isPlaying)
        {
            return SoundMarkerMixAction.UpdateVolume;
        }
        if (mode == SoundMarkerMode.Loop && canProcess)
        {
            return SoundMarkerMixAction.RestartLoop;
        }
        return SoundMarkerMixAction.None;
    }

    public static float ComputeScaledVolumeDb(
        float shotDb,
        double currentVolume,
        double firedVolume,
        float silentDb)
    {
        return Math.Max(silentDb, shotDb + 20f * (float)Math.Log10(currentVolume / firedVolume));
    }

    public static double ResolveGateRetryDelay(SoundMarkerMode mode, double repeatDelaySeconds)
    {
        return mode == SoundMarkerMode.Repeat ? repeatDelaySeconds : GateRetrySeconds;
    }
}
