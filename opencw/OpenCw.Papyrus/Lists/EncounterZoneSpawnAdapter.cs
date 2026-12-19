using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Papyrus.Lists;

public sealed class EncounterZoneSpawnAdapter : ILeveledSpawnService
{
    private readonly LeveledListRuntime _runtime;
    private readonly IEncounterZoneLookup _zones;
    private bool _preview;

    public EncounterZoneSpawnAdapter(LeveledListRuntime runtime, IEncounterZoneLookup zones)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(zones);
        _runtime = runtime;
        _zones = zones;
    }

    public EncounterZoneSpawnAdapter Preview() => new(_runtime, _zones) { _preview = true };

    public IReadOnlyList<LeveledSpawnEntry> ResolveItems(
        string listKey,
        int count,
        ulong seed,
        int playerLevel,
        string? placedRefKey,
        double gameHours)
    {
        var resolution = Resolve(listKey, playerLevel, seed, placedRefKey, gameHours);
        return resolution.Entries
            .Select(entry => new LeveledSpawnEntry(entry.Form, Multiply(entry.Count, count)))
            .ToArray();
    }

    public string? ResolveActor(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours)
    {
        var resolution = Resolve(listKey, playerLevel, seed, placedRefKey, gameHours);
        return resolution.Entries.Count > 0 ? resolution.Entries[0].Form : null;
    }

    public int LevelForPlaced(string? placedRefKey, int playerLevel, double gameHours)
    {
        var zoneKey = _zones.ZoneOfPlaced(placedRefKey);
        return _runtime.Zones.LevelFor(zoneKey, playerLevel, gameHours);
    }

    public bool CellAttached(string cellKey, int playerLevel, double gameHours)
    {
        var respawned = _runtime.Zones.CellAttached(cellKey, gameHours);
        LockZoneForCell(cellKey, playerLevel, gameHours);
        return respawned;
    }

    public bool CellDetached(string cellKey, double gameHours, bool cleared)
    {
        var zoneKey = _zones.ZoneOfCell(cellKey);
        return _runtime.Zones.CellDetached(cellKey, gameHours, zoneKey, cleared);
    }

    private void LockZoneForCell(string cellKey, int playerLevel, double gameHours)
    {
        var zoneKey = _zones.ZoneOfCell(cellKey);
        _runtime.Zones.LevelFor(zoneKey, playerLevel, gameHours);
    }

    private LeveledResolution Resolve(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours)
    {
        var zoneKey = _zones.ZoneOfPlaced(placedRefKey);
        return _preview
            ? _runtime.Resolve(listKey, _runtime.Zones.PeekLevel(zoneKey, playerLevel), seed, null, gameHours)
            : _runtime.Resolve(listKey, playerLevel, seed, zoneKey, gameHours);
    }

    private static int Multiply(int entryCount, int requested)
    {
        long count = Math.Max(1, requested);
        return (int)Math.Min((long)Math.Max(1, entryCount) * count, int.MaxValue);
    }
}
