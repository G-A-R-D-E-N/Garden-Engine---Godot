using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavTripPlannerTests
{
    private static NavmeshData MakeMesh(string key, float[] verts, int[] tris) =>
        new(key, verts, tris, Array.Empty<NavDoor>());

    [Fact]
    public void FindBestSnapsNearEdgeWithinFallbackRadiusAndRejectsFarPoints()
    {
        var mesh = MakeMesh("00000100:Fallout4.esm",
            [0f, 0f, 0f, 10f, 0f, 0f, 0f, 0f, 10f],
            [0, 1, 2]);

        Assert.Equal(-1, NavTriangleLocator.Find(mesh, -0.5f, 0f, 2f));

        var nearHit = NavTriangleLocator.FindBest(mesh, -0.5f, 0.2f, 2f);
        Assert.True(nearHit.Found);
        Assert.False(nearHit.IsExact);
        Assert.Equal(0, nearHit.Triangle);
        Assert.InRange(nearHit.HorizontalDistanceSq, 0.24f, 0.26f);
        Assert.InRange(nearHit.VerticalGap, 0.19f, 0.21f);

        var farHit = NavTriangleLocator.FindBest(mesh, -2.5f, 0f, 2f);
        Assert.False(farHit.Found);

        Assert.False(NavTriangleLocator.FindBest(mesh, float.NaN, 0f, 2f).Found);
        Assert.False(NavTriangleLocator.FindBest(mesh, 2f, float.PositiveInfinity, 2f).Found);
    }

    [Fact]
    public void IsBetterHitPrefersExactOverFallbackAndClosestVerticalFloorAcrossMeshes()
    {
        var lowerFloor = MakeMesh("00000200:Fallout4.esm",
            [0f, 0f, 0f, 10f, 0f, 0f, 0f, 0f, 10f],
            [0, 1, 2]);
        var upperFloor = MakeMesh("00000201:Fallout4.esm",
            [0f, 3.0f, 0f, 10f, 3.0f, 0f, 0f, 3.0f, 10f],
            [0, 1, 2]);

        var lowerHit = NavTriangleLocator.FindBest(lowerFloor, 2f, 2.7f, 2f);
        var upperHit = NavTriangleLocator.FindBest(upperFloor, 2f, 2.7f, 2f);

        Assert.False(lowerHit.Found);
        Assert.True(upperHit.Found);
        Assert.True(NavTriangleLocator.IsBetterHit(upperHit, lowerHit));

        var midLower = NavTriangleLocator.FindBest(lowerFloor, 2f, 2.1f, 2f);
        var midUpper = NavTriangleLocator.FindBest(upperFloor, 2f, 2.1f, 2f);
        Assert.True(midLower.Found);
        Assert.True(midUpper.Found);
        Assert.True(NavTriangleLocator.IsBetterHit(midUpper, midLower));
        Assert.False(NavTriangleLocator.IsBetterHit(midLower, midUpper));

        var fallbackHit = new NavTriangleHit(0, 0.05f, 0.16f, false);
        var exactHit = new NavTriangleHit(1, 0.8f, 0f, true);
        Assert.True(NavTriangleLocator.IsBetterHit(exactHit, fallbackHit));
        Assert.False(NavTriangleLocator.IsBetterHit(fallbackHit, exactHit));
    }

    [Fact]
    public void ExecutorAdvancesAcrossMultiCellDoorTripAndCompletes()
    {
        var leg1 = new NavTripLeg(
            new NavSpot("NM_Ext", 0),
            new NavSpot("NM_Ext", 4),
            [new NavSpot("NM_Ext", 0), new NavSpot("NM_Ext", 4)],
            12f,
            "00012345:Fallout4.esm",
            true);
        var leg2 = new NavTripLeg(
            new NavSpot("NM_Int", 1),
            new NavSpot("NM_Int", 9),
            [new NavSpot("NM_Int", 1), new NavSpot("NM_Int", 9)],
            8f,
            null,
            false);
        var trip = new NavTrip([leg1, leg2]);

        var executor = new NavTripExecutor();
        Assert.Equal(NavTripStatus.Idle, executor.Status);
        Assert.True(executor.Start(trip));
        Assert.Equal(NavTripStatus.WalkingLeg, executor.Status);
        Assert.Equal(0, executor.CurrentLegIndex);
        Assert.Equal(leg1, executor.CurrentLeg);

        Assert.Equal(NavTripStatus.WaitingForDoor, executor.OnLegReached());
        Assert.Equal("00012345:Fallout4.esm", executor.PendingExitDoor);
        Assert.False(executor.OnDoorCrossed("00099999:Fallout4.esm"));
        Assert.Equal(NavTripStatus.WaitingForDoor, executor.Status);

        Assert.True(executor.OnDoorCrossed("00012345:FALLOUT4.ESM"));
        Assert.Equal(NavTripStatus.WalkingLeg, executor.Status);
        Assert.Equal(1, executor.CurrentLegIndex);
        Assert.Equal(leg2, executor.CurrentLeg);
        Assert.Null(executor.PendingExitDoor);

        Assert.Equal(NavTripStatus.Completed, executor.OnLegReached());
        Assert.Equal(2, executor.CompletedLegs);
        Assert.Null(executor.CurrentLeg);

        executor.Abort();
        Assert.Equal(NavTripStatus.Completed, executor.Status);
        Assert.Equal(2, executor.CompletedLegs);
    }

    [Fact]
    public void ExecutorRetriesWithinBudgetThenFailsAndSupportsResetAndAbort()
    {
        var leg = new NavTripLeg(
            new NavSpot("NM_A", 0),
            new NavSpot("NM_A", 2),
            [new NavSpot("NM_A", 0), new NavSpot("NM_A", 2)],
            5f,
            null,
            false);
        var executor = new NavTripExecutor();
        Assert.True(executor.Start(new NavTrip([leg]), maxRetriesPerLeg: 2));

        Assert.True(executor.OnLegFailed());
        Assert.Equal(NavTripStatus.WalkingLeg, executor.Status);
        Assert.Equal(1, executor.LegRetries);

        Assert.True(executor.OnLegFailed());
        Assert.Equal(NavTripStatus.WalkingLeg, executor.Status);
        Assert.Equal(2, executor.LegRetries);

        Assert.False(executor.OnLegFailed());
        Assert.Equal(NavTripStatus.Failed, executor.Status);

        executor.Reset();
        Assert.Equal(NavTripStatus.Idle, executor.Status);
        Assert.Equal(-1, executor.CurrentLegIndex);

        Assert.True(executor.Start(new NavTrip([leg])));
        executor.Abort();
        Assert.Equal(NavTripStatus.Failed, executor.Status);
        Assert.False(executor.Start(null));
        Assert.Equal(NavTripStatus.Failed, executor.Status);
    }

    [Fact]
    public void ExecutorHandlesEmptyTripAsImmediatelyCompleted()
    {
        var executor = new NavTripExecutor();
        Assert.True(executor.Start(new NavTrip(Array.Empty<NavTripLeg>())));
        Assert.Equal(NavTripStatus.Completed, executor.Status);
        Assert.Equal(0, executor.TotalLegs);
        Assert.Equal(0, executor.CompletedLegs);
    }

    [Fact]
    public void FindPreservesExactInteriorStackedFloorAndDegenerateBehavior()
    {
        var stacked = new[]
        {
            0f, 0f, 0f, 10f, 0f, 0f, 0f, 0f, 10f,
            0f, 3f, 0f, 10f, 3f, 0f, 0f, 3f, 10f,
        };
        var mesh = MakeMesh("00000300:Fallout4.esm", stacked, [0, 1, 2, 3, 4, 5]);
        Assert.Equal(0, NavTriangleLocator.Find(mesh, 2f, 0.5f, 2f));
        Assert.Equal(1, NavTriangleLocator.Find(mesh, 2f, 2.8f, 2f));
        Assert.Equal(-1, NavTriangleLocator.Find(mesh, 9f, 0f, 9f));
        Assert.Equal(-1, NavTriangleLocator.Find(mesh, 2f, 3f + NavTriangleLocator.MaxVerticalMetres + 1f, 2f));

        var degenerate = MakeMesh("00000301:Fallout4.esm",
            [0f, 0f, 0f, 10f, 0f, 0f, 0f, 0f, 10f],
            [0, 0, 0, 0, 1, 7, 1, 2, 0]);
        Assert.Equal(2, NavTriangleLocator.Find(degenerate, 2f, 0f, 2f));
    }

    [Fact]
    public void DoorKeyPolicyChecksLockDataRequiredKeyAndInventoryMembership()
    {
        var keys = new HashSet<int> { 42, 99 };
        Assert.True(NavDoorKeyPolicy.ActorHasRequiredKey<int>(true, 42, keys));
        Assert.False(NavDoorKeyPolicy.ActorHasRequiredKey<int>(true, 7, keys));
        Assert.False(NavDoorKeyPolicy.ActorHasRequiredKey<int>(false, 42, keys));
        Assert.False(NavDoorKeyPolicy.ActorHasRequiredKey<int>(true, null, keys));
        Assert.False(NavDoorKeyPolicy.ActorHasRequiredKey<int>(true, 42, null));
    }

    [Fact]
    public void ExecutorRejectsEmptyDoorKeyAndPreservesIdleOnAbort()
    {
        var executor = new NavTripExecutor();
        executor.Abort();
        Assert.Equal(NavTripStatus.Idle, executor.Status);

        var leg = new NavTripLeg(
            new NavSpot("NM_Ext", 0),
            new NavSpot("NM_Ext", 4),
            [new NavSpot("NM_Ext", 0), new NavSpot("NM_Ext", 4)],
            5f,
            "00012345:Fallout4.esm",
            true);
        Assert.True(executor.Start(new NavTrip([leg])));
        Assert.Equal(NavTripStatus.WaitingForDoor, executor.OnLegReached());
        Assert.False(executor.OnDoorCrossed(string.Empty));
        Assert.False(executor.OnDoorCrossed("   "));
        Assert.Equal(NavTripStatus.WaitingForDoor, executor.Status);
    }
}
