using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Navigation;

public sealed class NavGlobalMap
{
    private readonly NavGlobalMapBuilder _built;

    public NavGlobalMap(NavGlobalMapData? data)
    {
        Skipped = data?.Skipped is { } skipped
            ? skipped.Where(static s => !string.IsNullOrWhiteSpace(s)).ToArray()
            : [];
        _built = new NavGlobalMapBuilder(data);
    }

    public IReadOnlyList<string> Skipped { get; }

    public bool IsComplete => Skipped.Count == 0;

    public IReadOnlyList<NavGlobalNavmeshInfo> Navmeshes => _built.Navmeshes;

    public IReadOnlyList<NavGlobalCellInfo> Cells => _built.CellList;

    public static NavGlobalMap Build(NavGlobalMapData? data) => new(data);

    public NavGlobalNavmeshInfo? InfoOf(string? navmesh)
    {
        var key = NavGlobalMapKeys.KeyOf(navmesh);
        return key is not null && _built.Infos.TryGetValue(key, out var info) ? info : null;
    }

    public string? CellOf(string? navmesh) => InfoOf(navmesh)?.Cell;

    public IReadOnlyList<string> NavmeshesOfCell(string? cell)
    {
        var key = NavGlobalMapKeys.KeyOf(cell);
        return key is not null && _built.CellsByKey.TryGetValue(key, out var info) ? info.Navmeshes : [];
    }

    public IReadOnlyList<string> DoorsOf(string? navmesh) => InfoOf(navmesh)?.Doors ?? [];

    public IReadOnlyList<string> NavmeshesOfDoor(string? door)
    {
        var key = NavGlobalMapKeys.KeyOf(door);
        return key is not null && _built.DoorsByDoor.TryGetValue(key, out var meshes) ? meshes : [];
    }

    public IReadOnlyList<NavGlobalConnection> ConnectionsOf(string? navmesh)
    {
        var key = NavGlobalMapKeys.KeyOf(navmesh);
        if (key is null || !_built.Adjacency.TryGetValue(key, out var targets)) return [];
        return targets
            .OrderBy(static t => t, StringComparer.OrdinalIgnoreCase)
            .Select(to => new NavGlobalConnection(key, to, null, HasPreferred(key, to)))
            .ToArray();
    }

    public IReadOnlyList<NavGlobalConnection> CrossCellPortals(string? cell = null)
    {
        var key = NavGlobalMapKeys.KeyOf(cell);
        var result = new List<NavGlobalConnection>();
        foreach (var (door, meshes) in _built.DoorsByDoor)
            for (var i = 0; i < meshes.Count; i++)
                for (var j = i + 1; j < meshes.Count; j++)
                    AddPortalIfCrossCell(result, door, meshes[i], meshes[j], key);
        return result;
    }

    public int IslandOf(string? navmesh)
    {
        var key = NavGlobalMapKeys.KeyOf(navmesh);
        return key is not null && _built.Islands.TryGetValue(key, out var island) ? island : -1;
    }

    public bool SameIsland(string? fromNavmesh, string? toNavmesh)
    {
        var from = IslandOf(fromNavmesh);
        return from >= 0 && from == IslandOf(toNavmesh);
    }

    public NavGlobalBounds? IslandBounds(int island) =>
        _built.IslandBounds.TryGetValue(island, out var bounds) ? bounds : null;

    public NavGlobalBounds? IslandBoundsOf(string? navmesh)
    {
        var island = IslandOf(navmesh);
        return island >= 0 ? IslandBounds(island) : null;
    }

    public bool IsCrossCell(string? fromNavmesh, string? toNavmesh)
    {
        var from = CellOf(fromNavmesh);
        var to = CellOf(toNavmesh);
        return from is not null && to is not null && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
    }

    public string? CellAtGrid(string? worldspace, int gridX, int gridY)
    {
        var key = NavGlobalMapKeys.KeyOf(worldspace);
        if (key is null) return null;
        foreach (var cell in _built.CellList)
            if (cell.GridX == gridX && cell.GridY == gridY
                && string.Equals(cell.Worldspace, key, StringComparison.OrdinalIgnoreCase))
                return cell.Cell;
        return null;
    }

    public IReadOnlyList<string> NeighbourCells(string? worldspace, int gridX, int gridY)
    {
        var result = new List<string>();
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            if (CellAtGrid(worldspace, gridX + dx, gridY + dy) is { } cell && !result.Contains(cell))
                result.Add(cell);
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public IReadOnlyList<NavTripHop>? Route(string? start, string? goal, Func<string, string?>? doorDestination = null)
    {
        var from = NavGlobalMapKeys.KeyOf(start);
        var to = NavGlobalMapKeys.KeyOf(goal);
        if (from is null || to is null || !_built.ContainsNavmesh(from) || !_built.ContainsNavmesh(to)) return null;
        return _built.Trips.Route(from, to, doorDestination ?? (static _ => null));
    }

    public bool Reachable(string? start, string? goal, Func<string, string?>? doorDestination = null) =>
        Route(start, goal, doorDestination) is not null;

    public bool HasPortalBetween(string? fromNavmesh, string? toNavmesh)
    {
        var from = NavGlobalMapKeys.KeyOf(fromNavmesh);
        var to = NavGlobalMapKeys.KeyOf(toNavmesh);
        if (from is null || to is null) return false;
        foreach (var portal in CrossCellPortals())
            if (PortalMatches(portal, from, to)) return true;
        return false;
    }

    public bool HasCrossCellPortal(string? fromNavmesh, string? toNavmesh, string? door)
    {
        var doorKey = NavGlobalMapKeys.KeyOf(door);
        if (doorKey is null) return false;
        foreach (var portal in CrossCellPortals())
            if (string.Equals(portal.Door, doorKey, StringComparison.OrdinalIgnoreCase) && PortalMatches(portal, fromNavmesh, toNavmesh)) return true;
        return false;
    }

    private static bool PortalMatches(NavGlobalConnection portal, string? fromNavmesh, string? toNavmesh) =>
        (string.Equals(portal.From, NavGlobalMapKeys.KeyOf(fromNavmesh), StringComparison.OrdinalIgnoreCase)
            && string.Equals(portal.To, NavGlobalMapKeys.KeyOf(toNavmesh), StringComparison.OrdinalIgnoreCase))
        || (string.Equals(portal.From, NavGlobalMapKeys.KeyOf(toNavmesh), StringComparison.OrdinalIgnoreCase)
            && string.Equals(portal.To, NavGlobalMapKeys.KeyOf(fromNavmesh), StringComparison.OrdinalIgnoreCase));

    private void AddPortalIfCrossCell(List<NavGlobalConnection> result, string door, string from, string to, string? cell)
    {
        if (!IsCrossCell(from, to)) return;
        if (cell is not null && !string.Equals(CellOf(from), cell, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(CellOf(to), cell, StringComparison.OrdinalIgnoreCase)) return;
        result.Add(new NavGlobalConnection(from, to, door, HasPreferred(from, to)));
    }

    private bool HasPreferred(string from, string to) =>
        _built.Preferred.TryGetValue(from, out var set) && set.Contains(to);
}
