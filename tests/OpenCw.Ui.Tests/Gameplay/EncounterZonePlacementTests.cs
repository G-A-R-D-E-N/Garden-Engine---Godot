using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Lists;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class EncounterZonePlacementTests
{
    private const string Cellar = "000200:Test.esm";
    private const string Vault = "000201:Test.esm";
    private const string Surface = "000300:Test.esm";
    private const string Island = "000301:Test.esm";
    private const string CellarZone = "000100:Test.esm";
    private const string VaultZone = "000101:Test.esm";
    private const string SurfaceZone = "000102:Test.esm";
    private const string IslandZone = "000103:Test.esm";

    private sealed class Source : ILeveledListSource
    {
        public int? HoursToRespawnCell => 480;
        public int? HoursToRespawnCellCleared => 960;
        public LeveledListInfo? List(string listKey) => null;
        public LeveledPickCountOutcome Pick(string listKey, uint level, ulong seed, LeveledFlagsOverride flags) => default;
        public EncounterZoneInfo? Zone(string zoneKey) => new(zoneKey, 0, 0, EncounterZoneFlags.None);
    }

    private sealed class Lookup : IEncounterZoneLookup
    {
        private readonly Dictionary<string, string> _zones = new(StringComparer.OrdinalIgnoreCase)
        {
            [Cellar] = CellarZone,
            [Vault] = VaultZone,
            [Surface] = SurfaceZone,
            [Island] = IslandZone,
        };

        public string? ZoneOfPlaced(string? placedRefKey) => null;
        public string? ZoneOfCell(string? cellKey) => cellKey is not null && _zones.TryGetValue(cellKey, out var zone) ? zone : null;
        public string? ZoneOfWorldspace(string? worldKey) => ZoneOfCell(worldKey);
    }

    private static int? Level(EncounterZoneRuntime zones, string zone) => zones.LockOf(zone)?.Level;

    private static void Run(EncounterZonePlacements placements, EncounterZoneRuntime zones, int playerLevel) =>
        placements.Determine(zones, new Lookup(), playerLevel);

    [Fact]
    public void BeingPlacedInADifferentInteriorDeterminesThatCellZoneOnly()
    {
        var placements = new EncounterZonePlacements();
        var zones = new EncounterZoneRuntime(new Source());

        placements.EnterInterior(Cellar);
        Run(placements, zones, 7);
        Assert.Equal(7, Level(zones, CellarZone));
        Assert.Equal(1, zones.LockedZones);

        zones.Reset(CellarZone);
        placements.EnterInterior(Cellar);
        Assert.False(placements.HasPending);

        placements.EnterInterior(Vault);
        Run(placements, zones, 9);
        Assert.Equal(9, Level(zones, VaultZone));
        Assert.Null(Level(zones, CellarZone));
    }

    [Fact]
    public void TheWorldspaceZoneIsDeterminedOnlyWhenTheCurrentWorldspaceChanges()
    {
        var placements = new EncounterZonePlacements();
        var zones = new EncounterZoneRuntime(new Source());

        placements.Outdoors(Surface);
        Run(placements, zones, 5);
        Assert.Equal(5, Level(zones, SurfaceZone));

        zones.Reset(SurfaceZone);
        placements.Outdoors(Surface);
        placements.EnterInterior(Cellar);
        Run(placements, zones, 6);
        placements.Outdoors(Surface);
        Assert.False(placements.HasPending);
        Assert.Null(Level(zones, SurfaceZone));

        placements.Outdoors(Island);
        Run(placements, zones, 8);
        Assert.Equal(8, Level(zones, IslandZone));
    }

    [Fact]
    public void ReturningToAnUnloadedPlaceInTheSameWorldspaceDeterminesAgain()
    {
        var placements = new EncounterZonePlacements();
        var zones = new EncounterZoneRuntime(new Source());
        placements.Outdoors(Surface);
        Run(placements, zones, 5);
        zones.Reset(SurfaceZone);

        placements.Outdoors(Surface, reloaded: true);
        Run(placements, zones, 11);

        Assert.Equal(11, Level(zones, SurfaceZone));
    }

    [Fact]
    public void PreloadingAnExteriorSwitchesTheHeldWorldspaceOnlyFromIndoors()
    {
        var placements = new EncounterZonePlacements();
        var zones = new EncounterZoneRuntime(new Source());
        placements.Outdoors(Surface);
        Run(placements, zones, 5);

        placements.PreloadWorldspace(Island);
        Assert.False(placements.HasPending);

        placements.EnterInterior(Cellar);
        placements.PreloadWorldspace(Island);
        Run(placements, zones, 12);
        Assert.Equal(12, Level(zones, IslandZone));
        Assert.Equal(Island, placements.Worldspace);

        zones.Reset(SurfaceZone);
        placements.Outdoors(Surface);
        Run(placements, zones, 13);
        Assert.Equal(13, Level(zones, SurfaceZone));
    }

    [Fact]
    public void RestoringASaveTracksThePlaceWithoutDeterminingIt()
    {
        var placements = new EncounterZonePlacements { Restoring = true };
        placements.Outdoors(Surface);
        placements.EnterInterior(Cellar);
        Assert.False(placements.HasPending);

        placements.Restoring = false;
        placements.EnterInterior(Cellar);
        placements.Outdoors(Surface);
        Assert.False(placements.HasPending);

        placements.Clear();
        placements.Outdoors(Surface);
        Assert.True(placements.HasPending);
    }
}
