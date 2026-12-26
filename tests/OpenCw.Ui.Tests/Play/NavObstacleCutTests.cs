using System;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavObstacleCutTests
{
    [Fact]
    public void ObndScalesByWorldScaleAndPlacesWithRotation()
    {
        var obnd = new NavPlacedBounds(-35f, 0f, -35f, 35f, 70f, 35f);
        Assert.True(NavObstacleBounds.TryFromObnd(obnd, (float)OpenCommonwealth.Services.WorldScale.Fo4ToGodot, out var local));
        Assert.Equal(1f, local.SizeX, 3);
        Assert.Equal(1f, local.SizeY, 3);
        var placed = NavObstacleBounds.Place(local, 10f, 0f, 20f, new NavPlacedRotation(0f, MathF.PI / 2f, 0f));
        Assert.Equal(9.5f, placed.MinX, 3);
        Assert.Equal(10.5f, placed.MaxX, 3);
        Assert.Equal(19.5f, placed.MinZ, 3);
        Assert.Equal(20.5f, placed.MaxZ, 3);
        var rect = new NavPlacedBounds(-0.5f, 0f, -1f, 0.5f, 1f, 1f);
        var turned = NavObstacleBounds.Place(rect, 10f, 0f, 20f, new NavPlacedRotation(0f, MathF.PI / 2f, 0f));
        Assert.Equal(9f, turned.MinX, 3);
        Assert.Equal(11f, turned.MaxX, 3);
        Assert.Equal(19.5f, turned.MinZ, 3);
        Assert.Equal(20.5f, turned.MaxZ, 3);
        var tilted = NavObstacleBounds.Place(local, 0f, 0f, 0f, new NavPlacedRotation(MathF.PI / 2f, 0f, 0f));
        Assert.Equal(-0.5f, tilted.MinY, 3);
        Assert.False(NavObstacleBounds.TryFromObnd(new NavPlacedBounds(0f, 0f, 0f, 0f, 1f, 1f), 0.01f, out _));
        Assert.False(NavObstacleBounds.TryFromObnd(obnd, 0f, out _));
    }

    [Fact]
    public void DoorActiStatMsttFurnCarveButStructuralMsttRebakes()
    {
        var box = new NavAabb(0f, 0f, 0f, 1f, 1f, 1f);
        Assert.True(NavObstacleBounds.ShouldCarve("DOOR", false, box));
        Assert.True(NavObstacleBounds.ShouldCarve("ACTI", false, box));
        Assert.True(NavObstacleBounds.ShouldCarve("STAT", false, box));
        Assert.True(NavObstacleBounds.ShouldCarve("MSTT", false, box));
        Assert.True(NavObstacleBounds.ShouldCarve("FURN", false, box));
        Assert.True(NavObstacleBounds.ShouldCarve("MISC", false, box));
        Assert.False(NavObstacleBounds.ShouldCarve("MSTT", true, box));
        Assert.False(NavObstacleBounds.ShouldCarve("DOOR", true, box));
        Assert.False(NavObstacleBounds.ShouldCarve("MISC", false, default));
    }

    [Fact]
    public void RegistryRefreshReportsCutOnlyWhenBoundsChange()
    {
        var registry = new NavObstacleRegistry();
        var box = new NavAabb(0f, 0f, 0f, 1f, 1f, 1f);
        registry.Register(new NavObstacleFootprint("t1", "C", box, 0f, true));
        Assert.Equal(NavObstacleUpdate.None, registry.Refresh(new NavObstacleFootprint("t1", "C", box, 0f, true)));
        var moved = new NavAabb(1f, 0f, 0f, 2f, 1f, 1f);
        Assert.Equal(NavObstacleUpdate.Cut, registry.Refresh(new NavObstacleFootprint("t1", "C", moved, 0f, true)));
        Assert.True(registry.TryGet("t1", out var current));
        Assert.Equal(moved, current.Bounds);
        Assert.Equal(NavObstacleUpdate.None, registry.Refresh(new NavObstacleFootprint("missing", "C", moved, 0f, true)));
    }

    [Fact]
    public void RegistryRefreshTreatsStructuralRebakeAsReplacedWithoutCut()
    {
        var registry = new NavObstacleRegistry();
        var box = new NavAabb(0f, 0f, 0f, 1f, 1f, 1f);
        registry.Register(new NavObstacleFootprint("mstt", "C", box, 0f, false));
        var moved = new NavAabb(2f, 0f, 0f, 3f, 1f, 1f);
        Assert.Equal(NavObstacleUpdate.Replaced, registry.Refresh(new NavObstacleFootprint("mstt", "C", moved, 0f, false)));
        Assert.Equal(NavObstacleUpdate.None, registry.Refresh(new NavObstacleFootprint("mstt", "C", moved, 0f, false)));
    }
}
