using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct WorldCellCoord(int X, int Y);

public sealed record WorldExteriorCell(WorldCellCoord Grid, FormKey FormKey, string? EditorId);

public sealed record WorldspaceHeaderInfo
{
    public required FormKey FormKey { get; init; }
    public string? EditorId { get; init; }
    public string? Name { get; init; }
    public string? ParentWorldspace { get; init; }
    public string? ParentEditorId { get; init; }
    public string[]? ParentFlags { get; init; }
    public double[]? ParentOffset { get; init; }
    public bool NoLandscape { get; init; }
    public float DefaultLandHeight { get; init; } = RecordConstants.DefaultHeightFo4;
    public float DefaultWaterHeight { get; init; } = RecordConstants.DefaultHeightFo4;
    public (float X, float Y) BoundsMin { get; init; }
    public (float X, float Y) BoundsMax { get; init; }
    public double[]? LodObjectDistancesFo4 { get; init; }
    public double[]? LodTreeDistancesFo4 { get; init; }
    public double LodFadeWidthFo4 { get; init; }
    public double LodFadeFraction { get; init; } = Hlod.ObjectTreeLodPolicy.DefaultFadeFraction;
    public bool LodCullBeyondLast { get; init; } = true;
}

public sealed record WorldCellSelectionOptions
{
    public int? CellX { get; init; }
    public int? CellY { get; init; }
    public int? CenterX { get; init; }
    public int? CenterY { get; init; }
    public int Radius { get; init; } = -1;
    public int Limit { get; init; } = -1;
    public int ShardIndex { get; init; }
    public int ShardCount { get; init; } = 1;
}

public static class WorldspaceRecordSelector
{
    private const byte NoLandscapeFlag = 0x10;
    private const double CellSizeFo4 = TerrainLodConstants.CellSizeFo4;

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        SeamlessDoorDoorway.WorldspaceDirName(editorId, formKey);

    public static string WorldspaceDirName(WorldspaceHeaderInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return WorldspaceDirName(info.EditorId, info.FormKey.ToString());
    }

    public static string CellStem(WorldCellCoord grid) => $"cell_{grid.X}_{grid.Y}";

    public static string PersistentStem(WorldCellCoord bucket) => $"pers_{bucket.X}_{bucket.Y}";

    public static FormKey? ResolveWorldspace(IWorldspaceRecordDoorway doorway, string idOrEditorId)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        return doorway.ResolveWorldspace(idOrEditorId);
    }

    public static List<(FormKey FormKey, string? EditorId)> ListWorldspaces(IWorldspaceRecordDoorway doorway)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var list = doorway.ListWorldspaces();
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.EditorId ?? a.FormKey.ToString(), b.EditorId ?? b.FormKey.ToString()));
        return list;
    }

    public static WorldspaceHeaderInfo ReadWorldspaceInfo(IWorldspaceRecordDoorway doorway, FormKey worldspaceKey)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        if (doorway.ReadWorldspace(worldspaceKey) is not { } ws)
            return new WorldspaceHeaderInfo { FormKey = worldspaceKey };
        string? parentEditorId = ws.Parent is { } parentKey ? doorway.ReadWorldspace(parentKey)?.EditorId : null;
        string[]? parentFlags = ws.Parent is { } ? WorldspaceParentFlagNames.Names(ws.ParentFlags ?? 0) : null;
        return new WorldspaceHeaderInfo
        {
            FormKey = worldspaceKey,
            EditorId = ws.EditorId,
            Name = ws.Name,
            ParentWorldspace = ws.Parent?.ToString(),
            ParentEditorId = parentEditorId,
            ParentFlags = parentFlags,
            ParentOffset = ws.ParentOffset,
            NoLandscape = (ws.Flags & NoLandscapeFlag) != 0,
            DefaultLandHeight = ws.DefaultLandHeight ?? RecordConstants.DefaultHeightFo4,
            DefaultWaterHeight = ws.DefaultWaterHeight ?? RecordConstants.DefaultHeightFo4,
            BoundsMin = (ws.BoundsMin.X / (float)CellSizeFo4, ws.BoundsMin.Y / (float)CellSizeFo4),
            BoundsMax = (ws.BoundsMax.X / (float)CellSizeFo4, ws.BoundsMax.Y / (float)CellSizeFo4),
            LodObjectDistancesFo4 = ws.LodObjectDistancesFo4,
            LodTreeDistancesFo4 = ws.LodTreeDistancesFo4,
            LodFadeWidthFo4 = ws.LodFadeWidthFo4,
            LodFadeFraction = ws.LodFadeFraction,
        };
    }

    public static (List<WorldExteriorCell> Cells, FormKey? TopCell) ListExteriorCells(
        IWorldspaceRecordDoorway doorway,
        FormKey worldspaceKey,
        Action<string>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var topCell = EffectiveTopCellKey(doorway, worldspaceKey);
        var byGrid = new Dictionary<WorldCellCoord, WorldExteriorCell>();
        foreach (var row in doorway.ListWorldspaceCells(worldspaceKey))
        {
            if (row.Grid is not { } pt) continue;
            var grid = new WorldCellCoord(pt.X, pt.Y);
            if (byGrid.TryGetValue(grid, out var prev) && !prev.FormKey.Equals(row.FormKey))
                onProgress?.Invoke($"  grid ({grid.X},{grid.Y}) claimed by {prev.FormKey} and {row.FormKey}; last wins.");
            byGrid[grid] = new WorldExteriorCell(grid, row.FormKey, row.EditorId);
        }
        var cells = byGrid.Values
            .Where(c => !c.FormKey.Equals(topCell))
            .OrderBy(c => c.Grid.X)
            .ThenBy(c => c.Grid.Y)
            .ToList();
        return (cells, topCell);
    }

    public static FormKey? EffectiveTopCellKey(IWorldspaceRecordDoorway doorway, FormKey worldspaceKey)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var visited = new HashSet<FormKey>();
        var current = worldspaceKey;
        while (visited.Add(current))
        {
            if (doorway.ReadWorldspace(current) is not { } ws) break;
            bool inheritSky = ((ws.ParentFlags ?? 0) & (ushort)OpenCommonwealth.Services.Worldspace.WorldspaceParentFlags.UseSkyCell) != 0;
            if (ws.Parent is { } parent && inheritSky) { current = parent; continue; }
            break;
        }
        return doorway.TopCellKey(current);
    }

    public static List<WorldExteriorCell> SelectTargets(
        IReadOnlyList<WorldExteriorCell> allCells,
        WorldCellSelectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(allCells);
        ArgumentNullException.ThrowIfNull(options);
        IEnumerable<WorldExteriorCell> query = allCells;
        if (options.CellX is { } cellX && options.CellY is { } cellY)
            query = query.Where(c => c.Grid.X == cellX && c.Grid.Y == cellY);
        else if (options.CenterX is { } cx && options.CenterY is { } cy && options.Radius >= 0)
            query = query.Where(c => Math.Max(Math.Abs(c.Grid.X - cx), Math.Abs(c.Grid.Y - cy)) <= options.Radius);
        var ordered = query.OrderBy(c => c.Grid.X).ThenBy(c => c.Grid.Y).ToList();
        if (options.Limit >= 0 && ordered.Count > options.Limit)
            ordered = ordered.Take(options.Limit).ToList();
        return options.ShardCount > 1 ? SelectShard(ordered, options.ShardIndex, options.ShardCount) : ordered;
    }

    public static List<WorldExteriorCell> SelectShard(
        IReadOnlyList<WorldExteriorCell> items,
        int shardIndex,
        int shardCount)
    {
        if (shardCount <= 1) return items.ToList();
        int tileShift = TileShift(items.Count, shardCount);
        var tiles = items
            .GroupBy(c => new WorldCellCoord(c.Grid.X >> tileShift, c.Grid.Y >> tileShift))
            .OrderBy(g => MixTile(g.Key.X, g.Key.Y))
            .ThenBy(g => g.Key.X)
            .ThenBy(g => g.Key.Y)
            .ToList();
        var result = new List<WorldExteriorCell>();
        for (int t = shardIndex; t < tiles.Count; t += shardCount)
            result.AddRange(tiles[t]);
        return result.OrderBy(c => c.Grid.X).ThenBy(c => c.Grid.Y).ToList();
    }

    public static WorldHeightfield ReadLandHeights(
        IWorldspaceRecordDoorway doorway,
        FormKey worldspaceKey,
        float defaultLandHeight,
        Action<string>? onProblem = null)
    {
        ArgumentNullException.ThrowIfNull(doorway);
        var field = new WorldHeightfield(defaultLandHeight);
        var (cells, _) = ListExteriorCells(doorway, worldspaceKey);
        foreach (var cell in cells)
            TryLoadCellHeight(doorway, cell, field, onProblem);
        return field;
    }

    private static void TryLoadCellHeight(
        IWorldspaceRecordDoorway doorway,
        WorldExteriorCell cell,
        WorldHeightfield field,
        Action<string>? onProblem)
    {
        try
        {
            if (doorway.ReadLandscapeHeights(cell.FormKey) is not { } heights)
            {
                field.RemoveCell(cell.Grid.X, cell.Grid.Y);
                return;
            }
            field.SetCell(cell.Grid.X, cell.Grid.Y, heights);
        }
        catch (Exception ex) when (ex is RadicleException or InvalidDataException or ArgumentException)
        {
            field.Unread.Add((cell.Grid.X, cell.Grid.Y));
            onProblem?.Invoke($"  LAND of cell {cell.FormKey} could not be read ({ex.Message}); skipped.");
        }
    }

    public static int TileShift(int count, int shardCount) =>
        count >= shardCount * 64 ? 3 : count >= shardCount * 16 ? 2 : 0;

    public static uint MixTile(int x, int y)
    {
        unchecked
        {
            uint h = (uint)x * 0x9E3779B1u ^ (uint)y * 0x85EBCA77u;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            return h;
        }
    }
}
