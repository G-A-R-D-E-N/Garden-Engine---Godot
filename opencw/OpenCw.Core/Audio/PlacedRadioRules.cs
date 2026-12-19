using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public static class PlacedRadioRules
{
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

public sealed class RadioRotation
{
    private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);

    public static RadioRotation Shared { get; } = new();

    public void Clear() => _index.Clear();

    public int IndexOf(string? transmitter) => transmitter is null ? 0 : _index.GetValueOrDefault(transmitter);

    public void Finished(string transmitter, int played)
    {
        if (IndexOf(transmitter) == played) _index[transmitter] = played + 1;
    }

    public void Skip(string transmitter) => Finished(transmitter, IndexOf(transmitter));
}
