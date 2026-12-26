using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Navigation;

internal sealed class NavGlobalMapBuilder
{
    private readonly Dictionary<string, NavGlobalNavmeshInfo> _infos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavGlobalCellInfo> _cells = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _adjacency = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _preferred = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _doorsByDoor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, NavGlobalBounds?> _islandBounds = new();

    public NavGlobalMapBuilder(NavGlobalMapData? data)
    {
        var merged = MergeNavmeshes(data);
        foreach (var entry in merged.Values) _infos[entry.Key] = entry.Snapshot();
        var cells = MergeCells(data, merged);
        foreach (var entry in cells.Values) _cells[entry.Key] = entry.Snapshot();
        BuildAdjacency(data, merged);
        var islands = AssignIslands(merged, _islandBounds);
        Trips = MakeTripGraph(data, merged);
        Islands = islands;
        Navmeshes = _infos.Values.OrderBy(static i => i.Navmesh, StringComparer.OrdinalIgnoreCase).ToArray();
        CellList = _cells.Values.OrderBy(static c => c.Cell, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyDictionary<string, NavGlobalNavmeshInfo> Infos => _infos;

    public IReadOnlyDictionary<string, NavGlobalCellInfo> CellsByKey => _cells;

    public IReadOnlyDictionary<string, HashSet<string>> Adjacency => _adjacency;

    public IReadOnlyDictionary<string, HashSet<string>> Preferred => _preferred;

    public IReadOnlyDictionary<string, List<string>> DoorsByDoor => _doorsByDoor;

    public IReadOnlyDictionary<int, NavGlobalBounds?> IslandBounds => _islandBounds;

    public IReadOnlyDictionary<string, int> Islands { get; }

    public NavTripGraph Trips { get; }

    public NavGlobalNavmeshInfo[] Navmeshes { get; }

    public NavGlobalCellInfo[] CellList { get; }

    public bool ContainsNavmesh(string key) => _infos.ContainsKey(key);

    private static Dictionary<string, MutableNavGlobalNavmesh> MergeNavmeshes(NavGlobalMapData? data)
    {
        var map = new Dictionary<string, MutableNavGlobalNavmesh>(StringComparer.OrdinalIgnoreCase);
        if (data?.Navmeshes is null) return map;
        foreach (var info in data.Navmeshes) MergeNavmesh(map, info);
        return map;
    }

    private static void MergeNavmesh(Dictionary<string, MutableNavGlobalNavmesh> map, NavGlobalNavmeshInfo? info)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.Navmesh)) return;
        var key = info.Navmesh.Trim();
        if (!map.TryGetValue(key, out var entry)) map[key] = entry = new MutableNavGlobalNavmesh(key);
        entry.Cell ??= NavGlobalMapKeys.KeyOf(info.Cell);
        entry.Worldspace ??= NavGlobalMapKeys.KeyOf(info.Worldspace);
        if (!entry.HasLocation && NavGlobalMapKeys.Finite(info.X, info.Y, info.Z))
        {
            entry.X = info.X;
            entry.Y = info.Y;
            entry.Z = info.Z;
            entry.HasLocation = true;
        }
        NavGlobalMapKeys.AddKeys(entry.Edges, key, info.Edges);
        NavGlobalMapKeys.AddKeys(entry.Preferred, key, info.PreferredEdges);
        NavGlobalMapKeys.AddKeys(entry.Doors, key, info.Doors);
    }

    private static Dictionary<string, MutableNavGlobalCell> MergeCells(
        NavGlobalMapData? data,
        Dictionary<string, MutableNavGlobalNavmesh> navmeshes)
    {
        var map = new Dictionary<string, MutableNavGlobalCell>(StringComparer.OrdinalIgnoreCase);
        if (data?.Cells is not null)
            foreach (var cell in data.Cells)
                MergeDeclaredCell(map, cell);
        foreach (var entry in navmeshes.Values)
            DeriveCell(map, entry);
        return map;
    }

    private static void MergeDeclaredCell(Dictionary<string, MutableNavGlobalCell> map, NavGlobalCellInfo? cell)
    {
        if (cell is null || string.IsNullOrWhiteSpace(cell.Cell)) return;
        var key = cell.Cell.Trim();
        if (!map.TryGetValue(key, out var entry)) map[key] = entry = new MutableNavGlobalCell(key);
        entry.Worldspace ??= NavGlobalMapKeys.KeyOf(cell.Worldspace);
        entry.GridX ??= cell.GridX;
        entry.GridY ??= cell.GridY;
        NavGlobalMapKeys.AddKeys(entry.Navmeshes, key, cell.Navmeshes);
        if (cell.Doors is not null)
            foreach (var door in cell.Doors)
                if (NavGlobalMapKeys.KeyOf(door) is { } cleaned) entry.Doors.Add(cleaned);
    }

    private static void DeriveCell(Dictionary<string, MutableNavGlobalCell> map, MutableNavGlobalNavmesh entry)
    {
        if (entry.Cell is null) return;
        if (!map.TryGetValue(entry.Cell, out var cell)) map[entry.Cell] = cell = new MutableNavGlobalCell(entry.Cell);
        cell.Worldspace ??= entry.Worldspace;
        cell.Navmeshes.Add(entry.Key);
        cell.Doors.UnionWith(entry.Doors);
    }

    private void BuildAdjacency(NavGlobalMapData? data, Dictionary<string, MutableNavGlobalNavmesh> merged)
    {
        foreach (var key in merged.Keys)
        {
            _adjacency[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _preferred[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        foreach (var entry in merged.Values)
        {
            AddEdges(entry.Key, entry.Edges, preferred: false);
            AddEdges(entry.Key, entry.Preferred, preferred: true);
            foreach (var door in entry.Doors) AddDoorMesh(door, entry.Key);
        }
        AddPaths(data);
    }

    private void AddEdges(string from, IEnumerable<string> targets, bool preferred)
    {
        foreach (var to in targets)
        {
            if (!ContainsNavmesh(to)) continue;
            _adjacency[from].Add(to);
            _adjacency[to].Add(from);
            if (!preferred) continue;
            _preferred[from].Add(to);
            _preferred[to].Add(from);
        }
    }

    private void AddDoorMesh(string door, string navmesh)
    {
        if (!_doorsByDoor.TryGetValue(door, out var meshes)) _doorsByDoor[door] = meshes = [];
        if (!meshes.Contains(navmesh)) meshes.Add(navmesh);
    }

    private void AddPaths(NavGlobalMapData? data)
    {
        if (data?.PreferredPaths is null) return;
        foreach (var raw in data.PreferredPaths)
        {
            var path = NavGlobalMapKeys.CleanPath(raw);
            for (var i = 0; i + 1 < path.Length; i++)
            {
                if (!ContainsNavmesh(path[i]) || !ContainsNavmesh(path[i + 1])) continue;
                LinkPreferred(path[i], path[i + 1]);
            }
        }
    }

    private void LinkPreferred(string left, string right)
    {
        if (NavGlobalMapKeys.SameKey(left, right)) return;
        _adjacency[left].Add(right);
        _adjacency[right].Add(left);
        _preferred[left].Add(right);
        _preferred[right].Add(left);
    }

    private Dictionary<string, int> AssignIslands(
        Dictionary<string, MutableNavGlobalNavmesh> merged,
        Dictionary<int, NavGlobalBounds?> islandBounds)
    {
        var islands = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var keys = merged.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        var island = 0;
        foreach (var key in keys)
        {
            if (islands.ContainsKey(key)) continue;
            FloodIsland(key, island, merged, islands, islandBounds);
            island++;
        }
        return islands;
    }

    private void FloodIsland(
        string start,
        int island,
        Dictionary<string, MutableNavGlobalNavmesh> merged,
        Dictionary<string, int> islands,
        Dictionary<int, NavGlobalBounds?> islandBounds)
    {
        var queue = new Queue<string>();
        queue.Enqueue(start);
        islands[start] = island;
        var bounds = new NavGlobalBoundsAccumulator();
        while (queue.TryDequeue(out var at))
        {
            bounds.Include(merged[at]);
            foreach (var next in _adjacency[at])
                if (islands.TryAdd(next, island)) queue.Enqueue(next);
        }
        islandBounds[island] = bounds.Result;
    }

    private NavTripGraph MakeTripGraph(NavGlobalMapData? data, Dictionary<string, MutableNavGlobalNavmesh> merged)
    {
        var nodes = merged.Values.Select(entry => new NavTripNode(
            entry.Key,
            entry.X,
            entry.Y,
            entry.Z,
            _adjacency[entry.Key].OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray(),
            entry.Doors.OrderBy(static t => t, StringComparer.OrdinalIgnoreCase).ToArray())).ToArray();
        var hints = data?.PreferredPaths is null
            ? []
            : data.PreferredPaths.Select(NavGlobalMapKeys.CleanPath).Where(static p => p.Length > 1).ToArray();
        return new NavTripGraph(nodes, hints);
    }
}
