using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Hlod;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using LandLayer = OpenCommonwealth.Services.Terrain.LandLayer;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.Services.Ui.Records;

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
        public bool UseLodData;
        public float DefaultLandHeight;
        public float DefaultWaterHeight;
        public Vector2 BoundsMin;
        public Vector2 BoundsMax;
        public double[]? LodObjectDistancesFo4;
        public double[]? LodTreeDistancesFo4;
        public double LodFadeWidthFo4;
        public double LodFadeFraction;
        public bool LodCullBeyondLast = true;
    }

    public sealed class LodRecordInfo
    {
        public string FormKey = "";
        public string Signature = "";
        public ObjectTreeLodKind Kind;
        public string[] LodMeshes = Array.Empty<string>();
        public string? ModelPath;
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
        info.LodObjectDistancesFo4 = FieldDistances(radicle, rec, ObjectLodFields);
        info.LodTreeDistancesFo4 = FieldDistances(radicle, rec, TreeLodFields);
        info.LodFadeWidthFo4 = FieldNumber(radicle, rec, FadeField) ?? 0;
        info.LodFadeFraction = FieldNumber(radicle, rec, FadeMultField) is { } mult && mult > 0 && mult < 1
            ? mult : Hlod.ObjectTreeLodPolicy.DefaultFadeFraction;
        return info;
    }

    private static readonly string[] ObjectLodFields =
    {
        "WRLD\\ObjectLOD0", "WRLD\\ObjectLOD1", "WRLD\\ObjectLOD2", "WRLD\\ObjectLOD3",
        "WRLD\\ObjectLod0", "WRLD\\ObjectLod1", "WRLD\\ObjectLod2", "WRLD\\ObjectLod3",
        "WRLD\\LodObjectDistance0", "WRLD\\LodObjectDistance1", "WRLD\\LodObjectDistance2", "WRLD\\LodObjectDistance3",
    };

    private static readonly string[] TreeLodFields =
    {
        "WRLD\\TreeLOD0", "WRLD\\TreeLOD1", "WRLD\\TreeLOD2", "WRLD\\TreeLOD3",
        "WRLD\\TreeLod0", "WRLD\\TreeLod1", "WRLD\\TreeLod2", "WRLD\\TreeLod3",
        "WRLD\\LodTreeDistance0", "WRLD\\LodTreeDistance1", "WRLD\\LodTreeDistance2", "WRLD\\LodTreeDistance3",
    };

    private const string FadeField = "WRLD\\LODFadeOutWidth";
    private const string FadeMultField = "WRLD\\LODFadeOutMult";

    public static ObjectTreeLodPolicy GetObjectTreeLodPolicy(FormKey wsFormKey)
    {
        var info = GetWorldspaceInfo(wsFormKey);
        return PolicyOf(info);
    }

    public static ObjectTreeLodPolicy GetObjectTreeLodPolicy(RadicleEnvironment env, Radicle.Interop.Record rec) =>
        PolicyOf(InfoOf(env, rec));

    public static ObjectTreeLodPolicy PolicyOf(WorldspaceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new Hlod.ObjectTreeLodPolicy(
            info.LodObjectDistancesFo4 ?? Array.Empty<double>(),
            info.LodTreeDistancesFo4 ?? Array.Empty<double>(),
            info.LodFadeWidthFo4, info.LodFadeFraction, cullBeyondLast: info.LodCullBeyondLast);
    }

    public static LodRecordInfo? GetLodRecordInfo(FormKey formKey)
    {
        var radicle = GameLoader.Records.Environment;
        return radicle.Winner(formKey) is { } rec ? LodRecordInfoOf(radicle, rec) : null;
    }

    public static LodRecordInfo? LodRecordInfoOf(RadicleEnvironment env, Radicle.Interop.Record rec)
    {
        ArgumentNullException.ThrowIfNull(env);
        return LodRecordInfoOf(PlayRecordAccess.ActiveReaderFor(env) ?? new RadicleRecordReader(env), rec);
    }

    public static LodRecordInfo? LodRecordInfoOf(IRecordReader records, Radicle.Interop.Record rec)
    {
        ArgumentNullException.ThrowIfNull(records);
        var env = RadicleRecordReader.RequireEnvironment(records);
        var recordId = env.Info(rec).FormKey.ToString();
        var signature = records.Signature(recordId) ?? env.Info(rec).Signature;
        if (signature != "STAT" && signature != "TREE") return null;
        var meshes = signature == "STAT"
            ? Hlod.CellLod.LodMeshes(env.StaticDistantLod(rec).Meshes) ?? Array.Empty<string>()
            : TreeLodMeshes(env, rec);
        string folder = ModelPathResolver.PrimaryModelPath(env, rec)?.Replace('/', '\\') ?? "";
        var kind = signature == "TREE" || folder.Contains("trees", StringComparison.OrdinalIgnoreCase)
            ? Hlod.ObjectTreeLodKind.Tree : Hlod.ObjectTreeLodKind.Object;
        return new LodRecordInfo
        {
            FormKey = recordId, Signature = signature, Kind = kind,
            LodMeshes = meshes, ModelPath = folder,
        };
    }

    public static ObjectTreeLodPolicy PolicyFromIniLines(IEnumerable<string> iniLines) =>
        Hlod.ObjectTreeLodPolicy.ParseIni(iniLines);

    public static ObjectTreeLodPolicy UserIniLodPolicy()
    {
        var folder = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments),
            "My Games", "Fallout4");
        if (!System.IO.Directory.Exists(folder)) return Hlod.ObjectTreeLodPolicy.Empty;
        var lines = new[] { "Fallout4.ini", "Fallout4Custom.ini", "Fallout4Prefs.ini" }
            .Select(name => System.IO.Path.Combine(folder, name))
            .Where(System.IO.File.Exists)
            .SelectMany(System.IO.File.ReadLines).ToList();
        return Hlod.ObjectTreeLodPolicy.ParseIni(lines);
    }

    private static string[] TreeLodMeshes(RadicleEnvironment env, Radicle.Interop.Record rec)
    {
        var paths = new List<string>();
        foreach (string field in new[] { "TREE\\DistantModel0", "TREE\\DistantModel1", "TREE\\DistantModel2", "TREE\\DistantModel3",
                     "TREE\\LodModel0", "TREE\\LodModel1", "TREE\\LodModel2", "TREE\\LodModel3",
                     "TREE\\ModelDistant", "TREE\\ModelLOD" })
            if (SafeField(env, rec, field) is { Length: > 0 } raw && Hlod.CellLod.NormalizeMeshPath(raw) is { Length: > 0 } path)
                paths.Add(path);
        return Hlod.CellLod.LodMeshes(paths) ?? Array.Empty<string>();
    }

    private static WorldspaceInfo InfoOf(RadicleEnvironment env, Radicle.Interop.Record rec)
    {
        var info = new WorldspaceInfo { FormKey = env.Info(rec).FormKey };
        info.EditorId = env.Info(rec).EditorId;
        info.LodObjectDistancesFo4 = FieldDistances(env, rec, ObjectLodFields);
        info.LodTreeDistancesFo4 = FieldDistances(env, rec, TreeLodFields);
        info.LodFadeWidthFo4 = FieldNumber(env, rec, FadeField) ?? 0;
        info.LodFadeFraction = FieldNumber(env, rec, FadeMultField) is { } mult && mult > 0 && mult < 1
            ? mult : Hlod.ObjectTreeLodPolicy.DefaultFadeFraction;
        return info;
    }

    private static double[]? FieldDistances(RadicleEnvironment env, Radicle.Interop.Record rec, IReadOnlyList<string> fields)
    {
        var values = new List<double>();
        foreach (string field in fields)
            if (FieldNumber(env, rec, field) is { } value && value > 0) values.Add(value);
        var normalized = Hlod.ObjectTreeLodPolicy.Normalize(values);
        return normalized.Count > 0 ? normalized.ToArray() : null;
    }

    private static double? FieldNumber(RadicleEnvironment env, Radicle.Interop.Record rec, string field)
    {
        string? text = SafeField(env, rec, field);
        return text != null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value) ? value : null;
    }

    private static string? SafeField(RadicleEnvironment env, Radicle.Interop.Record rec, string field)
    {
        try { return env.GetField(rec, field); }
        catch (Exception) { return null; }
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
        TopCellKey(PlayRecordAccess.ActiveReaderFor(env) ?? new RadicleRecordReader(env), world);

    public static FormKey? TopCellKey(IRecordReader records, FormKey world)
    {
        ArgumentNullException.ThrowIfNull(records);
        var topId = records.WorldspaceTopCell(world.ToString());
        if (topId != null && GameLoader.TryParseKey(topId, out var parsed)) return parsed;
        var env = RadicleRecordReader.TryGetEnvironment(records);
        return env?.WorldspaceTopCell(world) is { } top ? env.Info(top).FormKey : null;
    }

    public static FormKey? EffectiveTopCellKey(RadicleEnvironment env, FormKey world, IWorldspaceParentService? parents = null)
    {
        var service = parents ?? new RecordWorldspaceParents(new RadicleRecordReader(GameLoader.Records));
        var effective = service.EffectiveWorldspace(world.ToString(), WorldspaceParentBits.UseSkyCell);
        return GameLoader.TryParseKey(effective, out var key) ? TopCellKey(env, key) : TopCellKey(env, world);
    }

    public static FormKey? EffectiveTopCellKeyFor(RadicleEnvironment env, FormKey world, IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        return EffectiveTopCellKey(env, world, new RecordWorldspaceParents(records));
    }

    public static FormKey? EffectiveClimateWorldspaceKey(RadicleEnvironment env, FormKey world, IWorldspaceParentService? parents = null)
    {
        var service = parents ?? new RecordWorldspaceParents(new RadicleRecordReader(GameLoader.Records));
        var effective = service.EffectiveWorldspace(world.ToString(), WorldspaceParentBits.UseClimateData);
        return GameLoader.TryParseKey(effective, out var key) ? key : world;
    }

    public static Dictionary<(int X, int Y), FormKey> ExteriorGrid(RadicleEnvironment env, FormKey world, FormKey? topCell)
    {
        ArgumentNullException.ThrowIfNull(env);
        return ExteriorGrid(PlayRecordAccess.ActiveReaderFor(env) ?? new RadicleRecordReader(env), world, topCell);
    }

    public static Dictionary<(int X, int Y), FormKey> ExteriorGrid(IRecordReader records, FormKey world, FormKey? topCell)
    {
        ArgumentNullException.ThrowIfNull(records);
        var env = RadicleRecordReader.RequireEnvironment(records);
        var grid = new Dictionary<(int X, int Y), FormKey>();
        var cellIds = records.WorldspaceCells(world.ToString());
        if (cellIds is not null)
        {
            foreach (var cellId in cellIds)
            {
                if (!GameLoader.TryParseKey(cellId, out var key)) continue;
                var rec = env.Winner(key);
                if (rec is not { } cellRecord || env.Cell(cellRecord).Grid is not { } pt) continue;
                if (!key.Equals(topCell)) grid[(pt.X, pt.Y)] = key;
            }
            return grid;
        }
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
        var topCell = EffectiveTopCellKey(radicle, world);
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
        ArgumentNullException.ThrowIfNull(env);
        return GetPersistentRefsByBucket(PlayRecordAccess.ActiveReaderFor(env) ?? new RadicleRecordReader(env), topCellFormKey);
    }

    public static (IReadOnlyList<PlacedLayer> Layers, Dictionary<Vector2I, List<PlacedRef>> Buckets) GetPersistentRefsByBucket(
        IRecordReader records, FormKey topCellFormKey)
    {
        ArgumentNullException.ThrowIfNull(records);
        var buckets = new Dictionary<Vector2I, List<PlacedRef>>();
        var cell = CellService.ReadPlacedCell(topCellFormKey.ToString(), records);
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
