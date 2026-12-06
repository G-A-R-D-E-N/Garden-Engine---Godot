using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Worldspace;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

public partial class CellCompilerMain : Node
{
    internal sealed class Args
    {
        public Args(string meshesDir, string outDir)
        {
            MeshesDir = meshesDir;
            OutDir = outDir;
        }

        public string? Mo2Path;
        public string? Profile;
        public string? DataFolder;
        public string MeshesDir;
        public string OutDir;
        public readonly List<string> CellIds = new();
        public int Limit = -1;
        public bool Resume;
        public string? DumpNifs;
        public bool DumpLod;
        public bool DumpMissing;
        public string? ToppedUp;
        public bool Exterior;
        public string? Worldspace;
        public int? CenterX;
        public int? CenterY;
        public int Radius = -1;
        public bool NoRoomProbes;
        public bool NoWater;
        public bool KeepDuplicates;
        public string? InteriorLight;
        public string? ArgError;
    }

    public override void _Ready()
    {
        OpenCommonwealth.Services.GameDataConversion.ChildGuard.Start(OS.GetCmdlineUserArgs());
        CellCompileMonitor.Start();
        CellCompileMonitor.Emit("[cellcompile] started");
        int exitCode;
        try
        {
            var args = ParseArgs(OS.GetCmdlineUserArgs(), AssetCachePaths.Root, AssetCachePaths.Resolve("cells"));
            exitCode = Run(args);
        }
        catch (CellCompileAbortedException ex)
        {
            GardenLog.Error(ex.Message);
            exitCode = 3;
        }
        catch (Exception ex)
        {
            GardenLog.Error($"Unhandled exception: {ex}");
            exitCode = 1;
        }
        CellCompileMonitor.Stop();
        GetTree().Quit(exitCode);
    }

    internal static Args ParseArgs(string[] raw, string meshesDir, string outDir)
    {
        var a = new Args(meshesDir, outDir);
        for (int i = 0; i < raw.Length; i++)
        {
            switch (raw[i])
            {
                case "--mo2": if (HasValue(raw, i)) a.Mo2Path = raw[++i]; else a.ArgError ??= "--mo2 is missing its value."; break;
                case "--profile": if (HasValue(raw, i)) a.Profile = raw[++i]; else a.ArgError ??= "--profile is missing its value."; break;
                case "--data-folder": if (HasValue(raw, i)) a.DataFolder = raw[++i]; else a.ArgError ??= "--data-folder is missing its value."; break;
                case "--meshes": if (HasValue(raw, i)) a.MeshesDir = raw[++i]; else a.ArgError ??= "--meshes is missing its value."; break;
                case "--out": if (HasValue(raw, i)) a.OutDir = raw[++i]; else a.ArgError ??= "--out is missing its value."; break;
                case "--cell":
                    if (HasValue(raw, i) && raw[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } ids)
                    {
                        a.CellIds.AddRange(ids);
                        i++;
                    }
                    else a.ArgError ??= "--cell expects one or more comma-separated form keys.";
                    break;
                case "--limit": if (HasValue(raw, i) && int.TryParse(raw[++i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)) a.Limit = n; else a.ArgError ??= "--limit expects an integer."; break;
                case "--dump-nifs": if (HasValue(raw, i)) a.DumpNifs = raw[++i]; else a.ArgError ??= "--dump-nifs is missing its value."; break;
                case "--dump-lod": a.DumpLod = true; break;
                case "--dump-missing": a.DumpMissing = true; break;
                case "--topped-up": if (HasValue(raw, i)) a.ToppedUp = raw[++i]; else a.ArgError ??= "--topped-up is missing its value."; break;
                case "--exterior": a.Exterior = true; break;
                case "--no-room-probes": a.NoRoomProbes = true; break;
                case "--no-water": a.NoWater = true; break;
                case "--keep-duplicates": a.KeepDuplicates = true; break;
                case "--resume": a.Resume = true; break;
                case "--interior-light": if (HasValue(raw, i)) a.InteriorLight = raw[++i]; else a.ArgError ??= "--interior-light is missing its bake folder."; break;
                case "--worldspace":
                    if (HasValue(raw, i) && !string.IsNullOrWhiteSpace(raw[i + 1])) { a.Worldspace = raw[++i]; a.Exterior = true; }
                    else a.ArgError ??= "--worldspace expects a worldspace name, editor ID or form key.";
                    break;
                case "--center":
                    if (HasValue(raw, i) && raw[i + 1].Split(',') is { Length: 2 } xy
                        && int.TryParse(xy[0].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cx)
                        && int.TryParse(xy[1].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cy))
                    {
                        a.CenterX = cx;
                        a.CenterY = cy;
                        i++;
                    }
                    else a.ArgError ??= "--center expects x,y, e.g. -20,22.";
                    break;
                case "--radius": if (HasValue(raw, i) && int.TryParse(raw[++i], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var r) && r >= 0) a.Radius = r; else a.ArgError ??= "--radius expects a non-negative integer."; break;
            }
        }
        if ((a.CenterX.HasValue != (a.Radius >= 0)) || (a.CenterX.HasValue && string.IsNullOrWhiteSpace(a.Worldspace)))
            a.ArgError ??= "--center and --radius go together and need --worldspace.";
        return a;
    }

    private static void AddLod(SortedSet<string> nifs, string[]? lodMeshes)
    {
        if (lodMeshes == null) return;
        foreach (var nif in lodMeshes)
            if (nif is { Length: > 0 }) nifs.Add(nif);
    }
    private static bool HasValue(string[] raw, int i) => i + 1 < raw.Length && !raw[i + 1].StartsWith("--", StringComparison.Ordinal);

    private int Run(Args args)
    {
        if (args.ArgError != null)
        {
            GardenLog.Error(args.ArgError);
            return 1;
        }
        CellCompileMonitor.Phase("load-environment");
        dynamic env;
        List<string> plugins;

        if (!string.IsNullOrWhiteSpace(args.Mo2Path))
        {
            var info = Mo2ProfileLoader.ReadInstanceInfo(args.Mo2Path!);
            var profile = string.IsNullOrWhiteSpace(args.Profile) ? info.Profile : args.Profile!;
            GardenLog.Info($"Loading MO2 profile '{profile}' ({info.GameDataFolder})...");
            try
            {
                (env, plugins) = Mo2ProfileLoader.Load(args.Mo2Path!, profile, info.GameDataFolder,
                    new Progress<(string message, double? percent)>(p => GardenLog.Info($"  {p.message}")));
            }
            catch (Exception ex)
            {
                GardenLog.Error($"Failed to load MO2 profile: {ex.Message}");
                return 1;
            }
        }
        else
        {
            var dataFolder = args.DataFolder;
            if (string.IsNullOrWhiteSpace(dataFolder))
            {
                var root = ToolPaths.Fallout4Root();
                if (root == null)
                {
                    GardenLog.Error("Could not find a Fallout 4 install (checked the registry and common Steam library " +
                                "locations). Pass --data-folder \"<path>\\Data\" explicitly.");
                    return 1;
                }
                dataFolder = Path.Combine(root, "Data");
            }
            GardenLog.Info($"Loading vanilla game environment ({dataFolder})...");
            try
            {
                (env, plugins) = GameLoader.BuildEnvironment(
                    new Progress<(string message, double? percent)>(p => GardenLog.Info($"  {p.message}")), dataFolder);
            }
            catch (Exception ex)
            {
                GardenLog.Error($"Failed to load game environment: {ex.Message}");
                return 1;
            }
        }
        GardenLog.Info($"Loaded {plugins.Count} plugins.");
        RadicleEnvironment envObj = env;

        List<string> cellIds;
        HashSet<Vector2I>? dumpTargetBuckets = null;
        bool scopedDump = false;
        if (args.CellIds.Count > 0)
        {
            cellIds = args.CellIds;
        }
        else
        {
            var listed = args.Exterior
                ? CellCompiler.ListExteriorCells(msg => GardenLog.Info($"  {msg}"))
                : CellCompiler.ListInteriorCells(msg => GardenLog.Info($"  {msg}"));
            GardenLog.Info($"Found {listed.Count} {(args.Exterior ? "exterior" : "interior")} cell(s) across the load order.");
            if (!string.IsNullOrWhiteSpace(args.Worldspace))
            {
                var wanted = args.Worldspace!.Trim();
                var all = listed;
                listed = listed.Where(c => c.Worldspace != null
                    && (string.Equals(c.Worldspace.Name, wanted, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Worldspace.EditorId, wanted, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Worldspace.FormKey, wanted, StringComparison.OrdinalIgnoreCase))).ToList();
                GardenLog.Info($"{listed.Count} of them are in '{wanted}' (--worldspace).");
                if (listed.Count == 0)
                {
                    GardenLog.Error($"No worldspace matched '{wanted}'. Known: "
                        + string.Join(", ", all.Where(c => c.Worldspace != null)
                            .Select(c => c.Worldspace!.Label).Distinct().OrderBy(x => x)));
                    return 1;
                }
                if (args.CenterX is { } centerX && args.CenterY is { } centerY)
                {
                    listed = listed.Where(c => c.GridX is { } gx && c.GridY is { } gy
                        && Math.Max(Math.Abs(gx - centerX), Math.Abs(gy - centerY)) <= args.Radius).ToList();
                    GardenLog.Info($"{listed.Count} of them are within radius {args.Radius} of ({centerX},{centerY}).");
                    if (listed.Count == 0)
                    {
                        GardenLog.Error($"No exterior cell of '{wanted}' lies within radius {args.Radius} of ({centerX},{centerY}).");
                        return 1;
                    }
                    scopedDump = true;
                }
            }
            cellIds = listed.Select(c => c.FormKey).ToList();
            if (!args.Resume && args.Limit >= 0 && cellIds.Count > args.Limit)
            {
                GardenLog.Info($"Capping this run to the first {args.Limit} (--limit).");
                cellIds = cellIds.Take(args.Limit).ToList();
                scopedDump = true;
            }
            if (scopedDump)
            {
                var kept = cellIds.ToHashSet();
                dumpTargetBuckets = new HashSet<Vector2I>(
                    listed.Where(c => kept.Contains(c.FormKey) && c.GridX.HasValue && c.GridY.HasValue)
                        .Select(c => WorldGrid.ToBucket(new Vector2I(c.GridX!.Value, c.GridY!.Value))));
            }
        }

        if (!string.IsNullOrWhiteSpace(args.DumpNifs))
        {
            var nifs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cellId in cellIds)
            {
                var cell = CellService.ReadPlacedCell(cellId, envObj);
                if (cell.Error != null && args.DumpMissing)
                {
                    GardenLog.Warn($"Could not read cell {cellId}, so its missing models are not listed: {cell.Error}");
                    continue;
                }
                if (cell.Error != null)
                {
                    GardenLog.Error($"Could not read cell {cellId}: {cell.Error}");
                    return 1;
                }
                if (args.DumpMissing) nifs.UnionWith(CellCompiler.MissingModels(cell.References, args.MeshesDir));
                else foreach (var r in cell.References) AddRefNifs(nifs, r, args.DumpLod);
            }
            if (args.CellIds.Count == 0 && !string.IsNullOrWhiteSpace(args.Worldspace)
                && WorldspaceService.ResolveWorldspace(args.Worldspace!) is { } wsFk)
            {
                var (_, topCell) = WorldspaceService.ListExteriorCells(wsFk);
                if (topCell is { } persistentCell)
                {
                    var (_, buckets) = WorldspaceService.GetPersistentRefsByBucket(envObj, persistentCell);
                    foreach (var kv in buckets)
                    {
                        if (dumpTargetBuckets != null && !dumpTargetBuckets.Contains(kv.Key)) continue;
                        foreach (var r in kv.Value) AddRefNifs(nifs, r, args.DumpLod);
                    }
                }
            }
            var listRecord = Path.Combine(ProjectSettings.GlobalizePath(args.MeshesDir), OpenCommonwealth.Services.GameDataConversion.ConvertCacheProbe.ListProgressFile);
            if (args.DumpMissing && File.Exists(listRecord)) File.Delete(listRecord);
            File.WriteAllLines(ProjectSettings.GlobalizePath(args.DumpNifs!), nifs);
            GardenLog.Info(args.DumpMissing
                ? $"{nifs.Count} model(s) these cells place are not in the mesh cache; listed in {args.DumpNifs}."
                : $"Wrote {nifs.Count} distinct NIF path(s) to {args.DumpNifs}.");
            return 0;
        }

        CellCompileMonitor.Phase("setup");
        var outDirAbs = ProjectSettings.GlobalizePath(args.OutDir);
        AssetCachePaths.EnsureGdIgnore(outDirAbs);

        var interiorLight = string.IsNullOrWhiteSpace(args.InteriorLight)
            ? null
            : OpenCommonwealth.Services.Lighting.InteriorLight.InteriorPortals.Load(ProjectSettings.GlobalizePath(args.InteriorLight!));
        if (interiorLight != null) GardenLog.Info($"Interior light bake: {interiorLight.Count} interior(s) from {args.InteriorLight}.");
        var dedupe = args.KeepDuplicates ? null : PlacementDedupe.Load(GameLoader.Records);
        GardenLog.Info(dedupe == null ? "Exact-duplicate placements kept (--keep-duplicates)."
            : $"Exact-duplicate placements: rule {DuplicatePlacements.RuleVersion}, {dedupe.LinkTargetSummary}.");
        var shared = new SharedAssets(args.OutDir, outDirAbs) { RoomProbes = !args.NoRoomProbes, Water = !args.NoWater, InteriorLight = interiorLight, Dedupe = dedupe };

        int compiled = 0, empty = 0, failed = 0;
        var rootAbs = ProjectSettings.GlobalizePath(args.MeshesDir);
        var fingerprint = OpenCommonwealth.Services.GameDataConversion.ConvertFingerprint.Records(
            GameDataSource.Resolve(args.Mo2Path, args.Profile, args.DataFolder, ToolPaths.Fallout4Root)) ?? "";
        // Invariant: a resume keeps the done list only when the previous run recorded this non-empty load order fingerprint.
        var sameLoadOrder = fingerprint.Length > 0
            && OpenCommonwealth.Services.GameDataConversion.StageProgress.Read(rootAbs, "cells") is { } prior
            && prior.Fingerprint == fingerprint;
        if (args.Resume && !sameLoadOrder) GardenLog.Info("No cell progress record for this load order; recompiling every cell.");
        var resume = new CellResume(outDirAbs, args.Resume && sameLoadOrder);
        var scope = args.CellIds.Count > 0 || args.Limit >= 0 ? "partial" : "all";
        void Progress(bool running, string note = "") => OpenCommonwealth.Services.GameDataConversion.StageProgress.Write(rootAbs, "cells",
            new OpenCommonwealth.Services.GameDataConversion.StageProgressData(resume.DoneCount, cellIds.Count, failed, running, scope, note, fingerprint));
        Progress(true);
        var toppedUp = !string.IsNullOrWhiteSpace(args.ToppedUp)
            && OpenCommonwealth.Services.GameDataConversion.ConvertCacheProbe.ListRunFinished(rootAbs, ProjectSettings.GlobalizePath(args.ToppedUp!));
        CellHoles holes;
        try
        {
            holes = resume.CompileEach(cellIds, args.Resume ? args.Limit : -1, toppedUp,
                scene => ResourceLoader.Exists(scene) || Godot.FileAccess.FileExists(Path.ChangeExtension(scene, ".none")),
                (i, cellId) =>
                {
                    GardenLog.Info($"[{i + 1}/{cellIds.Count}] {cellId}");
                    try
                    {
                        CellCompileMonitor.Phase($"cell {i + 1}/{cellIds.Count} {cellId}");
                        if (CellCompiler.CompileOne(cellId, envObj, args.MeshesDir, args.OutDir, outDirAbs, shared, Visibility.RoomLeakBaker.TryStamp, msg => GardenLog.Info(msg)) != null)
                            compiled++;
                        else
                            empty++;
                        return shared.LastCellHoles;
                    }
                    catch (Exception ex) when (ex is not CellCompileAbortedException)
                    {
                        GardenLog.Error($"FAILED {cellId}: {ex}");
                        failed++;
                        return null;
                    }
                },
                (i, cellId) =>
                {
                    try { Progress(true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        GardenLog.Warn($"Could not write the cell progress record after {cellId}: {ex.Message}");
                    }
                    GC.Collect(2, GCCollectionMode.Forced, blocking: true);
                    CellCompileMonitor.Emit($"[cellcompile] cell {i + 1}/{cellIds.Count} {cellId} done, workingset={CellCompileMonitor.WorkingSetBytes() >> 20} MB");
                });
        }
        catch (CellCompileAbortedException ex)
        {
            GardenLog.Error(ex.Message);
            CellCompileMonitor.Stop();
            return 3;
        }
        CellCompileMonitor.Stop();
        Progress(false, failed == 0 && resume.Settled > 0 ? $"{resume.Settled} cell(s) keep their holes" : "");

        if (dedupe != null)
        {
            dedupe.WriteReport(outDirAbs, merge: true);
            GardenLog.Info($"Exact duplicates left out: {dedupe.Report.Rows.Count} in {dedupe.Report.Examined.Count} cell(s) (listed in {PlacementDedupe.ReportFile}).");
        }
        else PlacementDedupe.WriteOff(outDirAbs);
        GardenLog.Info($"Interior enable state: {shared.StartDisabled} reference(s) start disabled, " +
                 $"{shared.EnableUnresolved} enable parent(s) not found (link ignored).");
        GardenLog.Info($"Fixture shells: {shared.FixtureCounts}.");
        GardenLog.Info(holes.SummaryLine);
        if (resume.LeftAsTheyAre > 0)
            GardenLog.Info($"{resume.LeftAsTheyAre} cell(s) left as they are: the models they were built without are still missing.");
        if (resume.NotRecorded > 0)
            GardenLog.Warn($"{resume.NotRecorded} compiled cell(s) could not be written to the resume lists and are compiled again on the next run.");
        if (resume.Settled > 0)
            GardenLog.Warn($"{resume.Settled} cell(s) keep their holes: the converter was given their missing models and could not make them. " +
                           "They count as finished until Cells is run with Force or the load order changes.");
        GardenLog.Info($"Done. Compiled {compiled}, empty/errored {empty}, failed {failed}.");
        return failed > 0 ? 1 : 0;
    }

    private static void AddRefNifs(SortedSet<string> nifs, PlacedRef r, bool dumpLod)
    {
        if (!string.IsNullOrWhiteSpace(r.ModelPath)) nifs.Add(r.ModelPath!);
        if (dumpLod) AddLod(nifs, r.LodMeshes);
        foreach (var p in r.ScolParts ?? [])
        {
            if (!string.IsNullOrWhiteSpace(p.ModelPath)) nifs.Add(p.ModelPath);
            if (dumpLod) AddLod(nifs, p.LodMeshes);
        }
    }
}
