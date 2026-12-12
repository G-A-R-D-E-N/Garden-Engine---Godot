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
}
