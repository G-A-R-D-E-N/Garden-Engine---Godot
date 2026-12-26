namespace OpenCw.Papyrus.Tests;

using System.Collections.Generic;
using OpenCommonwealth.Services.Interaction;
using Xunit;

public sealed class DoorTravelPlannerTests
{
    private static DoorTravelActions Record(List<string> events, bool travelSucceeds = true) =>
        new(() => events.Add("open"), () => events.Add("teleport"), () => { events.Add("travel"); return travelSucceeds; });

    [Fact]
    public void ARefusedLoadDoorDoesNotNotifyOpenOrTravel()
    {
        var events = new List<string>();
        var actions = Record(events);
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: false, targetInCell: false, () => { events.Add("probe"); return true; }, actions));
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false, () => false, actions));
        Assert.Empty(events);
    }

    [Fact]
    public void AnAcceptedLoadDoorNotifiesOpenOnceBeforeInCellTeleportOrCellTravel()
    {
        var inCell = new List<string>();
        Assert.True(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: true, () => { inCell.Add("probe"); return false; }, Record(inCell)));
        Assert.Equal(new[] { "open", "teleport" }, inCell);

        var crossCell = new List<string>();
        Assert.True(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false, () => { crossCell.Add("probe"); return true; }, Record(crossCell)));
        Assert.Equal(new[] { "probe", "open", "travel" }, crossCell);

        var failed = new List<string>();
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false, () => true, Record(failed, travelSucceeds: false)));
        Assert.Equal(new[] { "open", "travel" }, failed);
    }

    [Fact]
    public void ANonTeleportOutcomeNeverNotifiesOrTravels()
    {
        var events = new List<string>();
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: false, openStateChanged: true, hasLanding: true, targetInCell: true, hostAccepts: true, Record(events)));
        Assert.Empty(events);
    }

    [Theory]
    [InlineData(true, true, new[] { "open", "seamless" })]
    [InlineData(true, false, new[] { "open", "seamless", "teleport" })]
    [InlineData(false, true, new[] { "open", "seamless" })]
    [InlineData(false, false, new[] { "open", "seamless", "travel" })]
    public void TheSeamlessInterceptRunsOncePerActivationAndOnlyFallsBackWhenItDeclines(bool targetInCell, bool seamlessTakesIt, string[] expected)
    {
        var events = new List<string>();
        int intercepts = 0;
        var actions = Record(events) with { Seamless = () => { intercepts++; events.Add("seamless"); return seamlessTakesIt; } };
        Assert.True(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell, () => true, actions));
        Assert.Equal(1, intercepts);
        Assert.Equal(expected, events);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "", false)]
    [InlineData(null, "001E5D:Fallout4.esm", true)]
    [InlineData(null, "000F94:Fallout4.esm", true)]
    [InlineData("", null, false)]
    [InlineData("", "", false)]
    [InlineData("", "001E5D:Fallout4.esm", true)]
    [InlineData("", "000F94:Fallout4.esm", true)]
    [InlineData("001E5D:Fallout4.esm", null, false)]
    [InlineData("001E5D:Fallout4.esm", "", false)]
    [InlineData("001E5D:Fallout4.esm", "001e5d:FALLOUT4.ESM", false)]
    [InlineData("001E5D:Fallout4.esm", "000F94:Fallout4.esm", true)]
    public void TheSeamlessInterceptIsAskedOnlyWhenTheDestinationIsKnownAndNotTheDoorsOwnCell(string? doorCell, string? destinationCell, bool asked)
    {
        var events = new List<string>();
        var actions = Record(events) with { Seamless = DoorTravelPlanner.SeamlessFor(doorCell, destinationCell, () => { events.Add("seamless"); return true; }) };
        Assert.True(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: true, () => true, actions));
        Assert.Equal(asked ? new[] { "open", "seamless" } : new[] { "open", "teleport" }, events);
    }

    [Fact]
    public void ARefusedActivationNeverAsksTheSeamlessIntercept()
    {
        int intercepts = 0;
        var actions = Record(new List<string>()) with { Seamless = () => { intercepts++; return true; } };
        Assert.False(DoorTravelPlanner.RunTravel(isTeleport: true, openStateChanged: true, hasLanding: true, targetInCell: false, () => false, actions));
        Assert.Equal(0, intercepts);
    }
}
