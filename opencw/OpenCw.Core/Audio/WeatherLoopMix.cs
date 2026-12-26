using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct WeatherCrossfade(string? FromKey, string? ToKey, float Progress, float PrecipitationBeginFadeIn, float PrecipitationEndFadeOut);

public readonly record struct WeatherLoopEntry(string Key, bool Precipitation);

public static class WeatherLoopMix
{
    public static Dictionary<string, float> Gains(IEnumerable<WeatherLoopEntry> outgoing, IEnumerable<WeatherLoopEntry>? incoming, in WeatherCrossfade fade)
    {
        var gains = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        float progress = Math.Clamp(fade.Progress, 0f, 1f);
        float begin = fade.PrecipitationBeginFadeIn;
        float end = fade.PrecipitationEndFadeOut;
        void Add(string key, float gain)
        {
            if (gain > 0f && (!gains.TryGetValue(key, out var held) || gain > held)) gains[key] = gain;
        }
        foreach (var loop in outgoing)
            Add(loop.Key, incoming is null ? 1f
                : !loop.Precipitation ? 1f - progress
                : progress < end ? 1f - progress / end : 0f);
        foreach (var loop in incoming ?? [])
            Add(loop.Key, !loop.Precipitation ? progress
                : progress < begin ? 0f
                : begin >= 1f ? 1f : (progress - begin) / (1f - begin));
        return gains;
    }
}
