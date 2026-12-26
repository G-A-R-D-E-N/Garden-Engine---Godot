using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class LeveledListProfileTests
{
    private sealed class FakeLeveledSource : ILeveledListSource
    {
        public Dictionary<string, LeveledListInfo> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<LeveledPickCountOutcome>> Picks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, EncounterZoneInfo> Zones { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string List, uint Level)> Calls { get; } = new();
        public int? HoursToRespawnCell { get; set; } = 480;
        public int? HoursToRespawnCellCleared { get; set; } = 960;

        public LeveledListInfo? List(string listKey) => Lists.TryGetValue(listKey, out var info) ? info : null;

        public EncounterZoneInfo? Zone(string zoneKey) => Zones.TryGetValue(zoneKey, out var info) ? info : null;

        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags)
        {
            Calls.Add((listKey, level));
            if (!Picks.TryGetValue(listKey, out var queue) || queue.Count == 0)
                return new LeveledPickCountOutcome(LeveledPickReason.ListMissing, 0, 0, 0, Array.Empty<FormKey>(), Array.Empty<ushort>());
            var outcome = queue[0];
            queue.RemoveAt(0);
            return outcome;
        }
    }

    private sealed class FakeEncounterZoneLookup : IEncounterZoneLookup
    {
        public Dictionary<string, string> PlacedZones { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> CellZones { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ZoneOfPlaced(string? placedRefKey) =>
            placedRefKey is not null && PlacedZones.TryGetValue(placedRefKey, out var zone) ? zone : null;

        public string? ZoneOfCell(string? cellKey) =>
            cellKey is not null && CellZones.TryGetValue(cellKey, out var zone) ? zone : null;

        public string? ZoneOfWorldspace(string? worldKey) => null;
    }

    private sealed class RecordingSpawnService : ILeveledSpawnService
    {
        public List<(string ListKey, int Count, ulong Seed, int PlayerLevel, string? PlacedRefKey, double GameHours)> ItemCalls { get; } = new();

        public IReadOnlyList<LeveledSpawnEntry> ResolveItems(string listKey, int count, ulong seed, int playerLevel, string? placedRefKey, double gameHours)
        {
            ItemCalls.Add((listKey, count, seed, playerLevel, placedRefKey, gameHours));
            return new[]
            {
                new LeveledSpawnEntry("000555:Test.esm", count * 2),
                new LeveledSpawnEntry("000556:Test.esm", count),
            };
        }

        public string? ResolveActor(string listKey, int playerLevel, ulong seed, string? placedRefKey, double gameHours) => null;

        public int LevelForPlaced(string? placedRefKey, int playerLevel, double gameHours) => playerLevel;

        public bool CellAttached(string cellKey, int playerLevel, double gameHours) => false;

        public bool CellDetached(string cellKey, double gameHours, bool cleared) => false;
    }

    private static LeveledPickCountOutcome Outcome(params (uint Id, ushort Count)[] entries) =>
        new(LeveledPickReason.Picked, 1, 1, 1,
            entries.Select(entry => new FormKey("Test.esm", entry.Id)).ToArray(),
            entries.Select(entry => entry.Count).ToArray());

    private static (FakeLeveledSource Source, EncounterZoneRuntime Zones, LeveledListRuntime Runtime) Rig(
        LeveledListFlags flags = LeveledListFlags.None, int chanceNone = 0, params int[] levels)
    {
        var source = new FakeLeveledSource();
        source.Lists["000900:Test.esm"] = new LeveledListInfo(LeveledListKind.Item, flags, chanceNone, levels.Length == 0 ? new[] { 1, 10 } : levels);
        source.Picks["000900:Test.esm"] = new List<LeveledPickCountOutcome> { Outcome((0x700, 2)) };
        source.Zones["000100:Test.esm"] = new EncounterZoneInfo("000100:Test.esm", 10, 20, EncounterZoneFlags.None);
        source.Zones["000101:Test.esm"] = new EncounterZoneInfo("000101:Test.esm", 5, 0, EncounterZoneFlags.MatchPcBelowMinimum);
        var zones = new EncounterZoneRuntime(source);
        return (source, zones, new LeveledListRuntime(source, zones));
    }

    [Fact]
    public void ZoneLevelIsSetByTheFirstDeterminationAndIgnoresLaterPlayerLevels()
    {
        var (_, zones, _) = Rig();
        Assert.True(zones.Determine("000100:Test.esm", 3, 0));
        Assert.False(zones.Determine("000100:Test.esm", 18, 5));
        Assert.Equal(10, zones.LevelFor("000100:Test.esm", 18));
        Assert.Equal(10, zones.LockOf("000100:Test.esm")!.Level);
    }

    [Fact]
    public void ResolvingReadingAndAttachingStoreNoZoneLevel()
    {
        var (source, zones, runtime) = Rig();
        var adapter = new EncounterZoneSpawnAdapter(runtime, new ZoneOfEverything("000100:Test.esm"));

        adapter.ResolveItems("000900:Test.esm", 1, 42, 3, "000300:Test.esm", 0);
        Assert.Equal(10u, source.Calls.Last().Level);
        Assert.Equal(12, adapter.LevelForPlaced("000300:Test.esm", 12, 0));
        Assert.False(adapter.CellAttached("000200:Test.esm", 12, 0));

        Assert.Null(zones.LockOf("000100:Test.esm"));
    }

    private sealed class ZoneOfEverything(string zone) : IEncounterZoneLookup
    {
        public string? ZoneOfPlaced(string? placedRefKey) => placedRefKey is null ? null : zone;

        public string? ZoneOfCell(string? cellKey) => zone;

        public string? ZoneOfWorldspace(string? worldKey) => zone;
    }

    [Fact]
    public void MatchPcBelowMinimumKeepsPlayerLevelBelowZoneMinimum()
    {
        var (_, zones, _) = Rig();
        Assert.Equal(3, zones.LevelFor("000101:Test.esm", 3));
    }

    [Fact]
    public void RecursiveResolutionPicksAtTheZoneLevelWithoutStoringIt()
    {
        var (source, zones, runtime) = Rig();
        var resolution = runtime.Resolve("000900:Test.esm", 3, 42, "000100:Test.esm");
        Assert.Null(zones.LockOf("000100:Test.esm"));
        Assert.Equal(LeveledPickReason.Picked, resolution.Reason);
        Assert.Equal(10u, resolution.Level);
        Assert.Equal(10u, source.Calls.Last().Level);
        Assert.Equal("000700:Test.esm", resolution.Entries[0].Form);
        Assert.Equal(2, resolution.Entries[0].Count);
    }

    [Fact]
    public void CellRespawnGatesReattachAndKeepsTheZoneLevel()
    {
        var (_, zones, _) = Rig();
        zones.Determine("000100:Test.esm", 12, 0);
        Assert.True(zones.CellDetached("000200:Test.esm", 100, "000100:Test.esm"));
        Assert.False(zones.CellAttached("000200:Test.esm", 580));
        Assert.True(zones.CellAttached("000200:Test.esm", 581));
        Assert.Equal(12, zones.LockOf("000100:Test.esm")!.Level);
    }

    [Fact]
    public void ZoneStateRoundTripsThroughThePersistedSection()
    {
        var (_, zones, _) = Rig();
        zones.Determine("000100:Test.esm", 15, 3.5);
        zones.CellDetached("000200:Test.esm", 44.25, "000100:Test.esm", cleared: true);
        var sections = zones.Sections();
        Assert.Single(sections);
        var restored = new EncounterZoneRuntime(new FakeLeveledSource());
        restored.Apply(sections);
        Assert.Equal(15, restored.LockOf("000100:Test.esm")!.Level);
        Assert.NotNull(restored.VisitOf("000200:Test.esm"));
    }

    [Fact]
    public void AResetThatCannotBeMarkedKeepsTheStoredZoneLevel()
    {
        var source = new FakeLeveledSource();
        var zones = new EncounterZoneRuntime(source);
        var keys = Enumerable.Range(1, EncounterZoneRuntime.MaxZones + 1).Select(id => $"{id:X6}:Full.esm").ToArray();
        foreach (var key in keys) source.Zones[key] = new EncounterZoneInfo(key, 0, 0, EncounterZoneFlags.None);
        zones.Determine(keys[^1], 7);
        foreach (var key in keys[..^1]) Assert.True(zones.Reset(key));

        Assert.False(zones.Reset(keys[^1]));
        Assert.Equal(7, zones.LockOf(keys[^1])?.Level);
    }

    [Fact]
    public void AdapterResolvesItemsActorAndZoneLevelThroughLookupAndMultipliesCount()
    {
        var (source, zones, runtime) = Rig();
        source.Lists["000901:Test.esm"] = new LeveledListInfo(LeveledListKind.Actor, LeveledListFlags.None, 0, new[] { 1, 10 });
        source.Picks["000901:Test.esm"] = new List<LeveledPickCountOutcome> { Outcome((0x888, 1)) };
        var lookup = new FakeEncounterZoneLookup();
        lookup.PlacedZones["000300:Test.esm"] = "000100:Test.esm";
        var adapter = new EncounterZoneSpawnAdapter(runtime, lookup);
        zones.Determine("000100:Test.esm", 4, 0);

        var items = adapter.ResolveItems("000900:Test.esm", 3, 7, 4, "000300:Test.esm", 12);
        var item = Assert.Single(items);
        Assert.Equal("000700:Test.esm", item.FormKey);
        Assert.Equal(6, item.Count);
        Assert.Equal(10u, source.Calls[0].Level);
        Assert.Equal(10, zones.LockOf("000100:Test.esm")!.Level);

        Assert.Equal("000888:Test.esm", adapter.ResolveActor("000901:Test.esm", 18, 9, "000300:Test.esm", 15));
        Assert.Equal(10u, source.Calls[1].Level);
        Assert.Equal(10, adapter.LevelForPlaced("000300:Test.esm", 19, 20));
        Assert.Equal(19, adapter.LevelForPlaced("000399:Test.esm", 19, 20));
    }

    [Fact]
    public void AdapterCellAttachKeepsTheStoredZoneLevelAndClearedDetachUsesClearedRespawnTimer()
    {
        var (_, zones, runtime) = Rig();
        var lookup = new FakeEncounterZoneLookup();
        lookup.CellZones["000200:Test.esm"] = "000100:Test.esm";
        var adapter = new EncounterZoneSpawnAdapter(runtime, lookup);

        Assert.False(adapter.CellAttached("000200:Test.esm", 14, 10));
        Assert.Null(zones.LockOf("000100:Test.esm"));
        Assert.True(zones.Determine("000100:Test.esm", 14, 10));
        Assert.True(adapter.CellDetached("000200:Test.esm", 100, cleared: true));
        Assert.False(adapter.CellAttached("000200:Test.esm", 18, 580));
        Assert.Equal(14, zones.LockOf("000100:Test.esm")!.Level);
        Assert.False(adapter.CellAttached("000200:Test.esm", 18, 1060));
        Assert.True(adapter.CellAttached("000200:Test.esm", 18, 1061));
        Assert.Equal(14, zones.LockOf("000100:Test.esm")!.Level);
    }

    [Fact]
    public void AdapterReportsOnlyReferencesOfANeverResettingZone()
    {
        var (source, _, runtime) = Rig();
        source.Zones["000101:Test.esm"] = new EncounterZoneInfo("000101:Test.esm", 0, 0, EncounterZoneFlags.NeverResets);
        var lookup = new FakeEncounterZoneLookup();
        lookup.PlacedZones["000300:Test.esm"] = "000101:Test.esm";
        lookup.PlacedZones["000301:Test.esm"] = "000100:Test.esm";
        var adapter = new EncounterZoneSpawnAdapter(runtime, lookup);

        Assert.True(adapter.ZoneNeverResets("000300:Test.esm"));
        Assert.False(adapter.ZoneNeverResets("000301:Test.esm"));
        Assert.False(adapter.ZoneNeverResets("000399:Test.esm"));
    }

    [Fact]
    public void ContainerExpandRoutesThroughLeveledSpawnServiceAndStripsDeathSuffix()
    {
        var reader = new FakeRecordReader();
        reader.Add("000900:Test.esm", "LVLI", "Loot.EditorId");
        var service = new RecordingSpawnService();
        var containers = new RadicleContainerRecords(reader, 12, null, service, () => 42.5);

        var regular = containers.Expand([new InventoryStack("000900:Test.esm", 3)], "000300:Test.esm");
        Assert.Equal(new[] { new InventoryStack("000555:Test.esm", 6), new InventoryStack("000556:Test.esm", 3) }, regular);
        Assert.Equal("000300:Test.esm", service.ItemCalls[0].PlacedRefKey);
        Assert.Equal(12, service.ItemCalls[0].PlayerLevel);
        Assert.Equal(42.5, service.ItemCalls[0].GameHours);

        var death = containers.Expand([new InventoryStack("000900:Test.esm", 2)], "000300:Test.esm" + RadicleNpcInventoryRecords.DeathSeedSuffix);
        Assert.Equal(new[] { new InventoryStack("000555:Test.esm", 4), new InventoryStack("000556:Test.esm", 2) }, death);
        Assert.Equal("000300:Test.esm", service.ItemCalls[1].PlacedRefKey);
    }
}
