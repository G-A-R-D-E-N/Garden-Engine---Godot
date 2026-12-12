using System.Runtime.CompilerServices;

namespace OpenCommonwealth.Services.Audio;

public static class HearingDistance
{
    private const float DefaultUnitMeters = 10f;

    public static (float MaxMeters, float UnitMeters) Of(float? fullMeters, float? maxMeters, float fallbackMax) =>
        (maxMeters is { } max && max > 0f ? max : fallbackMax,
         fullMeters is { } full && full > 0f ? full : DefaultUnitMeters);
}

public sealed class LineClips<TLine, TClip> where TLine : class where TClip : class
{
    private readonly ConditionalWeakTable<TLine, TClip> _clips = new();

    public void Set(TLine line, TClip clip) => _clips.AddOrUpdate(line, clip);

    public bool TryGetValue(TLine line, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TClip clip) => _clips.TryGetValue(line, out clip);

    public void Clear() => _clips.Clear();
}
