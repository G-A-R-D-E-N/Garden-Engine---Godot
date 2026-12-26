using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public sealed record RadioPlayback(
    string Transmitter,
    double SignalStrength,
    double BroadcastGain,
    double StaticGain,
    RadioBroadcastTrack? Track,
    string? SoundId)
{
    public bool IsAudible => BroadcastGain > 0;
}

public static class RadioPlaybackPlanner
{
    public const float SilentDb = -80f;

    public static RadioPlayback? PlanPipBoy(
        RadioStationFacts? station, double? distanceFo4Units, bool muted, int trackIndex, double staticLevel = 1.0)
    {
        if (station is null || string.IsNullOrWhiteSpace(station.Transmitter)) return null;
        double strength = distanceFo4Units is { } distance
            ? RadioSignal.Strength(station, distance)
            : 1.0;
        return Plan(station, strength, muted, trackIndex, staticLevel);
    }

    public static RadioPlayback Plan(
        RadioStationFacts station, double signalStrength, bool muted, int trackIndex, double staticLevel = 1.0)
    {
        ArgumentNullException.ThrowIfNull(station);
        double strength = Clamp01(signalStrength);
        double level = Clamp01(staticLevel);
        var track = PickTrack(station.Tracks, trackIndex);
        return new RadioPlayback(
            station.Transmitter,
            strength,
            muted ? 0.0 : strength,
            muted ? 0.0 : (1.0 - strength) * level,
            track,
            track?.SoundId);
    }

    public static RadioPlayback? PlanWorld(
        RadioStationFacts? station, bool receiverOn, double signalStrength, int trackIndex)
    {
        if (station is null || string.IsNullOrWhiteSpace(station.Transmitter)) return null;
        if (!receiverOn)
            return new RadioPlayback(station.Transmitter, Clamp01(signalStrength), 0.0, 0.0, null, null);
        return Plan(station, signalStrength, false, trackIndex);
    }

    public static double SpatialGain(double distanceFo4Units, double attenuationPerUnit)
    {
        if (double.IsNaN(distanceFo4Units) || double.IsPositiveInfinity(distanceFo4Units)) return 0.0;
        if (distanceFo4Units <= 0) return 1.0;
        if (!double.IsFinite(attenuationPerUnit) || attenuationPerUnit <= 0) return 1.0;
        return Clamp01(Math.Exp(-attenuationPerUnit * distanceFo4Units));
    }

    public static double EffectiveStrength(double signalStrength, double distanceFo4Units, double attenuationPerUnit) =>
        Clamp01(signalStrength) * SpatialGain(distanceFo4Units, attenuationPerUnit);

    public static float GainDb(double gain)
    {
        double value = Clamp01(gain);
        return value <= 0.0 ? SilentDb : (float)(20.0 * Math.Log10(value));
    }

    public static double Clamp01(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;

    private static RadioBroadcastTrack? PickTrack(IReadOnlyList<RadioBroadcastTrack>? tracks, int trackIndex)
    {
        if (tracks is null || tracks.Count == 0) return null;
        int index = ((trackIndex % tracks.Count) + tracks.Count) % tracks.Count;
        return tracks[index];
    }
}

public sealed class WorldRadioReceiver
{
    private readonly List<RadioStationFacts> _stations;

    public WorldRadioReceiver(string refKey, IEnumerable<RadioStationFacts>? stations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refKey);
        RefKey = refKey;
        _stations = stations is null ? new List<RadioStationFacts>() : new List<RadioStationFacts>(stations);
    }

    public string RefKey { get; }

    public bool IsOn { get; private set; }

    public string? TunedTransmitter { get; private set; }

    public IReadOnlyList<RadioStationFacts> Stations => _stations;

    public RadioStationFacts? TunedStation => TunedTransmitter is { } transmitter
        ? _stations.Find(station => string.Equals(station.Transmitter, transmitter, StringComparison.OrdinalIgnoreCase))
        : null;

    public event Action<string, bool>? Toggled;

    public event Action<string?>? StationChanged;

    public bool SetOn(bool on)
    {
        if (IsOn == on) return false;
        IsOn = on;
        Toggled?.Invoke(RefKey, on);
        return true;
    }

    public bool Toggle() => SetOn(!IsOn);

    public bool Tune(string? transmitter)
    {
        var wanted = string.IsNullOrWhiteSpace(transmitter) ? null : transmitter;
        if (wanted is not null && _stations.Count > 0 && StationOf(wanted) is null) return false;
        if (string.Equals(TunedTransmitter, wanted, StringComparison.OrdinalIgnoreCase)) return false;
        TunedTransmitter = wanted;
        StationChanged?.Invoke(wanted);
        return true;
    }

    public bool TuneFrequency(double megahertz)
    {
        if (!double.IsFinite(megahertz)) return false;
        RadioStationFacts? best = null;
        double bestDiff = double.PositiveInfinity;
        foreach (var station in _stations)
        {
            double diff = Math.Abs(station.Frequency - megahertz);
            if (diff > RadioBroadcaster.FrequencyTolerance) continue;
            if (best is null || diff < bestDiff) { best = station; bestDiff = diff; }
        }
        return best is not null && Tune(best.Transmitter);
    }

    public bool AddStation(RadioStationFacts station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (string.IsNullOrWhiteSpace(station.Transmitter)) return false;
        int index = _stations.FindIndex(other =>
            string.Equals(other.Transmitter, station.Transmitter, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _stations[index] = station;
        else _stations.Add(station);
        return true;
    }

    public RadioStationFacts? StationOf(string transmitter) =>
        _stations.Find(station => string.Equals(station.Transmitter, transmitter, StringComparison.OrdinalIgnoreCase));

    public RadioPlayback? Plan(double? distanceFo4Units, int trackIndex)
    {
        if (TunedStation is not { } station) return null;
        double strength = distanceFo4Units is { } distance ? RadioSignal.Strength(station, distance) : 1.0;
        return RadioPlaybackPlanner.PlanWorld(station, IsOn, strength, trackIndex);
    }

    public RadioPlayback? PlanEffective(double effectiveStrength, int trackIndex) =>
        TunedStation is { } station
            ? RadioPlaybackPlanner.PlanWorld(station, IsOn, effectiveStrength, trackIndex)
            : null;
}
