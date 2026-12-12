using System;
using OpenCw.Ui.Tests;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class DynamicNavcutTests
{
    private const string CellKey = "TestCell";
    private const string WallBase = "Fallout4.esm:00010001";
    private const string ChairBase = "Fallout4.esm:00010002";
    private const string DoorBase = "Fallout4.esm:00010003";
    private const string Token = "Built:000001";

    private static FakeRecordReader ReaderWithBounds()
    {
        var reader = new FakeRecordReader();
        var wall = reader.Add(WallBase, "STAT", "TestWall");
        wall.Lists["OBND"] = ["-100", "-20", "0", "100", "20", "150"];
        var chair = reader.Add(ChairBase, "FURN", "TestChair");
        chair.Lists["OBND"] = ["-30", "-30", "0", "30", "30", "80"];
        reader.Add(DoorBase, "STAT", "TestDoorNoBounds");
        return reader;
    }

    private static NavmeshData TwoTriangles()
    {
        float[] vertices =
        [
            -2f, 0f, -2f,
            0f, 0f, -2f,
            -2f, 0f, 0f,
            0f, 0f, 0f,
            2f, 0f, -2f,
            2f, 0f, 0f,
        ];
        int[] triangles = [0, 1, 2, 3, 4, 5];
        return new NavmeshData("TestNavmesh", vertices, triangles, []);
    }

    [Fact]
    public void ReadsObndBoundsOnlyForNavcutSignatures()
    {
        var reader = ReaderWithBounds();
        float scale = WorldScale.Fo4ToGodot;
        Assert.True(NavcutRecords.TryReadLocalBounds(reader, WallBase, out var wall));
        Assert.Equal(-100f * scale, wall.MinX, 6);
        Assert.Equal(0f, wall.MinY, 6);
        Assert.Equal(-20f * scale, wall.MinZ, 6);
        Assert.Equal(100f * scale, wall.MaxX, 6);
        Assert.Equal(150f * scale, wall.MaxY, 6);
        Assert.Equal(20f * scale, wall.MaxZ, 6);
        Assert.True(NavcutRecords.TryReadLocalBounds(reader, ChairBase, out var chair));
        Assert.Equal(-30f * scale, chair.MinX, 6);
        Assert.Equal(30f * scale, chair.MaxX, 6);
        Assert.False(NavcutRecords.TryReadLocalBounds(reader, DoorBase, out _));
        Assert.False(NavcutRecords.TryReadLocalBounds(reader, "Fallout4.esm:00019999", out _));
        Assert.True(NavcutRecords.IsNavcutSignature("STAT"));
        Assert.True(NavcutRecords.IsNavcutSignature("FURN"));
        Assert.True(NavcutRecords.IsNavcutSignature("CONT"));
        Assert.True(NavcutRecords.IsNavcutSignature("ACTI"));
        Assert.False(NavcutRecords.IsNavcutSignature("NAVM"));
        Assert.False(NavcutRecords.IsNavcutSignature("REFR"));
    }

    [Fact]
    public void ObndConversionUsesUnitsPerMeterAndFo4ToGodotAxes()
    {
        float scale = WorldScale.Fo4ToGodot;
        var fo4 = new NavAabb(-70f, -140f, -10f, 70f, 0f, 210f);
        var godot = NavcutRecords.FromFo4Obnd(fo4);
        Assert.Equal(-70f * scale, godot.MinX, 6);
        Assert.Equal(-10f * scale, godot.MinY, 6);
        Assert.Equal(0f, godot.MinZ, 6);
        Assert.Equal(70f * scale, godot.MaxX, 6);
        Assert.Equal(210f * scale, godot.MaxY, 6);
        Assert.Equal(140f * scale, godot.MaxZ, 6);
        Assert.Equal(140f * scale, godot.SizeX, 6);
        Assert.Equal(220f * scale, godot.SizeY, 6);
        Assert.Equal(140f * scale, godot.SizeZ, 6);
        Assert.True(godot.MinZ < godot.MaxZ);
        Assert.True(godot.MinY < godot.MaxY);
    }

    [Fact]
    public void ObndWorldFootprintDoesNotOverwriteDirectFootprint()
    {
        var reader = ReaderWithBounds();
        Assert.True(NavcutRecords.TryReadLocalBounds(reader, WallBase, out var local));
        var fromObnd = NavcutFootprint.WorldFromLocal(Token, CellKey, local, 0f, 0f, 0f, 0f);
        var direct = NavcutFootprint.WorldFromLocal(Token, CellKey, new NavAabb(-1f, 0f, -0.25f, 1f, 2f, 0.25f), 0f, 0f, 0f, 0f);
        Assert.NotEqual(direct.Bounds, fromObnd.Bounds);
        Assert.Equal(200f * WorldScale.Fo4ToGodot, fromObnd.Bounds.SizeX, 6);
        Assert.Equal(40f * WorldScale.Fo4ToGodot, fromObnd.Bounds.SizeZ, 6);
        Assert.Equal(150f * WorldScale.Fo4ToGodot, fromObnd.Bounds.SizeY, 6);
        Assert.Equal(2f, direct.Bounds.SizeX);
        Assert.Equal(0.5f, direct.Bounds.SizeZ);
        Assert.Equal(2f, direct.Bounds.SizeY);
    }

    [Fact]
    public void WorldFootprintRotatesLocalBoundsByYaw()
    {
        var local = new NavAabb(-1f, 0f, -0.25f, 1f, 2f, 0.25f);
        var flat = NavcutFootprint.WorldFromLocal(Token, CellKey, local, 10f, 0f, 5f, 0f);
        Assert.Equal(9f, flat.Bounds.MinX);
        Assert.Equal(11f, flat.Bounds.MaxX);
        Assert.Equal(4.75f, flat.Bounds.MinZ);
        Assert.Equal(5.25f, flat.Bounds.MaxZ);
        Assert.Equal(2f, flat.Bounds.MaxY);
        var turned = NavcutFootprint.WorldFromLocal(Token, CellKey, local, 10f, 0f, 5f, MathF.PI / 2f);
        Assert.Equal(9.75f, turned.Bounds.MinX, 0.001f);
        Assert.Equal(10.25f, turned.Bounds.MaxX, 0.001f);
        Assert.Equal(4f, turned.Bounds.MinZ, 0.001f);
        Assert.Equal(6f, turned.Bounds.MaxZ, 0.001f);
    }

    [Fact]
    public void RegistryRegisterMoveRemoveAndCellScoping()
    {
        var registry = new DynamicNavcutRegistry();
        var local = new NavAabb(-1f, 0f, -1f, 1f, 2f, 1f);
        var placed = NavcutFootprint.WorldFromLocal(Token, CellKey, local, 0f, 0f, 0f, 0f);
        registry.Register(placed);
        Assert.Equal(1, registry.Count);
        Assert.True(registry.TryGet(Token, out var found));
        Assert.Equal(Token, found.RefKey);
        Assert.Equal(1L, registry.Revision);
        var movedBounds = new NavAabb(4f, 0f, 4f, 6f, 2f, 6f);
        Assert.True(registry.Move(Token, movedBounds, 0.5f));
        Assert.True(registry.TryGet(Token, out var moved));
        Assert.Equal(movedBounds, moved.Bounds);
        Assert.Equal(0.5f, moved.YawRadians);
        Assert.False(registry.Move("Fallout4.esm:00019999", movedBounds, 0f));
        Assert.True(registry.Remove(Token));
        Assert.Equal(0, registry.Count);
        Assert.False(registry.Remove(Token));
        registry.Register(NavcutFootprint.WorldFromLocal("Built:000002", CellKey, local, 0f, 0f, 0f, 0f));
        registry.Register(NavcutFootprint.WorldFromLocal("Built:000003", "OtherCell", local, 0f, 0f, 0f, 0f));
        Assert.Equal(2, registry.Count);
        Assert.Single(registry.InCell(CellKey));
        Assert.Equal(1, registry.RemoveCell(CellKey));
        Assert.Single(registry.InCell("OtherCell"));
        registry.Clear();
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void PlacedWallBlocksTriangleUntilRemoved()
    {
        var reader = ReaderWithBounds();
        Assert.True(NavcutRecords.TryReadLocalBounds(reader, WallBase, out var local));
        var mesh = TwoTriangles();
        var registry = new DynamicNavcutRegistry();
        float scale = WorldScale.Fo4ToGodot;
        var placedWall = NavcutFootprint.WorldFromLocal(Token, CellKey, local, -1.5f, 0f, -1f, 0f);
        Assert.Equal(-1.5f - 100f * scale, placedWall.Bounds.MinX, 6);
        Assert.Equal(0f, placedWall.Bounds.MinY, 6);
        Assert.Equal(-1f - 20f * scale, placedWall.Bounds.MinZ, 6);
        Assert.Equal(-1.5f + 100f * scale, placedWall.Bounds.MaxX, 6);
        Assert.Equal(150f * scale, placedWall.Bounds.MaxY, 6);
        Assert.Equal(-1f + 20f * scale, placedWall.Bounds.MaxZ, 6);
        registry.Register(placedWall);
        Assert.True(registry.TryGet(Token, out var registered));
        Assert.Equal(placedWall.Bounds, registered.Bounds);
        Assert.True(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 1, registry, CellKey));
        var blocked = NavcutBlocking.BlockedTriangles(mesh, registry, CellKey);
        Assert.Single(blocked);
        Assert.Equal(0, blocked[0]);
        Assert.True(NavcutBlocking.IsEdgeBlocked(mesh, 0, 1, registry, CellKey));
        Assert.False(NavcutBlocking.IsEdgeBlocked(mesh, 1, 0, registry, CellKey));
        Assert.True(registry.Remove(Token));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
        Assert.Empty(NavcutBlocking.BlockedTriangles(mesh, registry, CellKey));
    }

    [Fact]
    public void MovedCutReopensOldTriangleAndBlocksNewOne()
    {
        var mesh = TwoTriangles();
        var registry = new DynamicNavcutRegistry();
        var local = new NavAabb(-0.5f, 0f, -0.5f, 0.5f, 2f, 0.5f);
        registry.Register(NavcutFootprint.WorldFromLocal(Token, CellKey, local, -1f, 0f, -1f, 0f));
        Assert.True(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 1, registry, CellKey));
        var moved = NavcutFootprint.WorldFromLocal(Token, CellKey, local, 1.5f, 0f, -1f, 0f);
        Assert.True(registry.Move(Token, moved.Bounds, 0f));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
        Assert.True(NavcutBlocking.IsBlocked(mesh, 1, registry, CellKey));
        Assert.True(NavcutBlocking.SegmentBlocked(new NavPoint3(1f, 0.5f, -1f), new NavPoint3(2f, 0.5f, -1f), registry, CellKey));
        Assert.False(NavcutBlocking.SegmentBlocked(new NavPoint3(-2f, 0.5f, -1f), new NavPoint3(-1f, 0.5f, -1f), registry, CellKey));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 1, registry, "OtherCell"));
    }

    [Fact]
    public void TallWallDoesNotBlockFloorAboveItsTop()
    {
        var mesh = TwoTriangles();
        var registry = new DynamicNavcutRegistry();
        var low = NavcutFootprint.WorldFromLocal(Token, CellKey, new NavAabb(-1f, 0f, -1f, 1f, 1f, 1f), 0f, -3f, 0f, 0f);
        registry.Register(low);
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
        Assert.False(NavcutBlocking.SegmentBlocked(new NavPoint3(-1f, 0f, -1f), new NavPoint3(1f, 0f, -1f), registry, CellKey));
    }

    [Fact]
    public void SlantedTriangleHighEdgeDoesNotTriggerXZCrossBlock()
    {
        float[] vertices =
        [
            -2f, 10f, 0.5f,
            2f, 10f, 0.5f,
            0f, 0f, 10f,
        ];
        int[] triangles = [0, 1, 2];
        var mesh = new NavmeshData("SlantedMesh", vertices, triangles, []);
        var registry = new DynamicNavcutRegistry();
        registry.Register(NavcutFootprint.WorldFromLocal(Token, CellKey, new NavAabb(-1f, 0f, -1f, 1f, 1f, 1f), 0f, 0f, 0f, 0f));
        Assert.False(NavcutBlocking.IsBlocked(mesh, 0, registry, CellKey));
    }

    [Fact]
    public void SegmentBlockedIgnoresContainingStartWhenRequested()
    {
        var registry = new DynamicNavcutRegistry();
        registry.Register(NavcutFootprint.WorldFromLocal(Token, CellKey, new NavAabb(-1f, 0f, -1f, 1f, 2f, 1f), 0f, 0f, 0f, 0f));
        Assert.True(NavcutBlocking.SegmentBlocked(new NavPoint3(0f, 0.5f, 0f), new NavPoint3(3f, 0.5f, 0f), registry, CellKey));
        Assert.False(NavcutBlocking.SegmentBlocked(new NavPoint3(0f, 0.5f, 0f), new NavPoint3(3f, 0.5f, 0f), registry, CellKey, ignoreContainingStart: true));
        Assert.True(NavcutBlocking.SegmentBlocked(new NavPoint3(-3f, 0.5f, 0f), new NavPoint3(3f, 0.5f, 0f), registry, CellKey, ignoreContainingStart: true));
    }

    [Fact]
    public void RegistryRejectsNonFiniteAndNonBlockingFootprints()
    {
        var registry = new DynamicNavcutRegistry();
        registry.Register(new NavcutFootprint(Token, CellKey, new NavAabb(float.NaN, 0f, 0f, 1f, 1f, 1f), 0f, true));
        Assert.Equal(0, registry.Count);
        registry.Register(new NavcutFootprint(Token, CellKey, new NavAabb(0f, 0f, 0f, 1f, 1f, 1f), 0f, false));
        Assert.Equal(0, registry.Count);
        Assert.False(NavcutBlocking.IsBlocked(null!, 0, registry, CellKey));
        Assert.False(NavcutBlocking.IsBlocked(TwoTriangles(), -1, registry, CellKey));
        Assert.False(NavcutBlocking.SegmentBlocked(new NavPoint3(float.NaN, 0f, 0f), new NavPoint3(1f, 0f, 0f), registry, CellKey));
    }
}
