using System;
using System.Collections.Generic;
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
        if (colon <= 0) return key;
        if (colon == 8 && IsUpperHex8(key)) return key;
        return uint.TryParse(key.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            ? $"{id:X8}{key[colon..]}"
            : key;
    }

    private static bool IsUpperHex8(string key)
    {
        for (int i = 0; i < 8; i++)
        {
            char c = key[i];
            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F')))
                return false;
        }
        return true;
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

    public static PlacementLocation? DoorToward(string? currentInteriorCellKey, string? currentWorldspaceKey, string targetCellKey,
                                                Func<string, IReadOnlyList<PlacementLocation>> doorsLedToFrom)
    {
        const int maxCells = 8;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { NormalizeKey(targetCellKey) };
        var cells = new Queue<string>();
        cells.Enqueue(targetCellKey);
        while (cells.Count > 0)
            foreach (var door in doorsLedToFrom(cells.Dequeue()))
            {
                if (SharesPlayerSpace(currentInteriorCellKey, currentWorldspaceKey, door)) return door;
                if (door is { IsInterior: true, CellKey: { } cell } && seen.Count < maxCells && seen.Add(NormalizeKey(cell)))
                    cells.Enqueue(cell);
            }
        return null;
    }

    public static string? NodeCell(string? ancestorCell, bool? ancestorIsInterior, string? playerInteriorCell, string? gridCell)
    {
        if (ancestorCell is not null && ancestorIsInterior == true) return ancestorCell;
        if (ancestorCell is null && playerInteriorCell is not null) return playerInteriorCell;
        return gridCell ?? ancestorCell;
    }

    public static bool SharesSpace(string? currentCellKey, bool? currentIsInterior, string? cellKey, bool? cellIsInterior, bool arrivalPending = false) =>
        !arrivalPending && PlanMove(currentIsInterior == true ? currentCellKey : null, cellKey, cellIsInterior, hostCanTravel: false).Kind == MoveRouteKind.SameCellTeleport;

    public static bool MoveToNodeAllowed(bool moverIsPlayer, bool targetArrivalPending, bool targetInPlayerSpace) =>
        !targetArrivalPending && (!moverIsPlayer || targetInPlayerSpace);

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

public static class DeferredSceneSavePolicy
{
    public const int MaxUnsaved = 16;

    public static bool ShouldSaveOne(int unsaved, bool paused) => unsaved > 0 && (paused || unsaved > MaxUnsaved);

    public static bool SaveOne(string path, Func<string, bool> isCurrent, Func<string, bool> save, Action<string> dropFailed)
    {
        if (!isCurrent(path)) return false;
        if (save(path)) return true;
        dropFailed(path);
        return false;
    }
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
