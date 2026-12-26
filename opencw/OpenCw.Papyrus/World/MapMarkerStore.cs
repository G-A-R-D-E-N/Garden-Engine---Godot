using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Papyrus.World;

public sealed class MapMarkerStore
{
    private readonly Dictionary<string, MapMarkerState> _markers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MapMarkerState?> _baseCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, (bool Definitive, MapMarkerState? State)> _readMarker;

    public MapMarkerStore(Func<string, MapMarkerState?> readMarker)
        : this(key => (true, readMarker(key))) { }

    public MapMarkerStore(Func<string, (bool Definitive, MapMarkerState? State)> tryReadMarker) => _readMarker = tryReadMarker;

    public MapMarkerState? Marker(string key)
    {
        if (_markers.TryGetValue(key, out var state)) return state;
        if (_baseCache.TryGetValue(key, out var cached)) return cached;
        var (definitive, read) = _readMarker(key);
        if (definitive) _baseCache[key] = read;
        return read;
    }

    public bool TryGetStored(string key, out MapMarkerState state) => _markers.TryGetValue(key, out state);

    public bool AddToMap(string key, bool allowTravel)
    {
        if (Marker(key) is not { } marker) return false;
        _markers[key] = marker with { Visible = true, CanTravel = allowTravel };
        return true;
    }

    public bool SetMarkerTravel(string key, bool enabled)
    {
        if (Marker(key) is not { } marker) return false;
        _markers[key] = marker with { CanTravel = enabled };
        return true;
    }

    public void SetVisibility(string key, bool visible, bool canTravel)
    {
        var current = Marker(key) ?? new MapMarkerState(false, false, false);
        _markers[key] = current with { Visible = visible, CanTravel = visible && canTravel, Discovered = visible ? current.Discovered || canTravel : false };
    }

    public bool Discover(string key) => _markers.TryGetValue(key, out var state)
        ? SetDiscovered(key, state)
        : Marker(key) is { } marker && SetDiscovered(key, marker);

    public void Clear()
    {
        _markers.Clear();
        _baseCache.Clear();
    }

    public IEnumerable<KeyValuePair<string, MapMarkerState>> Entries => _markers;

    public void AddStored(string key, MapMarkerState marker) => _markers.Add(key, marker);

    private bool SetDiscovered(string key, MapMarkerState marker)
    {
        _markers[key] = marker with { Visible = true, Discovered = true };
        return true;
    }
}
