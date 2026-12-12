using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Papyrus.World;

public sealed class MapMarkerStore
{
    private readonly Dictionary<string, MapMarkerState> _markers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, MapMarkerState?> _readMarker;

    public MapMarkerStore(Func<string, MapMarkerState?> readMarker) => _readMarker = readMarker;

    public MapMarkerState? Marker(string key) => _markers.TryGetValue(key, out var state) ? state : _readMarker(key);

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

    public bool Discover(string key) => _markers.TryGetValue(key, out var state)
        ? SetDiscovered(key, state)
        : Marker(key) is { } marker && SetDiscovered(key, marker);

    public void Clear() => _markers.Clear();

    public IEnumerable<KeyValuePair<string, MapMarkerState>> Entries => _markers;

    public void AddStored(string key, MapMarkerState marker) => _markers.Add(key, marker);

    private bool SetDiscovered(string key, MapMarkerState marker)
    {
        _markers[key] = marker with { Discovered = true };
        return true;
    }
}
