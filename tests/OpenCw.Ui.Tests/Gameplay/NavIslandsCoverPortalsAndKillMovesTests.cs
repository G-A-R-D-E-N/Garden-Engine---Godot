using System.Globalization;
using System.Numerics;
using System.Threading;
using OpenCommonwealth;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

[Collection("PlayerHealth")]
public sealed class NavIslandsCoverPortalsAndKillMovesTests
{
    [Fact]
    public void KillMoveSessionDoesNotDoubleEndOnReentrantInterrupt()
    {
        var attackerIdle = new PairedIdleFacts("IDLE_A", null, "KillMove", true, "IDLE_V", 1.0, true);
        var victimIdle = new PairedIdleFacts("IDLE_V", null, "KillMove", true, "IDLE_A", 1.0, true);
        var session = new PairedKillMoveSession();
        int endedCount = 0;
        session.DamageDue += s => s.Interrupt("victim died");
        session.Ended += (_, _) => endedCount++;

        Assert.True(session.TryBegin(KillMovePlan.Create("attacker", "victim", attackerIdle, victimIdle, 50.0)));
        Assert.Equal(KillMoveAdvance.Ended, session.Advance(2.0, hitFrame: false));
        Assert.Equal(1, endedCount);
        Assert.Equal(KillMoveEndKind.Interrupted, session.EndKind);
    }

    [Fact]
    public void CrossCellPolicyPreferredPathsCoverKeysAndCrowdSeparationWorkCleanly()
    {
        var map = NavGlobalMap.Build(new NavGlobalMapData(
            [
                new NavGlobalNavmeshInfo("00000100:Fallout4.esm", "CELL1", "WRLD1", 0f, 0f, 0f, [], [], []),
                new NavGlobalNavmeshInfo("00000400:Fallout4.esm", "CELL2", "WRLD1", 50f, 0f, 0f, [], [], ["DOOR1"]),
            ], [], [
                new NavGlobalCellInfo("CELL1", "WRLD1", 0, 0, ["00000100:Fallout4.esm"], []),
                new NavGlobalCellInfo("CELL2", "WRLD1", 1, 0, ["00000400:Fallout4.esm"], ["DOOR1"]),
            ], []));
        var s0 = new NavSpot("00000100:Fallout4.esm", 0);
        var s1 = new NavSpot("00000400:Fallout4.esm", 0);
        var trip = new NavTrip([new NavTripLeg(s0, s0, [s0], 1f, null, false), new NavTripLeg(s1, s1, [s1], 1f, "DOOR1", false)]);
        Assert.False(CrossCellExitPolicy.TripStaysWithinIsland(map, trip, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));

        var map2 = NavGlobalMap.Build(new NavGlobalMapData(
            [
                new NavGlobalNavmeshInfo("00000100:Fallout4.esm", "CELL1", "WRLD1", 0f, 0f, 0f, [], [], []),
                new NavGlobalNavmeshInfo("00000200:Fallout4.esm", "CELL1", "WRLD1", 10f, 0f, 0f, [], [], []),
            ],
            [["00000100:Fallout4.esm", "00000100:fallout4.esm", "00000200:Fallout4.esm"]],
            [new NavGlobalCellInfo("CELL1", "WRLD1", 0, 0, ["00000100:Fallout4.esm", "00000200:Fallout4.esm"], [])], []));
        Assert.Equal("00000200:Fallout4.esm", Assert.Single(map2.ConnectionsOf("00000100:Fallout4.esm")).To);

        var prev = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var cover = new NavCoverNode("0001:Test.esm", 3, new NavCoverEdge(1.25f, 2.5f, 3.75f, 4.5f, 5.25f, 6.5f), 0, CoverHeight.Low);
            Assert.Equal("0001:Test.esm|3|1.25,2.50,3.75>4.50,5.25,6.50", NavCoverReservations.Key(cover));
        }
        finally { Thread.CurrentThread.CurrentCulture = prev; }
        Assert.Equal(NavCoverSettings.Default, NavCoverSettings.From(name => name == NavCoverSettings.HighBonusSetting ? -5f : 0.5f));
        Assert.Null(NavCoverMeta.Parse("|-1|0,0,0|1,0,0|0"));

        var neighbours = new NavSpatialEntry<string>[]
        {
            new("badX", float.NaN, 0f, 0f, 0.5f, 1f),
            new("good", 0.2f, 0f, 0f, 0.5f, 1f),
        };
        var (px, pz) = NavCrowdSolver.ComputeSeparation("self", 0f, 0f, 0f, 0.5f, neighbours, 2f);
        Assert.True(float.IsFinite(px) && float.IsFinite(pz) && px < 0f);
    }

    [Fact]
    public void GlobalMapPortalsHeightmapOverflowAndFlightReachWorkCleanly()
    {
        var map = NavGlobalMap.Build(new NavGlobalMapData(
            [
                new NavGlobalNavmeshInfo("0001:Test.esm", "CELL1", "WRLD1", 0f, 0f, 0f, [], [], ["DOOR_A", "DOOR_SAME"]),
                new NavGlobalNavmeshInfo("0002:Test.esm", "CELL2", "WRLD1", 10f, 0f, 0f, [], [], ["DOOR_A"]),
                new NavGlobalNavmeshInfo("0003:Test.esm", "CELL1", "WRLD1", 5f, 0f, 0f, [], [], ["DOOR_SAME"]),
            ], [], [
                new NavGlobalCellInfo("CELL1", "WRLD1", 0, 0, ["0001:Test.esm", "0003:Test.esm"], ["DOOR_A", "DOOR_SAME"]),
                new NavGlobalCellInfo("CELL2", "WRLD1", 1, 0, ["0002:Test.esm"], ["DOOR_A"]),
            ], []));
        Assert.True(map.HasPortalBetween("0001:Test.esm", "0002:Test.esm"));
        Assert.True(map.HasCrossCellPortal("0001:Test.esm", "0002:Test.esm", "door_a"));
        Assert.False(map.HasPortalBetween("0001:Test.esm", "0003:Test.esm"));

        Assert.Empty(NavGeometryHarvest.BuildHeightMapFaces(2, 2, new double[] { 0.0, 1e300, 0.0, 0.0 }));
        Assert.Empty(NavGeometryHarvest.BuildHeightMapFaces(65536, 65536, new float[4]));

        var flight = new PackageFlight(5f, 10f);
        var from = new Vector3(1f, 2f, 3f);
        Assert.Equal(from, flight.Next(from, Vector3.Zero, float.NaN));
        Assert.Equal(from, flight.Next(from, Vector3.Zero, float.PositiveInfinity));
        Assert.True(Vector3.Distance(from, flight.Next(from, Vector3.Zero, 2f)) <= 2.001f);
    }
}
