using System;

namespace OpenCommonwealth.Services.Interaction;

public readonly record struct DoorTravelPlan(bool NotifyOpen, bool TeleportInCell, bool RequestTravel, bool Refused);

public readonly record struct DoorTravelActions(Action NotifyOpen, Action TeleportInCell, Func<bool> RequestTravel);

public static class DoorTravelPlanner
{
    public static DoorTravelPlan PlanTravel(bool isTeleport, bool openStateChanged, bool hasLanding, bool targetInCell, bool hostAccepts)
    {
        if (!isTeleport || !hasLanding) return new(false, false, false, true);
        if (targetInCell) return new(openStateChanged, true, false, false);
        if (hostAccepts) return new(openStateChanged, false, true, false);
        return new(false, false, false, true);
    }

    public static bool RunTravel(
        bool isTeleport,
        bool openStateChanged,
        bool hasLanding,
        bool targetInCell,
        bool hostAccepts,
        DoorTravelActions actions) =>
        RunTravel(isTeleport, openStateChanged, hasLanding, targetInCell, () => hostAccepts, actions);

    public static bool RunTravel(
        bool isTeleport,
        bool openStateChanged,
        bool hasLanding,
        bool targetInCell,
        Func<bool> hostAccepts,
        DoorTravelActions actions)
    {
        var accepted = isTeleport && hasLanding && !targetInCell && hostAccepts();
        var plan = PlanTravel(isTeleport, openStateChanged, hasLanding, targetInCell, accepted);
        if (plan.Refused) return false;
        if (plan.NotifyOpen) actions.NotifyOpen();
        if (plan.TeleportInCell)
        {
            actions.TeleportInCell();
            return true;
        }
        return plan.RequestTravel && actions.RequestTravel();
    }
}
