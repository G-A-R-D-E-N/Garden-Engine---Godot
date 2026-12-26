using System;
using OpenCommonwealth;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavDoorTripPlanTests
{
    private static NavTripLeg Leg(string? exitDoor = "00012345:Fallout4.esm", string? destDoor = "00012346:Fallout4.esm", string? destCell = "00000100:Fallout4.esm") =>
        new(new NavSpot("NM_Ext", 0), new NavSpot("NM_Ext", 4), [new NavSpot("NM_Ext", 0)], 5f, exitDoor, exitDoor != null, destDoor, destCell);

    [Fact]
    public void DecideWalksToDoorWhenNotThereYet()
    {
        Assert.Equal(NavDoorTripStep.WalkToDoor, NavDoorTripPlan.Decide(Leg(), new NavDoorTripFacts(false, false, DoorVerdict.NeedsOpening)));
    }

    [Fact]
    public void DecideOpensThenCrossesWhenAtDoor()
    {
        Assert.Equal(NavDoorTripStep.OpenDoor, NavDoorTripPlan.Decide(Leg(), new NavDoorTripFacts(true, false, DoorVerdict.NeedsOpening)));
        Assert.Equal(NavDoorTripStep.CrossDoor, NavDoorTripPlan.Decide(Leg(), new NavDoorTripFacts(true, true, DoorVerdict.Passable)));
    }

    [Fact]
    public void DecideBlocksOnBlockedVerdictUnlessAlreadyOpen()
    {
        Assert.Equal(NavDoorTripStep.Blocked, NavDoorTripPlan.Decide(Leg(), new NavDoorTripFacts(true, false, DoorVerdict.Blocked)));
        Assert.Equal(NavDoorTripStep.CrossDoor, NavDoorTripPlan.Decide(Leg(), new NavDoorTripFacts(true, true, DoorVerdict.Blocked)));
    }

    [Fact]
    public void DecideWalksToGoalWithoutExitDoorAndCompletesWithoutLeg()
    {
        Assert.Equal(NavDoorTripStep.WalkToGoal, NavDoorTripPlan.Decide(Leg(null, null, null), new NavDoorTripFacts(false, false, DoorVerdict.Blocked)));
        Assert.Equal(NavDoorTripStep.Complete, NavDoorTripPlan.Decide(null, new NavDoorTripFacts(false, false, DoorVerdict.Blocked)));
    }

    [Fact]
    public void DecideAfterOpenCrossesOrBlocks()
    {
        Assert.Equal(NavDoorTripStep.CrossDoor, NavDoorTripPlan.DecideAfterOpen(Leg(), true));
        Assert.Equal(NavDoorTripStep.Blocked, NavDoorTripPlan.DecideAfterOpen(Leg(), false));
        Assert.Equal(NavDoorTripStep.WalkToGoal, NavDoorTripPlan.DecideAfterOpen(Leg(null, null, null), false));
        Assert.Equal(NavDoorTripStep.Complete, NavDoorTripPlan.DecideAfterOpen(null, false));
    }

    [Fact]
    public void CrossCellAndTeleportTests()
    {
        Assert.True(NavDoorTripPlan.TeleportsOnCrossing(Leg()));
        Assert.True(NavDoorTripPlan.IsCrossCell(Leg(), "00000200:Fallout4.esm"));
        Assert.False(NavDoorTripPlan.IsCrossCell(Leg(), "00000100:FALLOUT4.ESM"));
        Assert.False(NavDoorTripPlan.IsCrossCell(Leg(null, null, null), "00000200:Fallout4.esm"));
        Assert.False(NavDoorTripPlan.TeleportsOnCrossing(Leg(null, null, null)));
        Assert.False(NavDoorTripPlan.HasExitDoor(null));
    }
}
