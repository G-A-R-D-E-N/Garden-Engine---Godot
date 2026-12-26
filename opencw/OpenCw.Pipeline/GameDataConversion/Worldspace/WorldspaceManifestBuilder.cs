using System.Globalization;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Water;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

internal sealed class WorldspaceManifestContext
{
    public required string WsDirAbs { get; init; }
    public required string DirName { get; init; }
    public required WorldspaceHeaderInfo Info { get; init; }
    public required IReadOnlyList<WorldExteriorCell> Cells { get; init; }
    public WorldspaceBatchSummary? CellRun { get; init; }
    public IWorldspaceRecordDoorway? Doorway { get; init; }
    public bool FullLodCompiled { get; init; }
    public string? PluginsFingerprint { get; init; }
}

internal static class WorldspaceManifestBuilder
{
    public static JObject Build(WorldspaceManifestContext ctx)
    {
        var previous = ReadPrevious(ctx.WsDirAbs);
        var manifest = new JObject
        {
            [ManifestCellStamp.VersionField] = ManifestCellStamp.CurrentFormatVersion,
            ["formKey"] = ctx.Info.FormKey.ToString(),
            ["editorId"] = ctx.Info.EditorId,
            ["name"] = ctx.Info.Name,
            ["parentWorldspace"] = ctx.Info.ParentWorldspace,
            ["defaultLandHeight"] = ctx.Info.DefaultLandHeight,
            ["defaultWaterHeight"] = ctx.Info.DefaultWaterHeight,
            ["boundsMin"] = new JArray(ctx.Info.BoundsMin.X, ctx.Info.BoundsMin.Y),
            ["boundsMax"] = new JArray(ctx.Info.BoundsMax.X, ctx.Info.BoundsMax.Y),
            ["cellSizeFo4"] = TerrainLodConstants.CellSizeFo4,
            ["fo4ToGodot"] = WorldScale.Fo4ToGodot,
            ["cells"] = BuildCells(ctx, previous),
            ["persistent"] = BuildPersistents(ctx, previous),
            ["objectTreeLod"] = ObjectTreeLod(ctx.Info),
        };
        AddParentMetadata(manifest, ctx.Info);
        AddLinks(manifest, ctx, previous);
        return manifest;
    }

    private static JObject ObjectTreeLod(WorldspaceHeaderInfo info)
    {
        var policy = new ObjectTreeLodPolicy(info.LodObjectDistancesFo4 ?? [], info.LodTreeDistancesFo4 ?? [],
            info.LodFadeWidthFo4, info.LodFadeFraction, cullBeyondLast: info.LodCullBeyondLast);
        return new JObject
        {
            ["objectDistancesFo4"] = new JArray(policy.ObjectBoundariesFo4),
            ["treeDistancesFo4"] = new JArray(policy.TreeBoundariesFo4),
            ["fadeWidthFo4"] = policy.FadeWidthFo4,
            ["fadeFraction"] = policy.FadeFraction,
            ["hysteresis"] = policy.Hysteresis,
            ["cullBeyondLast"] = policy.CullBeyondLast,
        };
    }

    private static JArray BuildCells(WorldspaceManifestContext ctx, JObject? previous)
    {
        var oldCells = IndexEntries(previous, "cells", "grid");
        var arr = new JArray();
        foreach (var cell in ctx.Cells)
        {
            int x = cell.Grid.X, y = cell.Grid.Y;
            string stem = WorldspaceRecordSelector.CellStem(cell.Grid);
            string sceneRel = $"cells/{stem}.tscn";
            string sceneAbs = Path.Combine(ctx.WsDirAbs, "cells", $"{stem}.tscn");
            bool sceneExists = File.Exists(sceneAbs) && new FileInfo(sceneAbs).Length > 0;
            bool failed = StemFailed(ctx.CellRun, stem);
            bool compiledNow = !failed && StemCompiled(ctx.CellRun, stem);
            oldCells.TryGetValue((x, y), out var old);
            var prior = compiledNow ? null : old;
            bool preserve = prior?["scene"] is JValue { Type: JTokenType.String };
            var input = new ManifestCellWrite.CellInput(
                x, y, cell.FormKey.ToString(), cell.EditorId,
                sceneExists ? sceneRel : null,
                sceneExists && WorldspaceSceneProbe.SceneHasTerrain(sceneAbs, x, y),
                compiledNow && ctx.Doorway is { } doorway ? CountRefs(doorway, cell.FormKey) : 0,
                null, preserve, false);
            arr.Add(ManifestCellWrite.Publish(prior, input, prior, null, false));
        }
        return arr;
    }

    private static JArray BuildPersistents(WorldspaceManifestContext ctx, JObject? previous)
    {
        string dir = Path.Combine(ctx.WsDirAbs, "persistent");
        if (!Directory.Exists(dir))
            return new JArray();
        var oldBuckets = IndexEntries(previous, "persistent", "bucket");
        var arr = new JArray();
        foreach (string file in Directory.EnumerateFiles(dir, "pers_*.tscn").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (new FileInfo(file).Length == 0) continue;
            if (!TryParseBucket(Path.GetFileNameWithoutExtension(file), out int bx, out int by)) continue;
            oldBuckets.TryGetValue((bx, by), out var old);
            var entry = new JObject { ["bucket"] = new JArray(bx, by), ["scene"] = $"persistent/{Path.GetFileName(file)}" };
            ManifestCellStamp.Apply(entry, true, null, old);
            arr.Add(entry);
        }
        return arr;
    }

    private static bool StemCompiled(WorldspaceBatchSummary? run, string stem) =>
        run != null && run.CompiledStems.Contains(stem, StringComparer.OrdinalIgnoreCase);

    private static bool StemFailed(WorldspaceBatchSummary? run, string stem) =>
        run?.Errors.Any(e => string.Equals(e.Stem, stem, StringComparison.OrdinalIgnoreCase)) == true;

    private static int CountRefs(IWorldspaceRecordDoorway doorway, FormKey cellKey) =>
        doorway.ReadCellChildren(cellKey).Count(r => !r.Deleted);

    private static bool TryParseBucket(string stem, out int x, out int y)
    {
        x = 0;
        y = 0;
        var parts = stem.Split('_');
        return parts.Length == 3 && parts[0] == "pers"
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out y);
    }

    private static Dictionary<(int X, int Y), JObject> IndexEntries(JObject? root, string arrayKey, string keyName)
    {
        var map = new Dictionary<(int X, int Y), JObject>();
        if (root?[arrayKey] is not JArray entries) return map;
        foreach (var entry in entries.OfType<JObject>())
            if (entry[keyName] is JArray { Count: 2 } key
                && key[0].Type == JTokenType.Integer && key[1].Type == JTokenType.Integer)
                map[((int)key[0], (int)key[1])] = entry;
        return map;
    }

    private static JObject? ReadPrevious(string wsDirAbs)
    {
        string path = Path.Combine(wsDirAbs, ClimateDataPrep.ManifestFileName);
        try { return File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or Newtonsoft.Json.JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void AddParentMetadata(JObject manifest, WorldspaceHeaderInfo info)
    {
        if (info.ParentWorldspace != null)
        {
            manifest["parentFlags"] = new JArray(info.ParentFlags ?? Array.Empty<string>());
            string parentDir = WorldspaceRecordSelector.WorldspaceDirName(info.ParentEditorId, info.ParentWorldspace);
            manifest["parentManifest"] = $"../{parentDir}/{ClimateDataPrep.ManifestFileName}";
            if (info.ParentOffset != null) manifest["parentOffset"] = JArray.FromObject(info.ParentOffset);
        }
        if (info.NoLandscape) manifest["noLandscape"] = true;
    }

    private static void AddLinks(JObject manifest, WorldspaceManifestContext ctx, JObject? previous)
    {
        if (File.Exists(WorldspaceClimateBuilder.ClimateTresAbsolutePath(ctx.WsDirAbs, ctx.DirName)))
            manifest["climate"] = WorldspaceClimateBuilder.ClimateLinkWritten(ctx.DirName);
        string terrainIndex = $"{TerrainLodConstants.DirName}/index.json";
        if (!ctx.Info.NoLandscape && File.Exists(Path.Combine(ctx.WsDirAbs, terrainIndex))) manifest["terrainLod"] = terrainIndex;
        string hlodIndex = $"{HlodStore.DirName}/{HlodStore.IndexFile}";
        if (File.Exists(Path.Combine(ctx.WsDirAbs, hlodIndex))) manifest["hlod"] = hlodIndex;
        string waterIndex = $"{WaterConstants.DirName}/{WaterConstants.IndexFile}";
        if (File.Exists(Path.Combine(ctx.WsDirAbs, waterIndex))) manifest["water"] = waterIndex;
        if (File.Exists(Path.Combine(ctx.WsDirAbs, FullLodLayer.SceneFile)))
        {
            manifest["fullLod"] = FullLodLayer.SceneFile;
            CellCompileStamp.ApplyFullLod(manifest, ctx.FullLodCompiled, CompiledCellFormat.WorldspaceCompilerVersion, null, previous, ctx.PluginsFingerprint);
        }
    }
}
