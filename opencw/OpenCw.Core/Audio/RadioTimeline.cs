using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public sealed record RadioNow<TClip>(long Serial, TClip Clip, double Offset, bool IsVoice, string Station, string Owner, bool Paused = false) where TClip : class
{
    public bool From(string station, string owner) =>
        Owner == owner && string.Equals(Station, station, StringComparison.OrdinalIgnoreCase);
}

public sealed class RadioTimeline<TClip> where TClip : class
{
    private sealed record Slot(long Serial, string Owner, TClip Clip, double Start, double Seconds, bool IsVoice, double PausedOffset = -1.0)
    {
        public bool IsPaused => PausedOffset >= 0.0;
    }

    private readonly Dictionary<string, Slot> _stations = new(StringComparer.OrdinalIgnoreCase);
    private double _clock;
    private long _serial;

    public long Published => _serial;

    public void Advance(double seconds)
    {
        if (double.IsFinite(seconds) && seconds > 0) _clock += seconds;
    }

    public void Publish(string station, string owner, TClip? clip, double seconds, bool isVoice)
    {
        if (string.IsNullOrWhiteSpace(station)) return;
        if (clip is null || !double.IsFinite(seconds) || seconds <= 0) Stop(station, owner);
        else _stations[station] = new Slot(++_serial, owner, clip, _clock, seconds, isVoice);
    }

    public bool SetPaused(string station, string owner, bool paused)
    {
        if (!_stations.TryGetValue(station, out var slot) || slot.Owner != owner) return false;
        if (paused == slot.IsPaused) return false;
        if (paused)
        {
            var offset = Math.Clamp(_clock - slot.Start, 0.0, slot.Seconds);
            _stations[station] = slot with { PausedOffset = offset };
        }
        else
        {
            _stations[station] = slot with { Start = _clock - slot.PausedOffset, PausedOffset = -1.0 };
        }
        return true;
    }

    public long? Stop(string station, string owner)
    {
        if (!_stations.TryGetValue(station, out var slot) || slot.Owner != owner) return null;
        _stations.Remove(station);
        return slot.Serial;
    }

    public RadioNow<TClip>? Current(string? station)
    {
        if (station is null || !_stations.TryGetValue(station, out var slot)) return null;
        var offset = slot.IsPaused ? slot.PausedOffset : _clock - slot.Start;
        return offset < slot.Seconds ? new RadioNow<TClip>(slot.Serial, slot.Clip, offset, slot.IsVoice, station, slot.Owner, slot.IsPaused) : null;
    }

    public void Clear() => _stations.Clear();
}
