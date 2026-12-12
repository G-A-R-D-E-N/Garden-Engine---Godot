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

    public static bool SpawnsUnloadedActor(string? currentInteriorCellKey, string? targetCellKey, bool? targetIsInterior) =>
        targetIsInterior == true && KeysEqual(currentInteriorCellKey, targetCellKey);

    public static bool SharesPlayerSpace(string? currentInteriorCellKey, string? currentWorldspaceKey, PlacementLocation target) =>
        target.IsInterior switch
        {
            true => KeysEqual(currentInteriorCellKey, target.CellKey),
            false => currentInteriorCellKey is null && KeysEqual(currentWorldspaceKey, target.WorldspaceKey),
            null => false,
        };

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

public static class CellRegistrationCachePolicy
{
    public static bool CanReuseRegistration(
        int recordedChildCount,
        int currentChildCount,
        int recordedEnableVersion,
        int currentEnableVersion,
        bool linksUnchanged) =>
        recordedChildCount == currentChildCount
        && recordedEnableVersion == currentEnableVersion
        && linksUnchanged;

    public static bool ShouldScanLegacyDirectory(string? cleanedDirectory, string currentDirectory) =>
        !string.IsNullOrEmpty(currentDirectory)
        && !string.Equals(cleanedDirectory, currentDirectory, StringComparison.OrdinalIgnoreCase);
}

public sealed class VerifiedScenePathCache
{
    private readonly System.Collections.Generic.HashSet<string> _verified = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _verified.Count;

    public bool Contains(string path) => !string.IsNullOrEmpty(path) && _verified.Contains(path);

    public void MarkVerified(string path)
    {
        if (!string.IsNullOrEmpty(path)) _verified.Add(path);
    }

    public void Invalidate(string path)
    {
        if (!string.IsNullOrEmpty(path)) _verified.Remove(path);
    }

    public void InvalidateByFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName) || _verified.Count == 0) return;
        _verified.RemoveWhere(p => string.Equals(System.IO.Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));
    }

    public void Clear() => _verified.Clear();
}
