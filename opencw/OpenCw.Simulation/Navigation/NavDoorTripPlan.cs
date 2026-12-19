using System;

namespace OpenCommonwealth.Services.Navigation;

public enum NavDoorTripStep
{
    WalkToDoor,
    OpenDoor,
    CrossDoor,
    WalkToGoal,
    Complete,
    Blocked,
}

public readonly record struct NavDoorTripFacts(bool AtDoor, bool DoorOpen, DoorVerdict Verdict);

public static class NavDoorTripPlan
{
    public static bool HasExitDoor(NavTripLeg? leg) => !string.IsNullOrWhiteSpace(leg?.ExitDoor);

    public static NavDoorTripStep Decide(NavTripLeg? leg, NavDoorTripFacts facts)
    {
        if (leg is null) return NavDoorTripStep.Complete;
        if (!HasExitDoor(leg)) return NavDoorTripStep.WalkToGoal;
        if (facts.Verdict == DoorVerdict.Blocked && !facts.DoorOpen) return NavDoorTripStep.Blocked;
        if (!facts.AtDoor) return NavDoorTripStep.WalkToDoor;
        return facts.DoorOpen ? NavDoorTripStep.CrossDoor : NavDoorTripStep.OpenDoor;
    }

    public static NavDoorTripStep DecideAfterOpen(NavTripLeg? leg, bool opened)
    {
        if (leg is null) return NavDoorTripStep.Complete;
        if (!HasExitDoor(leg)) return NavDoorTripStep.WalkToGoal;
        return opened ? NavDoorTripStep.CrossDoor : NavDoorTripStep.Blocked;
    }

    public static bool IsCrossCell(NavTripLeg? leg, string? currentCellKey)
    {
        if (string.IsNullOrWhiteSpace(leg?.DestinationCell)) return false;
        return !string.Equals(leg.DestinationCell, currentCellKey, StringComparison.OrdinalIgnoreCase);
    }

    public static bool TeleportsOnCrossing(NavTripLeg? leg) => !string.IsNullOrWhiteSpace(leg?.DestinationDoor);
}
