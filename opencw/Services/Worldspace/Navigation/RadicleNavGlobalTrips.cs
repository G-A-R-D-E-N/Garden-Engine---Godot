using System;
using System.Collections.Generic;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Navigation;

public sealed record NavTeleportPlacement(float[] Position, float[] Rotation);

public sealed record NavGlobalTripRequest(string? FromCellKey, string? ToCellKey, float[] FromPosition, float[] ToPosition, string? ActorKey);

public static class RadicleNavGlobalTrips
{
    public static string? CellKeyOfReferenceFor(RecordSource records, string referenceKey) =>
        TryParseKey(referenceKey, out var reference) ? records.CellOfReference(reference)?.ToString() : null;

    public static bool IsValidKey(string? text) => TryParseKey(text, out _);

    public static bool TryParseKey(string? text, out RadicleKey key)
    {
        key = default;
        return !string.IsNullOrWhiteSpace(text) && GameLoader.TryParseKey(text.Trim(), out key);
    }

    public static NavGlobalMap? FindGlobalMapFor(RecordSource records) => NavGlobalMapService.Instance.FindGlobalMap(records);

    public static NavGlobalMap? CachedGlobalMapFor(RecordSource records) =>
        NavGlobalMapService.Instance.TryGetCached(records, out var map) ? map : null;

    public static bool SameIslandFor(RecordSource records, string fromNavmesh, string toNavmesh) =>
        NavGlobalMapService.Instance.SameIsland(records, fromNavmesh, toNavmesh);

    public static bool IsCrossCellFor(RecordSource records, string fromNavmesh, string toNavmesh) =>
        NavGlobalMapService.Instance.IsCrossCell(records, fromNavmesh, toNavmesh);

    public static IReadOnlyList<NavGlobalConnection> CrossCellPortalsFor(RecordSource records, string? cell) =>
        NavGlobalMapService.Instance.CrossCellPortals(records, cell);

    public static bool ShouldSkipCrossCellWalkCheck(string? fromCellKey, string? toCellKey) =>
        !string.IsNullOrWhiteSpace(fromCellKey)
        && !string.IsNullOrWhiteSpace(toCellKey)
        && string.Equals(fromCellKey.Trim(), toCellKey.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string? ResolveGoalCellKey(string? fromCellKey, string? toCellKey) =>
        string.IsNullOrWhiteSpace(toCellKey) ? fromCellKey : toCellKey;

    public static bool AllowsWalkFor(RecordSource records, NavGlobalTripRequest request)
    {
        if (request.FromPosition.Length < 3 || request.ToPosition.Length < 3) return true;
        if (ShouldSkipCrossCellWalkCheck(request.FromCellKey, request.ToCellKey)) return true;
        if (!TryParseKey(request.FromCellKey, out var fromCell)) return true;
        if (!TryParseKey(ResolveGoalCellKey(request.FromCellKey, request.ToCellKey), out var toCell)) return true;
        var map = NavGlobalMapService.Instance.FindGlobalMap(records);
        if (map is not { IsComplete: true }) return true;
        var start = records.LocateNav(fromCell, request.FromPosition[0], request.FromPosition[1], request.FromPosition[2]);
        var goal = records.LocateNav(toCell, request.ToPosition[0], request.ToPosition[1], request.ToPosition[2]);
        if (start is not { } s || goal is not { } g) return true;
        if (map.SameIsland(s.Navmesh, g.Navmesh)) return true;
        if (!map.IsCrossCell(s.Navmesh, g.Navmesh)) return true;
        if (map.HasPortalBetween(s.Navmesh, g.Navmesh)) return true;
        return CrossCellExitPolicy.AllowsCrossCell(map, s.Navmesh, g.Navmesh);
    }

    public static NavTrip? PlanTripFor(RecordSource records, NavGlobalTripRequest request)
    {
        if (request.FromPosition.Length < 3 || request.ToPosition.Length < 3) return null;
        if (!TryParseKey(request.FromCellKey, out var fromCell) || !TryParseKey(request.ToCellKey, out var toCell)) return null;
        var start = records.LocateNav(fromCell, request.FromPosition[0], request.FromPosition[1], request.FromPosition[2]);
        var goal = records.LocateNav(toCell, request.ToPosition[0], request.ToPosition[1], request.ToPosition[2]);
        if (start is not { } s || goal is not { } g) return null;
        var map = NavGlobalMapService.Instance.FindGlobalMap(records);
        RadicleKey? actorKey = TryParseKey(request.ActorKey, out var parsed) ? parsed : null;
        var trip = records.PlanNavTrip(s, g, actorKey);
        if (trip is not null && map is { IsComplete: true } && !CrossCellExitPolicy.TripStaysWithinIsland(map, trip, s.Navmesh, g.Navmesh)) return null;
        return trip;
    }

    public static float[]? DoorCentroidFor(RecordSource records, string? navmesh, int triangle)
    {
        if (!TryParseKey(navmesh, out var navmeshKey)) return null;
        var mesh = ReadNavmeshData(records, navmeshKey, navmesh ?? string.Empty);
        if (mesh is null) return null;
        return NavTriangleCentroid.TryGet(mesh, triangle, out var x, out var y, out var z) ? [x, y, z] : null;
    }

    public static NavTeleportPlacement? TeleportPlacementFor(RecordSource records, string? destinationDoorKey) =>
        ReadTeleportPlacement(records, destinationDoorKey);

    private static NavmeshData? ReadNavmeshData(RecordSource records, RadicleKey navmeshKey, string navmesh)
    {
        try
        {
            if (records.Winner(navmeshKey) is not { } record || records.NavmeshWalk(record, NavWalkImport.LinkReach) is not { } view) return null;
            return NavWalkImport.ToData(RadicleNavWalk.Plain(navmeshKey.ToString(), view));
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] door centroid for {navmesh} not read: {ex.Message}");
            return null;
        }
    }

    private static NavTeleportPlacement? ReadTeleportPlacement(RecordSource records, string? destinationDoorKey)
    {
        if (!TryParseKey(destinationDoorKey, out var door)) return null;
        try
        {
            if (records.Winner(door) is not { } placed || records.PlacedReference(placed).Teleport is not { } tel) return null;
            return new NavTeleportPlacement([tel.Position.X, tel.Position.Y, tel.Position.Z], [tel.Rotation.X, tel.Rotation.Y, tel.Rotation.Z]);
        }
        catch (RadicleException ex)
        {
            Godot.GD.PushWarning($"[Nav] teleport landing for {destinationDoorKey} not read: {ex.Message}");
            return null;
        }
    }
}
