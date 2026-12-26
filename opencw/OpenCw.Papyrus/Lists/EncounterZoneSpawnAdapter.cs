using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Services.Papyrus.Lists;

public sealed class EncounterZoneSpawnAdapter : ILeveledSpawnService
{
    private readonly LeveledListRuntime _runtime;
    private readonly IEncounterZoneLookup _zones;

    public EncounterZoneSpawnAdapter(LeveledListRuntime runtime, IEncounterZoneLookup zones)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(zones);
        _runtime = runtime;
        _zones = zones;
    }

    public IReadOnlyList<LeveledSpawnEntry> ResolveItems(
        string listKey,
        int count,
        ulong seed,
        int playerLevel,
        string? placedRefKey,
        double gameHours)
    {
        var requested = Math.Max(1, count);
        var perItem = _runtime.HasCalculateForEach(listKey);
        if (perItem && requested > 1)
        {
            var drawn = new List<LeveledSpawnEntry>();
            for (var i = 0; i < requested; i++)
            {
                var resolution = Resolve(listKey, playerLevel, MixSeed(seed, (ulong)i), placedRefKey);
                foreach (var entry in resolution.Entries)
                    drawn.Add(ToSpawnEntry(entry, entry.Count));
            }
            return drawn;
        }
        var single = Resolve(listKey, playerLevel, seed, placedRefKey);
        return single.Entries
            .Select(entry => ToSpawnEntry(entry, Multiply(entry.Count, requested)))
            .ToArray();
    }

    private static LeveledSpawnEntry ToSpawnEntry(LeveledResolvedEntry entry, int count) =>
        new(
            entry.Form,
            Math.Max(1, count),
            entry.ExtraData?.Owner,
            entry.ExtraData?.Rank ?? 0,
            entry.ExtraData?.Condition ?? 1.0,
            entry.FilterKeyword,
            entry.FilterKeywords,
            entry.OverrideName);

    private static ulong MixSeed(ulong seed, ulong index)
    {
        var z = seed + 0x9E3779B97F4A7C15UL * (index + 1);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public string? ResolveActor(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours) =>
        ResolveActor(listKey, playerLevel, seed, placedRefKey, gameHours, 0);

    public string? ResolveActor(
        string listKey,
        int playerLevel,
        ulong seed,
        string? placedRefKey,
        double gameHours,
        int difficultyModifier)
    {
        var difficulty = Enum.IsDefined(typeof(EncounterDifficultyModifier), difficultyModifier)
            ? (EncounterDifficultyModifier)difficultyModifier
            : EncounterDifficultyModifier.None;
        var resolution = Resolve(listKey, playerLevel, seed, placedRefKey, difficulty);
        return resolution.Entries.Count > 0 ? resolution.Entries[0].Form : null;
    }

    public int LevelForPlaced(string? placedRefKey, int playerLevel, double gameHours) =>
        _runtime.Zones.LevelFor(_zones.ZoneOfPlaced(placedRefKey), playerLevel);

    public bool ZoneNeverResets(string? placedRefKey) =>
        _runtime.Zones.NeverResets(_zones.ZoneOfPlaced(placedRefKey));

    public bool CellAttached(string cellKey, int playerLevel, double gameHours) =>
        _runtime.Zones.CellAttached(cellKey, gameHours);

    public bool CellDetached(string cellKey, double gameHours, bool cleared)
    {
        var zoneKey = _zones.ZoneOfCell(cellKey);
        return _runtime.Zones.CellDetached(cellKey, gameHours, zoneKey, cleared);
    }

    private LeveledResolution Resolve(string listKey, int playerLevel, ulong seed, string? placedRefKey, EncounterDifficultyModifier difficulty = EncounterDifficultyModifier.None) =>
        _runtime.Resolve(listKey, playerLevel, seed, _zones.ZoneOfPlaced(placedRefKey), difficulty);

    private static int Multiply(int entryCount, int requested)
    {
        long count = Math.Max(1, requested);
        return (int)Math.Min((long)Math.Max(1, entryCount) * count, int.MaxValue);
    }
}
