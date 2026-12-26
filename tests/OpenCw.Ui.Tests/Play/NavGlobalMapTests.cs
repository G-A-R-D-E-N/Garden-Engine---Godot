using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavGlobalMapTests
{
    private static NavGlobalNavmeshInfo Mesh(string navmesh, string? cell, string? world, float x, float y, float z, string[] edges, string[] preferred, string[] doors) =>
        new(navmesh, cell, world, x, y, z, edges, preferred, doors);

    private static NavGlobalMap Sample()
    {
        var data = new NavGlobalMapData(
            [
                Mesh("00000100:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 0f, 0f, 0f, ["00000200:Fallout4.esm", "00000100:Fallout4.esm"], [], ["00012345:Fallout4.esm"]),
                Mesh("00000200:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 10f, 0f, 0f, [], ["00000300:Fallout4.esm"], []),
                Mesh("00000300:Fallout4.esm", "00001001:Fallout4.esm", "00002000:Fallout4.esm", 25f, 0f, 0f, [], [], ["00012345:Fallout4.esm"]),
                Mesh("00000400:Fallout4.esm", "00001002:Fallout4.esm", "00002000:Fallout4.esm", 90f, 0f, 0f, [], [], []),
            ],
            [["00000200:Fallout4.esm", "00000300:Fallout4.esm"]],
            [
                new NavGlobalCellInfo("00001000:Fallout4.esm", "00002000:Fallout4.esm", 1, 2, [], []),
                new NavGlobalCellInfo("00001001:Fallout4.esm", "00002000:Fallout4.esm", 2, 2, [], []),
                new NavGlobalCellInfo("00001002:Fallout4.esm", "00002000:Fallout4.esm", 2, 3, [], []),
            ],
            []);
        return NavGlobalMap.Build(data);
    }

    [Fact]
    public void BuildMergesSelfLinesDuplicatesAndBackLinks()
    {
        var dup = new NavGlobalMapData(
            [
                Mesh("00000100:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 0f, 0f, 0f, ["00000200:Fallout4.esm"], [], ["00012345:Fallout4.esm"]),
                Mesh("00000100:Fallout4.esm".ToUpperInvariant(), "00001000:Fallout4.esm", "00002000:Fallout4.esm", 99f, 99f, 99f, ["00000200:Fallout4.esm"], ["00000300:Fallout4.esm"], ["00012345:Fallout4.esm"]),
                Mesh("00000200:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 10f, 0f, 0f, [], [], []),
                Mesh("00000300:Fallout4.esm", "00001001:Fallout4.esm", "00002000:Fallout4.esm", 20f, 0f, 0f, [], [], []),
            ],
            [],
            [],
            []);
        var map = NavGlobalMap.Build(dup);
        Assert.Equal(3, map.Navmeshes.Count);
        Assert.Equal(0f, map.InfoOf("00000100:Fallout4.esm")!.X);
        Assert.Contains("00000200:Fallout4.esm", map.ConnectionsOf("00000100:Fallout4.esm").Select(c => c.To));
        Assert.Contains(map.ConnectionsOf("00000300:Fallout4.esm"), c => c.To == "00000100:Fallout4.esm" && c.Preferred);
    }

    [Fact]
    public void IslandBoundsPortalAndCrossCellLookupUseRealKeys()
    {
        var map = Sample();
        Assert.True(map.SameIsland("00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(map.SameIsland("00000100:Fallout4.esm", "00000400:Fallout4.esm"));
        Assert.Equal(new NavGlobalBounds(0f, 0f, 0f, 25f, 0f, 0f), map.IslandBoundsOf("00000100:Fallout4.esm"));
        Assert.True(map.IsCrossCell("00000200:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(map.IsCrossCell("00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.Contains(map.CrossCellPortals(), p => p.Door == "00012345:Fallout4.esm");
        Assert.Contains("00000100:Fallout4.esm", map.NavmeshesOfDoor("00012345:Fallout4.esm"));
        Assert.Contains("00000300:Fallout4.esm", map.CrossCellPortals("00001001:Fallout4.esm").SelectMany(p => new[] { p.From, p.To }));
        Assert.True(CrossCellExitPolicy.IsCrossCellExit(map, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsCrossCellExit(map, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
    }

    [Fact]
    public void RouteUsesPreferredEdgesAndRejectsDisconnectedOrUnknown()
    {
        var map = Sample();
        Assert.True(map.Reachable("00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.Equal(
            ["00000100:Fallout4.esm", "00000200:Fallout4.esm", "00000300:Fallout4.esm"],
            map.Route("00000100:Fallout4.esm", "00000300:Fallout4.esm")!.Select(h => h.From).Append("00000300:Fallout4.esm").ToArray());
        Assert.False(map.Reachable("00000100:Fallout4.esm", "00000400:Fallout4.esm"));
        Assert.Null(map.Route(null, "00000300:Fallout4.esm"));
        Assert.Null(map.Route("  ", "00000300:Fallout4.esm"));
    }

    [Fact]
    public void GridLookupReturnsOnlySameWorldNeighbours()
    {
        var map = Sample();
        Assert.Equal("00001001:Fallout4.esm", map.CellAtGrid("00002000:Fallout4.esm", 2, 2));
        Assert.Null(map.CellAtGrid("00002000:Fallout4.esm", 9, 9));
        Assert.Equal(["00001000:Fallout4.esm", "00001002:Fallout4.esm"], map.NeighbourCells("00002000:Fallout4.esm", 2, 2));
        Assert.Equal(["00000100:Fallout4.esm", "00000200:Fallout4.esm"], map.NavmeshesOfCell("00001000:Fallout4.esm"));
    }

    [Fact]
    public void NullAndMalformedDataBuildAnEmptyQueryableMap()
    {
        var empty = NavGlobalMap.Build(null);
        Assert.Empty(empty.Navmeshes);
        Assert.Empty(empty.Cells);
        Assert.Null(empty.InfoOf("00000100:Fallout4.esm"));
        Assert.Equal(-1, empty.IslandOf("00000100:Fallout4.esm"));
        Assert.Null(empty.Route("a", "b"));

        var bad = NavGlobalMap.Build(new NavGlobalMapData(
            [
                Mesh(" ", "00001000:Fallout4.esm", null, float.NaN, 0f, 0f, [], [], []),
                Mesh("00000100:Fallout4.esm", null, null, float.NaN, float.PositiveInfinity, 0f, ["00009900:Fallout4.esm"], [], [" "]),
            ],
            [null!, ["00000100:Fallout4.esm"]],
            [null!, new NavGlobalCellInfo(" ", null, null, null, null!, null!)],
            [null!, "kept", "  "]));
        Assert.Single(bad.Navmeshes);
        Assert.Equal(["kept"], bad.Skipped);
        Assert.Empty(bad.ConnectionsOf("00000100:Fallout4.esm"));
        Assert.Empty(bad.DoorsOf("00000100:Fallout4.esm"));
        Assert.Null(bad.IslandBoundsOf("00000100:Fallout4.esm"));
    }

    [Fact]
    public void CrossCellExitPolicyDetectsDifferentCellAndIsland()
    {
        var map = NavGlobalMap.Build(new NavGlobalMapData(
            [
                new NavGlobalNavmeshInfo("00000100:Fallout4.esm", "00000010:Fallout4.esm", "0000003C:Fallout4.esm", 0, 0, 0, [], [], []),
                new NavGlobalNavmeshInfo("00000200:Fallout4.esm", "00000020:Fallout4.esm", "0000003C:Fallout4.esm", 10, 0, 0, [], [], []),
            ],
            [],
            [],
            []));
        Assert.True(CrossCellExitPolicy.IsCrossCellExit(map, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsCrossCellExit(map, "00000100:Fallout4.esm", "00000100:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000100:Fallout4.esm"));
    }

    [Fact]
    public void IncompleteMapDegradesOpenConsistentlyForCrossCellPolicy()
    {
        var incomplete = NavGlobalMap.Build(new NavGlobalMapData(
            [
                Mesh("00000100:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 0f, 0f, 0f, [], [], []),
                Mesh("00000200:Fallout4.esm", "00001000:Fallout4.esm", "00002000:Fallout4.esm", 10f, 0f, 0f, [], [], []),
            ],
            [],
            [],
            ["NAVI winners:boom"]));
        Assert.False(incomplete.IsComplete);
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(incomplete, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(incomplete, "00000100:Fallout4.esm", "00000100:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(null, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.AllowsCrossCell(incomplete, null, "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsCrossCellExit(incomplete, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsCrossCellExit(incomplete, "00000100:Fallout4.esm", "00000100:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsCrossCellExit(null, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsReachableWithinIsland(incomplete, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
    }

    [Fact]
    public void EveryPluginsNaviOverrideIsMergedPerNavmesh()
    {
        var directory = Directory.CreateTempSubdirectory("opencw-navi-");
        try
        {
            var master = Path.Combine(directory.FullName, "Nav.esm");
            var patch = Path.Combine(directory.FullName, "NavPatch.esp");
            File.WriteAllBytes(master, NaviPlugin(1, null, NaviEntry(0x800, 0x802), NaviEntry(0x802), NaviEntry(0x804)));
            File.WriteAllBytes(patch, NaviPlugin(0, "Nav.esm", NaviEntry(0x802, 0x01000803), NaviEntry(0x01000803)));
            using var env = RadicleEnvironment.Load(new[] { master, patch });

            var skipped = new List<string>();
            var (infos, _) = RadicleNavGlobalMapReader.ReadNavi(env, skipped);
            var map = RadicleNavGlobalMapReader.Read(env);

            Assert.Empty(skipped);
            Assert.Equal(4, infos.Count);
            Assert.Single(infos.Single(i => i.Navmesh!.Value.LocalId == 0x802).Edges);
            Assert.True(map.Reachable("000800:Nav.esm", "000803:NavPatch.esp"));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static byte[] NaviEntry(uint navmesh, params uint[] edges) => Bytes(w =>
    {
        w.Write(navmesh); w.Write(0u); w.Write(0f); w.Write(0f); w.Write(0f); w.Write(0f);
        w.Write((uint)edges.Length);
        foreach (var edge in edges) w.Write(edge);
        w.Write(0u); w.Write(0u); w.Write(false);
        w.Write(0u); w.Write(0u); w.Write(0x811u);
    });

    private static byte[] NaviPlugin(uint flags, string? master, params byte[][] entries)
    {
        var header = new List<(string, byte[])> { ("HEDR", Bytes(w => { w.Write(1.0f); w.Write(1u); w.Write(0x900u); })) };
        if (master != null)
        {
            header.Add(("MAST", Encoding.ASCII.GetBytes(master + "\0")));
            header.Add(("DATA", new byte[8]));
        }
        var navi = PluginRecord("NAVI", 0x801, 0, entries.Select(e => ("NVMI", e)).Prepend(("NVER", BitConverter.GetBytes(15u))));
        return Bytes(w =>
        {
            w.Write(PluginRecord("TES4", 0, flags, header));
            w.Write(Encoding.ASCII.GetBytes("GRUP"));
            w.Write((uint)(24 + navi.Length));
            w.Write(Encoding.ASCII.GetBytes("NAVI"));
            w.Write(0); w.Write(0u); w.Write(0u);
            w.Write(navi);
        });
    }

    private static byte[] PluginRecord(string signature, uint formId, uint flags, IEnumerable<(string Signature, byte[] Data)> fields)
    {
        var body = Bytes(w =>
        {
            foreach (var (name, data) in fields)
            {
                w.Write(Encoding.ASCII.GetBytes(name));
                w.Write((ushort)data.Length);
                w.Write(data);
            }
        });
        return Bytes(w =>
        {
            w.Write(Encoding.ASCII.GetBytes(signature));
            w.Write((uint)body.Length);
            w.Write(flags);
            w.Write(formId);
            w.Write(0u);
            w.Write((ushort)131);
            w.Write((ushort)0);
            w.Write(body);
        });
    }

    private static byte[] Bytes(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) write(writer);
        return stream.ToArray();
    }

    [Fact]
    public void CacheBuildsOncePerOwnerAndInvalidatesCleanly()
    {
        var owner = new object();
        var other = new object();
        var builds = 0;
        NavGlobalMap Build()
        {
            builds++;
            return NavGlobalMap.Build(new NavGlobalMapData([], [], [], []));
        }
        try
        {
            var first = NavGlobalMapCache.GetOrBuild(owner, Build);
            var second = NavGlobalMapCache.GetOrBuild(owner, Build);
            Assert.Same(first, second);
            Assert.Equal(1, builds);
            Assert.Same(first, NavGlobalMapCache.Find(owner));
            Assert.True(NavGlobalMapCache.Remove(owner));
            Assert.Null(NavGlobalMapCache.Find(owner));
            var third = NavGlobalMapCache.GetOrBuild(owner, Build);
            Assert.NotSame(first, third);
            Assert.Equal(2, builds);
            Assert.Null(NavGlobalMapCache.Find(other));
        }
        finally
        {
            NavGlobalMapCache.Remove(owner);
            NavGlobalMapCache.Remove(other);
        }
    }

    [Fact]
    public void CacheStoresIncompleteMapOncePerOwnerAndInvalidatesCleanly()
    {
        var owner = new object();
        var builds = 0;
        NavGlobalMap Build()
        {
            builds++;
            if (builds == 1) return NavGlobalMap.Build(new NavGlobalMapData([], [], [], ["read failed"]));
            return NavGlobalMap.Build(new NavGlobalMapData([], [], [], []));
        }
        try
        {
            var incomplete = NavGlobalMapCache.GetOrBuild(owner, Build);
            var cached = NavGlobalMapCache.GetOrBuild(owner, Build);
            Assert.Same(incomplete, cached);
            Assert.False(incomplete.IsComplete);
            Assert.Equal(1, builds);
            Assert.True(NavGlobalMapCache.Remove(owner));
            var map = NavGlobalMapCache.GetOrBuild(owner, Build);
            Assert.True(map.IsComplete);
            Assert.Equal(2, builds);
        }
        finally
        {
            NavGlobalMapCache.Remove(owner);
        }
    }

    [Fact]
    public void ServiceAllowsWalkMirrorsCrossCellPolicyForPortalAndIslandLegs()
    {
        var map = Sample();
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000200:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.AllowsCrossCell(map, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));
        Assert.True(map.HasPortalBetween("00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.True(map.HasCrossCellPortal("00000100:Fallout4.esm", "00000300:Fallout4.esm", "00012345:Fallout4.esm"));
        Assert.False(map.HasCrossCellPortal("00000100:Fallout4.esm", "00000400:Fallout4.esm", "00012345:Fallout4.esm"));
        Assert.Empty(map.CrossCellPortals("00001002:Fallout4.esm"));
        Assert.Equal(1, map.CrossCellPortals().Count);
        Assert.Equal("00012345:Fallout4.esm", Assert.Single(map.CrossCellPortals()).Door);
    }

    [Fact]
    public void ServiceTripStaysWithinIslandUsesLivePolicyForPortalLeg()
    {
        var map = Sample();
        var viaDoor = new NavTrip([new NavTripLeg(new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0), [new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0)], 1f, "00012345:Fallout4.esm", false)]);
        var wrongDoor = new NavTrip([new NavTripLeg(new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0), [new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0)], 1f, "00009999:Fallout4.esm", false)]);
        Assert.True(CrossCellExitPolicy.TripStaysWithinIsland(map, viaDoor, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.TripStaysWithinIsland(map, wrongDoor, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.True(CrossCellExitPolicy.IsReachableWithinIsland(map, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.IsReachableWithinIsland(map, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));
    }

    [Fact]
    public void TripStaysWithinIslandRejectsCrossIslandLegsAndAcceptsPortalLegs()
    {
        var map = Sample();
        var good = new NavTrip([new NavTripLeg(new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0), [new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000300:Fallout4.esm", 0)], 1f, "00012345:Fallout4.esm", false)]);
        Assert.True(CrossCellExitPolicy.TripStaysWithinIsland(map, good, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        var bad = new NavTrip([new NavTripLeg(new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000400:Fallout4.esm", 0), [new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000400:Fallout4.esm", 0)], 1f, null, false)]);
        Assert.False(CrossCellExitPolicy.TripStaysWithinIsland(map, bad, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.TripStaysWithinIsland(map, null, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
        Assert.False(CrossCellExitPolicy.TripStaysWithinIsland(null, good, "00000100:Fallout4.esm", "00000300:Fallout4.esm"));
    }

    [Fact]
    public void TripStaysWithinIslandAcceptsCrossIslandDoorTeleportTrip()
    {
        var map = Sample();
        var doorLeg = new NavTripLeg(
            new NavSpot("00000100:Fallout4.esm", 0),
            new NavSpot("00000100:Fallout4.esm", 1),
            [new NavSpot("00000100:Fallout4.esm", 0), new NavSpot("00000100:Fallout4.esm", 1)],
            2f,
            "00012345:Fallout4.esm",
            false);
        var destinationLeg = new NavTripLeg(
            new NavSpot("00000400:Fallout4.esm", 0),
            new NavSpot("00000400:Fallout4.esm", 2),
            [new NavSpot("00000400:Fallout4.esm", 0), new NavSpot("00000400:Fallout4.esm", 2)],
            3f,
            null,
            false);
        var teleportTrip = new NavTrip([doorLeg, destinationLeg]);
        Assert.True(CrossCellExitPolicy.TripStaysWithinIsland(map, teleportTrip, "00000100:Fallout4.esm", "00000400:Fallout4.esm"));
    }
}
