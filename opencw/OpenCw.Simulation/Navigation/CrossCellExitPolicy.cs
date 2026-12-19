using System;

namespace OpenCommonwealth.Services.Navigation;

public static class CrossCellExitPolicy
{
    public static bool AllowsCrossCell(NavGlobalMap? map, string? fromNavmesh, string? toNavmesh)
    {
        if (NavGlobalMapKeys.KeyOf(fromNavmesh) is null || NavGlobalMapKeys.KeyOf(toNavmesh) is null) return false;
        if (NavGlobalMapKeys.SameKey(fromNavmesh, toNavmesh)) return true;
        if (map is not { IsComplete: true } complete) return true;
        if (!complete.IsCrossCell(fromNavmesh, toNavmesh)) return true;
        return complete.SameIsland(fromNavmesh, toNavmesh) || complete.HasPortalBetween(fromNavmesh, toNavmesh);
    }

    public static bool IsCrossCellExit(NavGlobalMap? map, string? fromNavmesh, string? toNavmesh)
    {
        if (map is not { IsComplete: true } complete) return false;
        if (!complete.IsCrossCell(fromNavmesh, toNavmesh)) return false;
        return !complete.SameIsland(fromNavmesh, toNavmesh) && !complete.HasPortalBetween(fromNavmesh, toNavmesh);
    }

    public static bool IsReachableWithinIsland(NavGlobalMap? map, string? fromNavmesh, string? toNavmesh) =>
        map is { IsComplete: true } complete && complete.Reachable(fromNavmesh, toNavmesh);

    public static bool TripStaysWithinIsland(NavGlobalMap? map, NavTrip? trip, string? fromNavmesh, string? toNavmesh)
    {
        if (map is not { IsComplete: true } complete || trip is null || trip.Legs.Count == 0) return false;
        var usesDoor = false;
        NavTripLeg? previous = null;
        foreach (var leg in trip.Legs)
        {
            if (previous is not null && previous.ExitDoor is null && !complete.SameIsland(previous.To.Navmesh, leg.From.Navmesh))
                return false;
            if (leg.ExitDoor is not null) usesDoor = true;
            if (!LegStaysWithinIsland(complete, leg)) return false;
            previous = leg;
        }
        return usesDoor || string.IsNullOrWhiteSpace(fromNavmesh) || complete.Reachable(fromNavmesh, toNavmesh);
    }

    private static bool LegStaysWithinIsland(NavGlobalMap map, NavTripLeg leg)
    {
        if (leg.ExitDoor is { } door)
        {
            var sameIslandDoor = map.SameIsland(leg.From.Navmesh, leg.To.Navmesh)
                && HasDoorOn(map, leg.To.Navmesh, door);
            if (!sameIslandDoor && !map.HasCrossCellPortal(leg.From.Navmesh, leg.To.Navmesh, door)) return false;
        }
        else if (!map.SameIsland(leg.From.Navmesh, leg.To.Navmesh)) return false;
        return PathStaysWithinIsland(map, leg);
    }

    private static bool HasDoorOn(NavGlobalMap map, string navmesh, string door)
    {
        foreach (var mesh in map.NavmeshesOfDoor(door))
            if (NavGlobalMapKeys.SameKey(mesh, navmesh)) return true;
        return false;
    }

    private static bool PathStaysWithinIsland(NavGlobalMap map, NavTripLeg leg)
    {
        for (var i = 0; i < leg.Path.Count; i++)
        {
            if (leg.ExitDoor is not null && i == leg.Path.Count - 1) continue;
            var spot = leg.Path[i];
            if (!map.SameIsland(leg.From.Navmesh, spot.Navmesh)) return false;
        }
        return true;
    }
}
