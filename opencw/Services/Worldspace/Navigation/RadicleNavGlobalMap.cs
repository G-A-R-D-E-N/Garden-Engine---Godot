using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public interface INavGlobalMapService
{
    NavGlobalMap GlobalMap(RecordSource records);
    bool TryGetCached(RecordSource? records, out NavGlobalMap? map);
    NavGlobalMap? FindGlobalMap(RecordSource? records);
    NavGlobalNavmeshInfo? InfoOf(RecordSource records, string navmesh);
    IReadOnlyList<string> NavmeshesOfCell(RecordSource records, string cell);
    IReadOnlyList<string> NavmeshesOfDoor(RecordSource records, string door);
    IReadOnlyList<NavGlobalConnection> ConnectionsOf(RecordSource records, string navmesh);
    IReadOnlyList<NavGlobalConnection> CrossCellPortals(RecordSource records, string? cell = null);
    int IslandOf(RecordSource records, string navmesh);
    bool SameIsland(RecordSource records, string fromNavmesh, string toNavmesh);
    NavGlobalBounds? IslandBoundsOf(RecordSource records, string navmesh);
    bool IsCrossCell(RecordSource records, string fromNavmesh, string toNavmesh);
    string? CellAtGrid(RecordSource records, string worldspace, int gridX, int gridY);
    IReadOnlyList<string> NeighbourCells(RecordSource records, string worldspace, int gridX, int gridY);
    bool Reachable(RecordSource records, string fromNavmesh, string toNavmesh);
}

public sealed class NavGlobalMapService : INavGlobalMapService
{
    public static NavGlobalMapService Instance { get; } = new();

    private readonly object _gate = new();
    private readonly HashSet<string> _loggedFailures = new(StringComparer.Ordinal);

    public NavGlobalMap GlobalMap(RecordSource records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var cached = NavGlobalMapCache.Find(records);
        if (cached is not null) return cached;
        lock (_gate)
        {
            cached = NavGlobalMapCache.Find(records);
            if (cached is not null) return cached;
            return BuildAndCache(records);
        }
    }

    public bool TryGetCached(RecordSource? records, out NavGlobalMap? map)
    {
        map = NavGlobalMapCache.Find(records);
        return map is not null;
    }

    public void Invalidate(RecordSource? records)
    {
        if (records is null) return;
        lock (_gate)
        {
            NavGlobalMapCache.Remove(records);
            _loggedFailures.Clear();
        }
    }

    public void InvalidateAll()
    {
        lock (_gate)
        {
            NavGlobalMapCache.Clear();
            _loggedFailures.Clear();
        }
    }

    private NavGlobalMap BuildAndCache(RecordSource records)
    {
        try
        {
            var map = records.ReadNavGlobalMap();
            LogSkipped(map);
            var cached = NavGlobalMapCache.GetOrBuild(records, () => map);
            if (!ReferenceEquals(cached, map)) LogSkipped(cached);
            return cached;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or ArgumentException or Radicle.Interop.RadicleException)
        {
            var failure = $"{ex.GetType().Name}: {ex.Message}";
            LogSkippedOnce(failure);
            var failed = NavGlobalMap.Build(new NavGlobalMapData([], [], [], [failure]));
            return NavGlobalMapCache.GetOrBuild(records, () => failed);
        }
    }

    private void LogSkipped(NavGlobalMap map)
    {
        foreach (var skipped in map.Skipped) LogSkippedOnce(skipped);
    }

    private void LogSkippedOnce(string skipped)
    {
        lock (_gate)
        {
            if (!_loggedFailures.Add(skipped)) return;
        }
        Godot.GD.PushWarning($"[Nav] global nav map skipped: {skipped}");
    }

    public NavGlobalMap? FindGlobalMap(RecordSource? records) => records is null ? null : GlobalMap(records);

    public NavGlobalNavmeshInfo? InfoOf(RecordSource records, string navmesh) => GlobalMap(records).InfoOf(navmesh);

    public IReadOnlyList<string> NavmeshesOfCell(RecordSource records, string cell) => GlobalMap(records).NavmeshesOfCell(cell);

    public IReadOnlyList<string> NavmeshesOfDoor(RecordSource records, string door) => GlobalMap(records).NavmeshesOfDoor(door);

    public IReadOnlyList<NavGlobalConnection> ConnectionsOf(RecordSource records, string navmesh) =>
        GlobalMap(records).ConnectionsOf(navmesh);

    public IReadOnlyList<NavGlobalConnection> CrossCellPortals(RecordSource records, string? cell = null) =>
        GlobalMap(records).CrossCellPortals(cell);

    public int IslandOf(RecordSource records, string navmesh) => GlobalMap(records).IslandOf(navmesh);

    public bool SameIsland(RecordSource records, string fromNavmesh, string toNavmesh) =>
        GlobalMap(records).SameIsland(fromNavmesh, toNavmesh);

    public NavGlobalBounds? IslandBoundsOf(RecordSource records, string navmesh) => GlobalMap(records).IslandBoundsOf(navmesh);

    public bool IsCrossCell(RecordSource records, string fromNavmesh, string toNavmesh) =>
        GlobalMap(records).IsCrossCell(fromNavmesh, toNavmesh);

    public string? CellAtGrid(RecordSource records, string worldspace, int gridX, int gridY) =>
        GlobalMap(records).CellAtGrid(worldspace, gridX, gridY);

    public IReadOnlyList<string> NeighbourCells(RecordSource records, string worldspace, int gridX, int gridY) =>
        GlobalMap(records).NeighbourCells(worldspace, gridX, gridY);

    public bool Reachable(RecordSource records, string fromNavmesh, string toNavmesh) =>
        GlobalMap(records).Reachable(fromNavmesh, toNavmesh);
}
