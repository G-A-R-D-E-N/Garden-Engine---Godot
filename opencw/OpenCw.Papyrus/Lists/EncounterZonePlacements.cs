using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Papyrus.Lists;

public sealed class EncounterZonePlacements
{
    private readonly List<(bool IsCell, string Key)> _pending = new();

    public string? Interior { get; private set; }

    public string? ExteriorCell { get; private set; }

    public string? Worldspace { get; private set; }

    public bool Restoring { get; set; }

    public bool HasPending => _pending.Count > 0;

    public void EnterInterior(string? cellKey)
    {
        if (RuntimeFormKey.Normalize(cellKey) is not { } key || Same(key, Interior)) return;
        Interior = key;
        ExteriorCell = null;
        Queue(true, key);
    }

    public void EnterExteriorCell(string? cellKey)
    {
        if (RuntimeFormKey.Normalize(cellKey) is not { } key || Same(key, ExteriorCell)) return;
        Interior = null;
        ExteriorCell = key;
        Queue(true, key);
    }

    public void Outdoors(string? worldKey, bool reloaded = false)
    {
        Interior = null;
        Hold(worldKey, reloaded);
    }

    public void PreloadWorldspace(string? worldKey)
    {
        if (Interior is not null) Hold(worldKey, false);
    }

    public void Determine(EncounterZoneRuntime zones, IEncounterZoneLookup lookup, int playerLevel, double gameHours = 0)
    {
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(lookup);
        var due = _pending.ToArray();
        _pending.Clear();
        foreach (var (isCell, key) in due)
            zones.Determine(isCell ? lookup.ZoneOfCell(key) : lookup.ZoneOfWorldspace(key), playerLevel, gameHours);
    }

    public void Clear()
    {
        _pending.Clear();
        Interior = null;
        ExteriorCell = null;
        Worldspace = null;
        Restoring = false;
    }

    private void Hold(string? worldKey, bool reloaded)
    {
        if (RuntimeFormKey.Normalize(worldKey) is not { } key || !reloaded && Same(key, Worldspace)) return;
        Worldspace = key;
        Queue(false, key);
    }

    private void Queue(bool interior, string key)
    {
        if (!Restoring) _pending.Add((interior, key));
    }

    private static bool Same(string key, string? held) => string.Equals(key, held, StringComparison.OrdinalIgnoreCase);
}
