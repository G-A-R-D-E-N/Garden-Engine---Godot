using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Services.Audio;

public static class PlacedRadioRules
{
    public const uint RadioActivatorFlagMask = 0x0010u;
    public const string RadioActivatorFlagName = "Is a Radio";

    public static bool HasRadioActivatorFlag(string? flagsField, uint mask = RadioActivatorFlagMask)
    {
        if (string.IsNullOrWhiteSpace(flagsField)) return false;
        var trimmed = flagsField.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return (hex & mask) != 0;
        if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
            return (bits & mask) != 0;
        foreach (var part in trimmed.Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (string.Equals(part, RadioActivatorFlagName, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static RadioStationFacts? Pick(IEnumerable<(RadioStationFacts Station, double? Distance)> heard, double frequency)
    {
        ArgumentNullException.ThrowIfNull(heard);
        RadioStationFacts? best = null;
        var bestScore = 0.0;
        foreach (var (station, distance) in heard)
        {
            if (Math.Abs(station.Frequency - frequency) > RadioBroadcaster.FrequencyTolerance) continue;
            var strength = distance is { } units ? RadioSignal.Strength(station, units) : 0.0;
            var score = distance is null ? 1.0 : strength > 0 ? 1.0 + strength : 0.0;
            if (score <= bestScore) continue;
            best = station;
            bestScore = score;
        }
        return best;
    }
}
