using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth.Services;

internal static class WorldspaceManifestStore
{
    public static string? CrossCheckStandIns(string wsDirAbs, IReadOnlyDictionary<string, IReadOnlyCollection<string>> handedOver)
    {
        var storeFile = Path.Combine(wsDirAbs, Hlod.HlodStore.DirName, Hlod.HlodStore.StandInsFile);
        if (handedOver.Count == 0 || !File.Exists(storeFile)) return null;
        var underwaterFile = Path.Combine(wsDirAbs, Hlod.HlodStore.DirName, Hlod.HlodStore.UnderwaterFile);
        var underwater = File.Exists(underwaterFile) ? Hlod.StandInRule.ParseStandIns(File.ReadLines(underwaterFile)).ToList() : null;
        var check = Hlod.StandInRule.CrossCheck(handedOver, Hlod.StandInRule.ParseStandIns(File.ReadLines(storeFile)), underwater);
        var outFile = Path.Combine(wsDirAbs, Hlod.HlodStore.DirName, Hlod.HlodStore.StandInsCheckFile);
        File.WriteAllLines(outFile, check.CellsOnly.Select(k => "cells-only\t" + k).Concat(check.StoreOnly.Select(k => "store-only\t" + k))
                                         .Concat(check.Underwater.Select(k => "underwater\t" + k)));
        return $"Stand-in cross-check over the {handedOver.Count} cell/bucket scenes compiled in this run: {check.Matched} references " +
               $"handed over by the cells and drawn by the HLOD store, {check.Underwater.Count} handed over and dropped by the store as " +
               $"under water (the water hides them), {check.CellsOnly.Count} handed over but not in the store (they vanish " +
               $"at the ring), {check.StoreOnly.Count} in the store but faded by the cells (the streamer hides them); listed in " +
               $"{Hlod.HlodStore.DirName}/{Hlod.HlodStore.StandInsCheckFile}.";
    }

    public static string? CrossCheckDuplicates(string wsDirAbs, out bool failed)
    {
        failed = false;
        if (PlacementDedupe.Read(Path.Combine(wsDirAbs, PlacementDedupe.ReportFile)) is not { } report) return null;
        if (report.Examined.Count == 0 && report.Rule == DuplicatePlacements.RuleVersion) return null;
        var hlodDir = Path.Combine(wsDirAbs, Hlod.HlodStore.DirName);
        if (!Directory.Exists(hlodDir)) return null;
        if (PlacementDedupe.Read(Path.Combine(hlodDir, PlacementDedupe.ReportFile)) is not { } store)
            return $"Duplicate cross-check: the HLOD store has no {PlacementDedupe.ReportFile} (built before rule {DuplicatePlacements.RuleVersion}), " +
                   "so it may still draw the duplicates the cells left out; rebuild it with --hlod.";
        var lines = DedupeReport.CrossCheck(report, store);
        File.WriteAllLines(Path.Combine(hlodDir, PlacementDedupe.CheckFile), lines);
        if (report.Rule != DuplicatePlacements.RuleVersion || store.Rule != DuplicatePlacements.RuleVersion)
            return $"Duplicate cross-check: the cells use rule {report.Rule} and the HLOD store rule {store.Rule}, so they are not compared; " +
                   $"the coverage check reads this world as stale until both use rule {DuplicatePlacements.RuleVersion}.";
        failed = lines.Count > 0;
        int shared = report.Examined.Count(store.Examined.Contains);
        return $"Duplicate cross-check over {shared} cell/bucket scope(s) examined by both the cells and the HLOD store: " +
               $"{report.Rows.Count} left out by the cells, {lines.Count} disagreement(s) (listed in {Hlod.HlodStore.DirName}/{PlacementDedupe.CheckFile}).";
    }

    public static void PruneStalePersistentScenes(string wsDirAbs, string persistentFolder, HashSet<Vector2I>? keepBuckets, HashSet<Vector2I>? scopeBuckets)
    {
        var persDir = Path.Combine(wsDirAbs, persistentFolder);
        if (!Directory.Exists(persDir)) return;
        foreach (var f in Directory.EnumerateFiles(persDir, "pers_*.tscn"))
        {
            var parts = Path.GetFileNameWithoutExtension(f).Split('_');
            if (parts.Length != 3
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bx)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var by))
                continue;
            var bucket = new Vector2I(bx, by);
            if (scopeBuckets != null && !scopeBuckets.Contains(bucket)) continue;
            if (keepBuckets != null && keepBuckets.Contains(bucket)) continue;
            File.Delete(f);
        }
    }

    public static List<(Vector2I Bucket, string Scene)> CollectPersistentScenes(string wsDirAbs, string persistentFolder, Action<string>? warn)
    {
        var persistent = new List<(Vector2I Bucket, string Scene)>();
        var persDir = Path.Combine(wsDirAbs, persistentFolder);
        if (!Directory.Exists(persDir)) return persistent;
        foreach (var f in Directory.EnumerateFiles(persDir, "pers_*.tscn"))
        {
            if (new FileInfo(f).Length == 0)
            {
                warn?.Invoke($"Skipping empty persistent scene {Path.GetFileName(f)}; recompile its bucket with --force.");
                continue;
            }
            var parts = Path.GetFileNameWithoutExtension(f).Split('_');
            if (parts.Length != 3
                || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bx)
                || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var by))
                continue;
            persistent.Add((new Vector2I(bx, by), $"{persistentFolder}/{Path.GetFileName(f)}"));
        }
        return persistent;
    }

    public static (Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest) PreviousStamps(string manifestPath)
    {
        var cells = new Dictionary<Vector2I, JObject>();
        var buckets = new Dictionary<Vector2I, JObject>();
        JObject? manifest = null;
        try
        {
            if (!File.Exists(manifestPath)) return (cells, buckets, null);
            var old = JObject.Parse(File.ReadAllText(manifestPath));
            Collect(old["cells"], "grid", cells);
            Collect(old["persistent"], "bucket", buckets);
            manifest = old;
        }
        catch (Exception ex) when (ex is IOException or Newtonsoft.Json.JsonException or InvalidCastException or FormatException)
        {
            cells.Clear();
            buckets.Clear();
        }
        return (cells, buckets, manifest);

        static void Collect(JToken? entries, string keyName, Dictionary<Vector2I, JObject> into)
        {
            if (entries is not JArray array) return;
            foreach (var e in array)
                if (e is JObject entry && e[keyName] is JArray { Count: 2 } key)
                    into[new Vector2I((int)key[0], (int)key[1])] = entry;
        }
    }

    public sealed record ManifestDocument(
        string WsDirAbs,
        string ManifestFile,
        string TempJsonSuffix,
        WorldspaceService.WorldspaceInfo Info,
        JArray CellsArr,
        JArray PersArr,
        WorldspaceCellCompiler.StandInStampRun? StandIns,
        JObject? Previous);

    public static void WriteManifestDocument(ManifestDocument document, Func<string?, string, string> worldspaceDirName)
    {
        var (wsDirAbs, manifestFile, tempJsonSuffix, info, cellsArr, persArr, standIns, previous) = document;
        var outPath = Path.Combine(wsDirAbs, manifestFile);
        var wsName = worldspaceDirName(info.EditorId, info.FormKey.ToString());
        var manifest = new JObject
        {
            [ManifestCellStamp.VersionField] = ManifestCellStamp.CurrentFormatVersion,
            ["formKey"] = info.FormKey.ToString(),
            ["editorId"] = info.EditorId,
            ["name"] = info.Name,
            ["parentWorldspace"] = info.ParentWorldspace,
            ["defaultLandHeight"] = info.DefaultLandHeight,
            ["defaultWaterHeight"] = info.DefaultWaterHeight,
            ["boundsMin"] = new JArray(info.BoundsMin.X, info.BoundsMin.Y),
            ["boundsMax"] = new JArray(info.BoundsMax.X, info.BoundsMax.Y),
            ["cellSizeFo4"] = WorldGrid.CellSizeFo4,
            ["fo4ToGodot"] = WorldScale.Fo4ToGodot,
            ["persistentBucketSize"] = WorldGrid.PersistentBucketSize,
            ["clutterCapMetres"] = Hlod.ClutterFade.MaxEndMetres,
            ["cells"] = cellsArr,
            ["persistent"] = persArr,
        };
        if (File.Exists(Lighting.Weather.ClimateCompiler.DataSetAbsolutePath(wsDirAbs, wsName)))
            manifest["climate"] = Worldspace.ClimateLink.Written(wsName);
        var terrainLodIndex = $"{Terrain.TerrainLodConstants.DirName}/{Terrain.TerrainLodStore.IndexFile}";
        if (!info.NoLandscape && File.Exists(Path.Combine(wsDirAbs, terrainLodIndex))) manifest["terrainLod"] = terrainLodIndex;
        var hlodIndex = $"{Hlod.HlodStore.DirName}/{Hlod.HlodStore.IndexFile}";
        if (File.Exists(Path.Combine(wsDirAbs, hlodIndex))) manifest["hlod"] = hlodIndex;
        manifest["objectTreeLod"] = ObjectTreeLodJson(info);
        StampParent(manifest, info, manifestFile, worldspaceDirName);
        if (File.Exists(Path.Combine(wsDirAbs, Hlod.FullLodLayer.SceneFile)))
        {
            manifest["fullLod"] = Hlod.FullLodLayer.SceneFile;
            CellCompileStamp.ApplyFullLod(manifest, standIns?.FullLod == true, CellTscnWriter.CompilerVersion, standIns?.CompileStamp, previous, standIns?.PluginsFingerprint);
        }
        var waterIndex = $"{Water.WaterConstants.DirName}/{Water.WaterConstants.IndexFile}";
        if (File.Exists(Path.Combine(wsDirAbs, waterIndex))) manifest["water"] = waterIndex;

        Directory.CreateDirectory(wsDirAbs);
        var wsStem = Path.Combine(wsDirAbs, "worldspace");
        ProcessTemp.SweepDeadInOnce(wsDirAbs, tempJsonSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(wsStem, tempJsonSuffix);
        File.WriteAllText(tmp, manifest.ToString());
        ProcessTemp.MoveWithRetry(tmp, outPath);
    }

    private static JObject ObjectTreeLodJson(WorldspaceService.WorldspaceInfo info)
    {
        var policy = WorldspaceService.PolicyOf(info);
        var json = new JObject
        {
            ["objectDistancesFo4"] = new JArray(policy.ObjectBoundariesFo4.Select(v => (object)v).ToArray()),
            ["treeDistancesFo4"] = new JArray(policy.TreeBoundariesFo4.Select(v => (object)v).ToArray()),
            ["fadeWidthFo4"] = policy.FadeWidthFo4,
            ["fadeFraction"] = policy.FadeFraction,
            ["hysteresis"] = policy.Hysteresis,
            ["cullBeyondLast"] = policy.CullBeyondLast,
        };
        return json;
    }

    private static void StampParent(JObject manifest, WorldspaceService.WorldspaceInfo info, string manifestFile, Func<string?, string, string> worldspaceDirName)
    {
        if (info.ParentWorldspace != null)
        {
            manifest["parentFlags"] = new JArray(info.ParentFlags ?? Array.Empty<string>());
            manifest["parentManifest"] = $"../{worldspaceDirName(info.ParentEditorId, info.ParentWorldspace)}/{manifestFile}";
            if (info.ParentOffset != null) manifest["parentOffset"] = JArray.FromObject(info.ParentOffset);
        }
        if (info.NoLandscape) manifest["noLandscape"] = true;
    }
}
