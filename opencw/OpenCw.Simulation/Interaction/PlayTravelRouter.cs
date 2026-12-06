using System;
using System.Globalization;

namespace OpenCommonwealth.Services.Interaction;

public sealed record PlacementLocation(float X, float Y, float Z, float Heading, string? CellKey, bool? IsInterior, string? WorldspaceKey);

public enum MoveRouteKind { SameCellTeleport, TravelToCell, Refuse }

public readonly record struct MoveRoute(MoveRouteKind Kind, string? TargetCellKey = null);

public static class PlayTravelRouter
{
    public static string NormalizeKey(string key)
    {
        var colon = key.IndexOf(':');
        return colon > 0 && uint.TryParse(key.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            ? $"{id:X8}{key[colon..]}"
            : key;
    }

    public static bool KeysEqual(string? left, string? right) =>
        left is not null && right is not null
        && string.Equals(NormalizeKey(left), NormalizeKey(right), StringComparison.OrdinalIgnoreCase);

    public static MoveRoute PlanMove(string? currentInteriorCellKey, string? targetCellKey, bool? targetIsInterior, bool hostCanTravel)
    {
        if (string.IsNullOrWhiteSpace(targetCellKey) || targetIsInterior is null)
            return new MoveRoute(MoveRouteKind.SameCellTeleport);

        if (targetIsInterior.Value)
        {
            if (KeysEqual(currentInteriorCellKey, targetCellKey))
                return new MoveRoute(MoveRouteKind.SameCellTeleport);
            return hostCanTravel
                ? new MoveRoute(MoveRouteKind.TravelToCell, targetCellKey)
                : new MoveRoute(MoveRouteKind.Refuse, targetCellKey);
        }

        if (currentInteriorCellKey is not null)
        {
            return hostCanTravel
                ? new MoveRoute(MoveRouteKind.TravelToCell, targetCellKey)
                : new MoveRoute(MoveRouteKind.Refuse, targetCellKey);
        }

        return new MoveRoute(MoveRouteKind.SameCellTeleport);
    }
}
