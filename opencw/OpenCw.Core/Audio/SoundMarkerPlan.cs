using System;

namespace OpenCommonwealth.Services.Audio;

public enum SoundMarkerMode
{
    Once,
    Loop,
    Repeat,
}

public readonly record struct SoundMarkerPlan(SoundMarkerMode Mode, double MinSeconds, double MaxSeconds, bool Stackable)
{
    public const double MinimumGapSeconds = 0.1;

    public static SoundMarkerPlan Of(bool looping, float? minTime, float? maxTime, byte? stackable)
    {
        if (looping) return new(SoundMarkerMode.Loop, 0, 0, false);
        double max = maxTime is { } hi && double.IsFinite(hi) ? hi : 0;
        if (max <= 0) return new(SoundMarkerMode.Once, 0, 0, false);
        double min = minTime is { } lo && double.IsFinite(lo) ? Math.Clamp(lo, 0, max) : 0;
        return new(SoundMarkerMode.Repeat, min, max, stackable is > 0);
    }

    public double NextDelay(double unit)
    {
        double draw = double.IsFinite(unit) ? Math.Clamp(unit, 0, 1) : 0.5;
        return Math.Max(MinimumGapSeconds, MinSeconds + (MaxSeconds - MinSeconds) * draw);
    }
}
