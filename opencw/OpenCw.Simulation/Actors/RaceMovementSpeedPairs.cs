using System;
using System.Globalization;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public static class RaceMovementSpeedPairs
{
    public static (float Walk, float Run)? Pair(string? walkText, string? runText)
    {
        float? walk = Meters(walkText);
        float? run = Meters(runText);
        if (walk is null || run is null || run.Value <= walk.Value) return null;
        return (walk.Value, run.Value);
    }

    private static float? Meters(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var units) && float.IsFinite(units) && units > 0f
            ? units / WorldScale.Fo4UnitsPerMeter
            : null;
}
