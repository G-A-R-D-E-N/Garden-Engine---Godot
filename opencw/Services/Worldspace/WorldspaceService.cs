using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using LandLayer = OpenCommonwealth.Services.Terrain.LandLayer;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth.Services;

public static class WorldspaceService
{
    public sealed class ExteriorCell
    {
        public Vector2I Grid;
        public FormKey FormKey;
        public string? EditorId;
    }

    public sealed class WorldspaceInfo
    {
        public FormKey FormKey;
        public string? EditorId;
        public string? Name;
        public string? ParentWorldspace;
        public string? ParentEditorId;
        public string[]? ParentFlags;
        public double[]? ParentOffset;
        public bool NoLandscape;
        public float DefaultLandHeight;
        public float DefaultWaterHeight;
        public Vector2 BoundsMin;
        public Vector2 BoundsMax;
    }

    public static List<(string FormKey, string? EditorId)> ListWorldspaces(Action<string>? onProgress = null)
    {
        var radicle = GameLoader.Records.Environment;
        var worlds = radicle.WinnersOf("WRLD").Select(radicle.Info)
            .Select(w => (Info: w, First: radicle.Versions(w.FormKey)[0])).ToList();
        var positions = new Dictionary<int, Dictionary<Radicle.Interop.Record, int>>();
        (int, int) Position(Radicle.Interop.Record first)
        {
            var plugin = radicle.Info(first).PluginIndex;
            if (!positions.TryGetValue(plugin, out var order))
                positions[plugin] = order = radicle.PluginRecords(plugin).Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i);
            return (plugin, order[first]);
        }
        onProgress?.Invoke($"Found {worlds.Count} worldspaces.");
        return worlds.OrderBy(w => Position(w.First)).Select(w => (w.Info.FormKey.ToString(), w.Info.EditorId)).ToList();
    }

    public static FormKey? ResolveWorldspace(string idOrEditorId)
    {
        if (string.IsNullOrWhiteSpace(idOrEditorId)) return null;
        var id = idOrEditorId.Trim();
        if (GameLoader.TryParseKey(id, out var fk)) return fk;
        var radicle = GameLoader.Records.Environment;
        return radicle.FindEditorId(id, "WRLD") is { } rec ? radicle.Info(rec).FormKey : null;
    }

    public static WorldspaceInfo GetWorldspaceInfo(FormKey wsFormKey)
    {
        var info = new WorldspaceInfo { FormKey = wsFormKey, DefaultLandHeight = RecordConstants.DefaultHeightFo4, DefaultWaterHeight = RecordConstants.DefaultHeightFo4 };
        var radicle = GameLoader.Records.Environment;
        if (radicle.Winner(wsFormKey) is not { } rec || radicle.Info(rec).Signature != "WRLD") return info;
        var ws = radicle.Worldspace(rec);
        info.NoLandscape = ((ws.Flags ?? 0) & NoLandscapeFlag) != 0;
        info.EditorId = radicle.Info(rec).EditorId;
        info.Name = GameLoader.RadicleName(rec);
        info.ParentWorldspace = ws.Parent?.ToString();
        if (ws.Parent is { } parentKey)
        {
            info.ParentEditorId = radicle.Winner(parentKey) is { } parentRecord ? radicle.Info(parentRecord).EditorId : null;
            info.ParentFlags = ParentFlagNames(ws.ParentFlags ?? 0);
            info.ParentOffset = ParentPixelOffset(radicle, rec);
        }
        if (ws.DefaultLandHeight is { } land) info.DefaultLandHeight = land;
        if (ws.DefaultWaterHeight is { } water) info.DefaultWaterHeight = water;
        if (ws.BoundsMin is { } min) info.BoundsMin = new Vector2(min.X / 4096f, min.Y / 4096f);
        if (ws.BoundsMax is { } max) info.BoundsMax = new Vector2(max.X / 4096f, max.Y / 4096f);
        return info;
    }

    private const byte NoLandscapeFlag = 0x10;

    private static double[]? ParentPixelOffset(Radicle.Interop.RadicleEnvironment env, Radicle.Interop.Record record)
    {
        static double? Component(string? text) =>
            text is not null && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value : null;
        var east = Component(env.GetField(record, "WRLD\\MapCellOffsetX"));
        var north = Component(env.GetField(record, "WRLD\\MapCellOffsetY"));
        var up = Component(env.GetField(record, "WRLD\\MapCellOffsetZ"));
        if (east is not { } x || north is not { } y || up is not { } z)
            return null;
        var offset = new[] { (double)x, (double)y, (double)z };
        return offset.All(v => v == 0) ? null : offset;
    }

    public static FormKey? TopCellKey(RadicleEnvironment env, FormKey world) =>
        env.WorldspaceTopCell(world) is { } top ? env.Info(top).FormKey : null;

    public static Dictionary<(int X, int Y), FormKey> ExteriorGrid(RadicleEnvironment env, FormKey world, FormKey? topCell)
    {
        var grid = new Dictionary<(int X, int Y), FormKey>();
        foreach (var rec in env.WorldspaceCells(world))
        {
            if (env.Cell(rec).Grid is not { } pt) continue;
            var key = env.Info(rec).FormKey;
            if (!key.Equals(topCell)) grid[(pt.X, pt.Y)] = key;
        }
        return grid;
    }

    public static (List<ExteriorCell> Cells, FormKey? TopCell) ListExteriorCells(
        FormKey world, Action<string>? onProgress = null)
    {
        var radicle = GameLoader.Records.Environment;
        var topCell = TopCellKey(radicle, world);
        var byGrid = new Dictionary<Vector2I, ExteriorCell>();
        foreach (var rec in radicle.WorldspaceCells(world))
        {
            if (radicle.Cell(rec).Grid is not { } pt) continue;
            var info = radicle.Info(rec);
            var cell = new ExteriorCell { Grid = new Vector2I(pt.X, pt.Y), FormKey = info.FormKey, EditorId = info.EditorId };
            if (byGrid.TryGetValue(cell.Grid, out var prev) && !prev.FormKey.Equals(cell.FormKey))
                onProgress?.Invoke($"  grid ({cell.Grid.X},{cell.Grid.Y}) claimed by {prev.FormKey} and {cell.FormKey}; last wins.");
            byGrid[cell.Grid] = cell;
        }
        return (byGrid.Values.Where(c => !c.FormKey.Equals(topCell)).ToList(), topCell);
    }

    public static WorldHeightfield ReadLandHeights(FormKey wsFormKey, float defaultLandHeight,
                                                   Action<string>? onProblem = null)
    {
        var world = new WorldHeightfield(defaultLandHeight);
        foreach (var (grid, cell, land) in WinningLands(wsFormKey))
        {
            try
            {
                if (GameLoader.Records.Environment.LandscapeHeights(land) is not { } elevation) { world.RemoveCell(grid.X, grid.Y); continue; }
                world.SetCell(grid.X, grid.Y, elevation.Heights);
            }
            catch (Exception ex)
            {
                world.Unread.Add((grid.X, grid.Y));
                onProblem?.Invoke($"  LAND of cell {cell} could not be read ({ex.Message}); skipped.");
            }
        }
        var repair = LandRepair.RepairSaturatedTails(world);
        if (repair.Cells > 0)
            onProblem?.Invoke($"  LAND: {repair.Cells} cells end in height steps cut off at the LAND limit ({LandRepair.SaturatedStep} x 8 units) " +
                              $"and then flat; refilled {repair.Replaced} samples from their neighbours ({repair.Solved} solved, " +
                              $"{repair.Iterations} iterations{(repair.Converged ? "" : ", stopped before it settled")}), largest change " +
                              $"{repair.MaxChange:F0} units in cell {repair.WorstCell}.");
        return world;
    }

    public static WorldColourfield ReadLandColours(FormKey wsFormKey,
                                                   Func<string, System.Numerics.Vector3?> meanColour,
                                                   Func<string, float> macroAngle,
                                                   Action<string>? onProblem = null,
                                                   Func<string, TerrainFarSurface?>? farSurface = null)
    {
        const int BatchCells = 2048;
        var world = new WorldColourfield();
        var surfaces = new Dictionary<string, TerrainFarSurface?>(StringComparer.Ordinal)
        {
            [LandLayers.DefaultTexture] = farSurface?.Invoke(LandLayers.DefaultTexture),
        };
        var means = new Dictionary<string, System.Numerics.Vector3?>(StringComparer.Ordinal)
        {
            [LandLayers.DefaultTexture] = meanColour(LandLayers.DefaultTexture),
        };
        var angles = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [LandLayers.DefaultTexture] = macroAngle(LandLayers.DefaultTexture),
        };
        var batch = new List<(int X, int Y, List<LandLayer>? Layers, byte[]? Vclr, string Where)>();

        foreach (var (grid, cell, land) in WinningLands(wsFormKey))
        {
            try
            {
                var where = $"cell {cell}";
                if (TerrainService.ReadLand(GameLoader.Records.Environment, land, elevation: true) is not { HasHeights: true } data) { batch.Add((grid.X, grid.Y, null, null, where)); continue; }

                var layers = TerrainService.DecodeLayers(data);
                foreach (var l in layers)
                    if (l.Texture != null && !means.ContainsKey(l.Texture))
                    {
                        means[l.Texture] = meanColour(l.Texture);
                        angles[l.Texture] = macroAngle(l.Texture);
                        surfaces[l.Texture] = farSurface?.Invoke(l.Texture);
                    }

                batch.Add((grid.X, grid.Y, layers, data.Colors, where));
                if (batch.Count >= BatchCells) Flush();
            }
            catch (Exception ex)
            {
                onProblem?.Invoke($"  LAND of cell {cell} could not be read for colours ({ex.Message}); skipped.");
            }
        }
        Flush();
        return world;

        void Flush()
        {
            var srgb = new byte[]?[batch.Count];
            var cellAngles = new byte[]?[batch.Count];
            var cellSurfaces = new byte[]?[batch.Count];
            var errors = new string?[batch.Count];
            System.Threading.Tasks.Parallel.For(0, batch.Count, n =>
            {
                var job = batch[n];
                if (job.Layers == null) return;
                try
                {
                    var (colours, degrees) = LandLayers.CellSurface(job.Layers, job.Vclr, t => means[t], t => angles[t]);
                    srgb[n] = WorldColourfield.Encode(colours);
                    cellAngles[n] = WorldColourfield.EncodeAngles(degrees);
                    if (farSurface != null) cellSurfaces[n] = LandLayers.CellFarSurface(job.Layers, t => surfaces[t]);
                }
                catch (Exception ex) { errors[n] = ex.Message; }
            });
            for (int n = 0; n < batch.Count; n++)
            {
                var job = batch[n];
                if (job.Layers == null) world.RemoveCell(job.X, job.Y);
                else if (errors[n] != null) onProblem?.Invoke($"  LAND of {job.Where} could not be read for colours ({errors[n]}); skipped.");
                else
                {
                    world.SetCellSrgb(job.X, job.Y, srgb[n]!, job.Layers.Exists(l => l.Texture != null && means[l.Texture] != null), cellAngles[n]);
                    if (cellSurfaces[n] is { } cellSurface) world.SetCellSurface(job.X, job.Y, cellSurface);
                }
            }
            batch.Clear();
        }
    }

    public static HashSet<string> LandTextures(FormKey wsFormKey)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, _, land) in WinningLands(wsFormKey))
            if (TerrainService.ReadLand(GameLoader.Records.Environment, land, elevation: true) is { HasHeights: true } data)
                foreach (var layer in TerrainService.DecodeLayers(data))
                    if (layer.Texture != null) used.Add(layer.Texture);
        return used;
    }

    // Invariant: one claimant per grid, the last in on-disk order.
    internal static IEnumerable<(Vector2I Grid, FormKey Cell, Radicle.Interop.Record Land)> WinningLands(FormKey wsFormKey)
    {
        var radicle = GameLoader.Records.Environment;
        foreach (var ((x, y), cell) in ExteriorGrid(radicle, wsFormKey, TopCellKey(radicle, wsFormKey)))
            if (radicle.CellLandscape(cell) is { } land)
                yield return (new Vector2I(x, y), cell, land);
    }

    public static (HashSet<FormKey> Cells, bool TopCell) FullLodSources(FormKey wsFormKey)
    {
        var radicle = GameLoader.Records.Environment;
        var cells = new HashSet<FormKey>();
        bool top = false;
        foreach (var cell in radicle.WorldspaceCells(wsFormKey))
            if (HasFullLod(radicle.Info(cell).FormKey)) cells.Add(radicle.Info(cell).FormKey);
        if (TopCellKey(radicle, wsFormKey) is { } topCell && HasFullLod(topCell)) top = true;
        return (cells, top);

        bool HasFullLod(FormKey cellKey) => radicle.CellChildren(cellKey)
            .Any(child => (radicle.Info(child.Record).RecordFlags & Hlod.FullLodLayer.Flag) != 0);
    }

    public static string[] ParentFlagNames(ushort flags) => WorldspaceParentFlagNames.Names(flags);

    public static TerrainService.LandData? ResolveWinningLandscape(FormKey cellFormKey, bool elevation = false)
    {
        var radicle = GameLoader.Records.Environment;
        return radicle.CellLandscape(cellFormKey) is { } rec ? TerrainService.ReadLand(radicle, rec, elevation) : null;
    }

    public static (IReadOnlyList<PlacedLayer> Layers, Dictionary<Vector2I, List<PlacedRef>> Buckets) GetPersistentRefsByBucket(
        RadicleEnvironment env, FormKey topCellFormKey)
    {
        var buckets = new Dictionary<Vector2I, List<PlacedRef>>();
        var cell = CellService.ReadPlacedCell(topCellFormKey.ToString(), env);
        var layers = cell.Layers;
        if (cell.Error != null) return (layers, buckets);

        foreach (var r in cell.References)
        {
            var b = WorldGrid.BucketOfFo4Position(r.Position.X, r.Position.Y);
            if (!buckets.TryGetValue(b, out var list)) { list = new List<PlacedRef>(); buckets[b] = list; }
            list.Add(r);
        }
        return (layers, buckets);
    }
}
