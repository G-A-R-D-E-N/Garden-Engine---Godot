using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Worldspace;
using CellStage = OpenCommonwealth.Services.GameDataConversion.Cells.CellStageOrchestrator;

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

        public string? Mo2Root;
        public string? Profile;
        public string? DataFolder;
        public string MeshesDir;
        public string OutDir;
        public readonly List<string> CellIds = new();
        public int Limit = -1;
        public int Threads;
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
        base._Ready();
        OpenCommonwealth.Services.GameDataConversion.ChildGuard.Start(OS.GetCmdlineUserArgs());
        CellCompileMonitor.Start();
        CellCompileMonitor.Emit("[cellcompile] started");
        int exitCode;
        try
        {
            var args = ParseArgs(OS.GetCmdlineUserArgs(), AssetCachePaths.Root, AssetCachePaths.Resolve("cells"));
            OpenCommonwealth.Services.GpakCacheMounts.MountAll(ProjectSettings.GlobalizePath(args.MeshesDir), args.MeshesDir, skip: CellPackLayout.IsCellsPack);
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
        finally
        {
            CellCompileMonitor.Stop();
            TextureService.Shutdown();
        }
        GetTree()?.Quit(exitCode);
    }

    private static readonly Dictionary<string, Func<Args, string[], int, int>> OptionHandlers = new()
    {
        ["--mo2"] = ValueOption("--mo2 is missing its value.", (a, v) => a.Mo2Root = v),
        ["--profile"] = ValueOption("--profile is missing its value.", (a, v) => a.Profile = v),
        ["--data-folder"] = ValueOption("--data-folder is missing its value.", (a, v) => a.DataFolder = v),
        ["--meshes"] = ValueOption("--meshes is missing its value.", (a, v) => a.MeshesDir = v),
        ["--out"] = ValueOption("--out is missing its value.", (a, v) => a.OutDir = v),
        ["--cell"] = ApplyCellOption,
        ["--limit"] = ApplyLimitOption,
        ["--threads"] = ApplyThreadsOption,
        ["--dump-nifs"] = ValueOption("--dump-nifs is missing its value.", (a, v) => a.DumpNifs = v),
        ["--dump-lod"] = FlagOption(a => a.DumpLod = true),
        ["--dump-missing"] = FlagOption(a => a.DumpMissing = true),
        ["--topped-up"] = ValueOption("--topped-up is missing its value.", (a, v) => a.ToppedUp = v),
        ["--exterior"] = FlagOption(a => a.Exterior = true),
        ["--no-room-probes"] = FlagOption(a => a.NoRoomProbes = true),
        ["--no-water"] = FlagOption(a => a.NoWater = true),
        ["--keep-duplicates"] = FlagOption(a => a.KeepDuplicates = true),
        ["--resume"] = FlagOption(a => a.Resume = true),
        ["--interior-light"] = ValueOption("--interior-light is missing its bake folder.", (a, v) => a.InteriorLight = v),
        ["--worldspace"] = ApplyWorldspaceOption,
        ["--center"] = ApplyCenterOption,
        ["--radius"] = ApplyRadiusOption,
    };

    private static Func<Args, string[], int, int> ValueOption(string error, Action<Args, string> apply) =>
        (a, raw, i) =>
        {
            if (HasValue(raw, i))
            {
                apply(a, raw[i + 1]);
                return 1;
            }
            a.ArgError ??= error;
            return 0;
        };

    private static Func<Args, string[], int, int> FlagOption(Action<Args> apply) =>
        (a, raw, i) =>
        {
            apply(a);
            return 0;
        };

    private static int ApplyCellOption(Args a, string[] raw, int i)
    {
        if (HasValue(raw, i) && raw[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } ids)
        {
            a.CellIds.AddRange(ids);
            return 1;
        }
        a.ArgError ??= "--cell expects one or more comma-separated form keys.";
        return 0;
    }

    private static int ApplyLimitOption(Args a, string[] raw, int i)
    {
        if (!HasValue(raw, i))
        {
            a.ArgError ??= "--limit expects an integer.";
            return 0;
        }
        if (int.TryParse(raw[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n))
            a.Limit = n;
        else
            a.ArgError ??= "--limit expects an integer.";
        return 1;
    }

    private static int ApplyThreadsOption(Args a, string[] raw, int i)
    {
        if (!HasValue(raw, i))
        {
            a.ArgError ??= "--threads expects an integer from 1 to 64.";
            return 0;
        }
        if (int.TryParse(raw[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 64)
            a.Threads = n;
        else
            a.ArgError ??= "--threads expects an integer from 1 to 64.";
        return 1;
    }

    private static int ApplyWorldspaceOption(Args a, string[] raw, int i)
    {
        if (HasValue(raw, i) && !string.IsNullOrWhiteSpace(raw[i + 1]))
        {
            a.Worldspace = raw[i + 1];
            a.Exterior = true;
            return 1;
        }
        a.ArgError ??= "--worldspace expects a worldspace name, editor ID or form key.";
        return 0;
    }

    private static int ApplyCenterOption(Args a, string[] raw, int i)
    {
        if (HasValue(raw, i) && raw[i + 1].Split(',') is { Length: 2 } xy
            && int.TryParse(xy[0].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cx)
            && int.TryParse(xy[1].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cy))
        {
            a.CenterX = cx;
            a.CenterY = cy;
            return 1;
        }
        a.ArgError ??= "--center expects x,y, e.g. -20,22.";
        return 0;
    }

    private static int ApplyRadiusOption(Args a, string[] raw, int i)
    {
        if (!HasValue(raw, i))
        {
            a.ArgError ??= "--radius expects a non-negative integer.";
            return 0;
        }
        if (int.TryParse(raw[i + 1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var r) && r >= 0)
            a.Radius = r;
        else
            a.ArgError ??= "--radius expects a non-negative integer.";
        return 1;
    }

    internal static Args ParseArgs(string[] raw, string meshesDir, string outDir)
    {
        var a = new Args(meshesDir, outDir);
        for (int i = 0; i < raw.Length; i++)
        {
            if (OptionHandlers.TryGetValue(raw[i], out var handler))
                i += handler(a, raw, i);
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
        if (!TryLoadEnvironment(args, out _)) return 1;
        if (!TrySelectCellIds(args, out var cellIds, out var dumpTargetBuckets)) return 1;
        if (!string.IsNullOrWhiteSpace(args.DumpNifs))
            return DumpNifList(args, cellIds, dumpTargetBuckets);
        return CompileCells(args, cellIds);
    }

    private static bool TryLoadEnvironment(Args args, out List<string> plugins)
    {
        plugins = [];
        if (!string.IsNullOrWhiteSpace(args.Mo2Root))
        {
            var info = Mo2ProfileLoader.ReadInstanceInfo(args.Mo2Root!);
            var profile = string.IsNullOrWhiteSpace(args.Profile) ? info.Profile : args.Profile!;
            GardenLog.Info($"Loading MO2 profile '{profile}' ({info.GameDataFolder})...");
            try
            {
                (_, plugins) = Mo2ProfileLoader.Load(args.Mo2Root!, profile, info.GameDataFolder,
                    new DirectProgress<(string message, double? percent)>(p => GardenLog.Info($"  {p.message}")));
            }
            catch (Exception ex)
            {
                GardenLog.Error($"Failed to load MO2 profile: {ex.Message}");
                return false;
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
                    return false;
                }
                dataFolder = Path.Combine(root, "Data");
            }
            GardenLog.Info($"Loading vanilla game environment ({dataFolder})...");
            try
            {
                (_, plugins) = GameLoader.BuildEnvironment(
                    new DirectProgress<(string message, double? percent)>(p => GardenLog.Info($"  {p.message}")), dataFolder);
            }
            catch (Exception ex)
            {
                GardenLog.Error($"Failed to load game environment: {ex.Message}");
                return false;
            }
        }
        GardenLog.Info($"Loaded {plugins.Count} plugins.");
        return true;
    }

    private static bool TrySelectCellIds(Args args, out List<string> cellIds, out HashSet<Vector2I>? dumpTargetBuckets)
    {
        cellIds = [];
        dumpTargetBuckets = null;
        if (args.CellIds.Count > 0)
        {
            cellIds = args.CellIds;
            return true;
        }
        var listed = args.Exterior
            ? CellCompiler.ListExteriorCells(msg => GardenLog.Info($"  {msg}"))
            : CellCompiler.ListInteriorCells(msg => GardenLog.Info($"  {msg}"));
        GardenLog.Info($"Found {listed.Count} {(args.Exterior ? "exterior" : "interior")} cell(s) across the load order.");
        var scopedDump = false;
        if (!string.IsNullOrWhiteSpace(args.Worldspace))
        {
            if (!FilterByWorldspace(args, listed, out listed, out scopedDump)) return false;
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
                listed.Where(c => kept.Contains(c.FormKey) && c.GridX is { } && c.GridY is { })
                    .Select(c => WorldGrid.ToBucket(new Vector2I(c.GridX!.Value, c.GridY!.Value))));
        }
        return true;
    }

    private static bool FilterByWorldspace(Args args, List<CellCompiler.CellListing> listed,
        out List<CellCompiler.CellListing> filtered, out bool scopedDump)
    {
        scopedDump = false;
        var wanted = args.Worldspace!.Trim();
        if (!ResolveWorldspaceKey(wanted, out var worldspaceKey))
        {
            GardenLog.Error($"No worldspace matched '{wanted}'. Known: "
                + string.Join(", ", WorldspaceService.ListWorldspaces().Select(w => w.EditorId ?? w.FormKey).OrderBy(x => x)));
            filtered = listed;
            return false;
        }
        filtered = listed.Where(c => string.Equals(c.Worldspace?.FormKey, worldspaceKey.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
        GardenLog.Info($"{filtered.Count} of them are in '{wanted}' (--worldspace).");
        if (filtered.Count == 0)
        {
            GardenLog.Error($"No exterior cell of '{wanted}' was listed.");
            return false;
        }
        return FilterByCenter(args, wanted, ref filtered, out scopedDump);
    }

    private static bool FilterByCenter(Args args, string wanted, ref List<CellCompiler.CellListing> filtered, out bool scopedDump)
    {
        scopedDump = false;
        if (args.CenterX is not { } centerX || args.CenterY is not { } centerY) return true;
        filtered = filtered.Where(c => c.GridX is { } gx && c.GridY is { } gy && Math.Max(Math.Abs(gx - centerX), Math.Abs(gy - centerY)) <= args.Radius).ToList();
        GardenLog.Info($"{filtered.Count} of them are within radius {args.Radius} of ({centerX},{centerY}).");
        if (filtered.Count == 0)
        {
            GardenLog.Error($"No exterior cell of '{wanted}' lies within radius {args.Radius} of ({centerX},{centerY}).");
            return false;
        }
        scopedDump = true;
        return true;
    }

    private static bool ResolveWorldspaceKey(string wanted, out Radicle.Interop.FormKey worldspaceKey)
    {
        if (WorldspaceService.ResolveWorldspace(wanted) is { } resolved) { worldspaceKey = resolved; return true; }
        worldspaceKey = default;
        foreach (var (formKey, _) in WorldspaceService.ListWorldspaces())
        {
            if (!PlayRecordAccess.TryParseFormKey(formKey, out var knownKey)) continue;
            if (string.Equals(WorldspaceService.GetWorldspaceInfo(knownKey).Name, wanted, StringComparison.OrdinalIgnoreCase)) { worldspaceKey = knownKey; return true; }
        }
        return false;
    }

    private static int DumpNifList(Args args, List<string> cellIds, HashSet<Vector2I>? dumpTargetBuckets)
    {
        var nifs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int unreadable = 0;
        foreach (var cellId in cellIds)
        {
            var cell = ReadPlacedCellThroughDoorway(cellId);
            if (cell.Error != null)
            {
                if (!args.DumpMissing) { GardenLog.Error($"Could not read cell {cellId}: {cell.Error}"); return 1; }
                GardenLog.Warn($"Could not read cell {cellId}, so its missing models are not listed: {cell.Error}");
                unreadable++;
                continue;
            }
            if (args.DumpMissing) nifs.UnionWith(CellCompiler.MissingModels(cell.References, args.MeshesDir));
            else foreach (var r in cell.References) AddRefNifs(nifs, r, args.DumpLod);
        }
        AddPersistentWorldspaceNifs(args, nifs, dumpTargetBuckets);
        if (unreadable > 0 && unreadable == cellIds.Count && nifs.Count == 0) return 1;
        var listRecord = Path.Combine(ProjectSettings.GlobalizePath(args.MeshesDir), OpenCommonwealth.Services.GameDataConversion.ConvertCacheProbe.ListProgressFile);
        if (args.DumpMissing && File.Exists(listRecord)) File.Delete(listRecord);
        File.WriteAllLines(ProjectSettings.GlobalizePath(args.DumpNifs!), nifs);
        GardenLog.Info(args.DumpMissing
            ? $"{nifs.Count} model(s) these cells place are not in the mesh cache; listed in {args.DumpNifs}."
            : $"Wrote {nifs.Count} distinct NIF path(s) to {args.DumpNifs}.");
        return 0;
    }

    private static PlacedCell ReadPlacedCellThroughDoorway(string cellId)
    {
        PlacedCell? read = null;
        Exception? failure = null;
        if (PlayRecordAccess.TryReadRecords(records => read = CellService.ReadPlacedCell(cellId, records.Environment), out _, ex => failure = ex))
            return read!;
        return new PlacedCell { Error = failure?.Message ?? "no active record source is available" };
    }

    private static Dictionary<Vector2I, List<PlacedRef>>? PersistentBucketsThroughDoorway(Radicle.Interop.FormKey persistentCell, out string? error)
    {
        Dictionary<Vector2I, List<PlacedRef>>? read = null;
        Exception? failure = null;
        if (PlayRecordAccess.TryReadRecords(records => read = WorldspaceService.GetPersistentRefsByBucket(records.Environment, persistentCell).Buckets, out _, ex => failure = ex))
        {
            error = null;
            return read;
        }
        error = failure?.Message ?? "no active record source is available";
        return null;
    }

    private static void AddPersistentWorldspaceNifs(Args args, SortedSet<string> nifs, HashSet<Vector2I>? dumpTargetBuckets)
    {
        if (args.CellIds.Count != 0 || string.IsNullOrWhiteSpace(args.Worldspace)) return;
        var wanted = args.Worldspace!.Trim();
        if (!ResolveWorldspaceKey(wanted, out var wsFk))
        {
            GardenLog.Warn($"Could not resolve worldspace '{wanted}' for persistent NIF dump; persistent NIFs omitted from dump.");
            return;
        }
        var (_, topCell) = WorldspaceService.ListExteriorCells(wsFk);
        if (topCell is not { } persistentCell) return;
        if (PersistentBucketsThroughDoorway(persistentCell, out var readError) is not { } buckets)
        {
            GardenLog.Warn($"Could not read persistent references for worldspace '{wanted}' ({persistentCell}): {readError}; persistent NIFs omitted from dump.");
            return;
        }
        foreach (var kv in buckets)
        {
            if (dumpTargetBuckets != null && !dumpTargetBuckets.Contains(kv.Key)) continue;
            foreach (var r in kv.Value) AddRefNifs(nifs, r, args.DumpLod);
        }
    }

    private static int CompileCells(Args args, List<string> cellIds)
    {
        var rootAbs = ProjectSettings.GlobalizePath(args.MeshesDir);
        var cellsAbs = ProjectSettings.GlobalizePath(args.OutDir);
        var packed = CellPackLayout.IsDefaultFolder(rootAbs, cellsAbs);
        using var writer = CellStage.LockWriter(cellsAbs);
        if (writer == null)
        {
            GardenLog.Error($"Another cells run is writing {cellsAbs}.");
            return 1;
        }
        if (packed && !CellPack.Unpack(args.MeshesDir, rootAbs)) return 1;
        if (!TryBuildSharedAssets(args, out var outDirAbs, out var shared, out var dedupe)) return 1;
        var target = new CompileRunTarget(args, cellIds, shared, outDirAbs);
        if (!TryCompileAllCells(target, out var outcome)) return 3;
        ReportCompileOutcome(target, dedupe, outcome);
        bool completeAll = outcome.Failed == 0 && !args.Exterior && args.CellIds.Count == 0 && args.Limit < 0;
        if (completeAll) CellPackLayout.WriteCompletedFormatStamp(outDirAbs);
        if (packed && !CellPack.Pack(args.MeshesDir, rootAbs))
        {
            if (completeAll) CellPackLayout.ClearCompletedFormatStamp(outDirAbs);
            return 1;
        }
        outcome.RecordFinished!();
        return outcome.Failed > 0 ? 1 : 0;
    }

    private static bool TryBuildSharedAssets(Args args, out string outDirAbs, out SharedAssets shared, out PlacementDedupe? dedupe)
    {
        shared = null!;
        dedupe = null;
        CellCompileMonitor.Phase("setup");
        outDirAbs = ProjectSettings.GlobalizePath(args.OutDir);
        Directory.CreateDirectory(outDirAbs);
        CompiledCellFormat.RequireScriptResource(OpenCommonwealth.Services.Lighting.CellLightWriter.CellLightSetScript,
            "CellLightSet", res => File.Exists(ProjectSettings.GlobalizePath(res)));
        if (!args.NoWater)
            CompiledCellFormat.RequireScriptResource(CellCompiler.WaterInteriorScript,
                "WaterInterior", res => File.Exists(ProjectSettings.GlobalizePath(res)));
        var interiorLight = string.IsNullOrWhiteSpace(args.InteriorLight)
            ? null
            : OpenCommonwealth.Services.Lighting.InteriorLight.InteriorPortals.Load(ProjectSettings.GlobalizePath(args.InteriorLight!));
        if (interiorLight != null) GardenLog.Info($"Interior light bake: {interiorLight.Count} interior(s) from {args.InteriorLight}.");
        if (!args.KeepDuplicates
            && !PlayRecordAccess.TryReadRecords(records => PlacementDedupe.Load(records), out dedupe,
                ex => GardenLog.Error($"Failed to load placement dedupe records: {ex.Message}")))
        {
            GardenLog.Error("Failed to load placement dedupe records: no active record source is available.");
            return false;
        }
        GardenLog.Info(dedupe == null ? "Exact-duplicate placements kept (--keep-duplicates)."
            : $"Exact-duplicate placements: rule {DuplicatePlacements.RuleVersion}, {dedupe.LinkTargetSummary}.");
        shared = new SharedAssets(args.OutDir, outDirAbs) { RoomProbes = !args.NoRoomProbes, Water = !args.NoWater, InteriorBakes = interiorLight, Dedupe = dedupe };
        return true;
    }

    private static bool CanResumeCells(string progressRoot, string fingerprint, string optionsKey) =>
        fingerprint.Length > 0
        && OpenCommonwealth.Services.GameDataConversion.StageProgress.Read(progressRoot, "cells") is { } prior
        && prior.Fingerprint == fingerprint
        && CellStage.OptionsAllowResume(progressRoot, optionsKey);

    private static bool TryCompileAllCells(CompileRunTarget target, out CompileBatchOutcome outcome)
    {
        outcome = default;
        var counts = new int[3];
        var args = target.Args;
        var cellIds = target.CellIds;
        var rootAbs = ProjectSettings.GlobalizePath(args.MeshesDir);
        var source = GameDataSource.Resolve(args.Mo2Root, args.Profile, args.DataFolder, ToolPaths.Fallout4Root);
        var fingerprint = OpenCommonwealth.Services.GameDataConversion.ConvertFingerprint.Records(source) ?? "";
        var progressRoot = CellStage.ProgressRoot(rootAbs, target.OutDirAbs);
        var optionsKey = CellStage.OptionsKey(args.NoWater, args.NoRoomProbes, args.KeepDuplicates, args.InteriorLight,
            GameLoader.ActiveVfsConfig().IniArchives)
            + CellStage.FixtureShellsKey(ProjectSettings.GlobalizePath("res://"));
        var sameCells = CanResumeCells(progressRoot, fingerprint, optionsKey);
        if (args.Resume && !sameCells) GardenLog.Info("No cell progress record for this load order and these options; recompiling every cell.");
        var keepResume = args.Resume && sameCells;
        if (!keepResume) OpenCommonwealth.Services.GameDataConversion.StageProgress.Reset(progressRoot, "cells");
        var resume = new CellResume(target.OutDirAbs, keepResume);
        var scope = args.Exterior || args.CellIds.Count > 0 || args.Limit >= 0 ? "partial" : "all";
        var progress = new CompileProgressScope(progressRoot, resume, scope, fingerprint);
        void WriteProgress(bool running, string note = "") => OpenCommonwealth.Services.GameDataConversion.StageProgress.Write(progressRoot, "cells",
            new OpenCommonwealth.Services.GameDataConversion.StageProgressData(resume.DoneCount, cellIds.Count, counts[2], running) { Scope = scope, Note = note, Fingerprint = fingerprint });
        WriteProgress(true);
        if (!keepResume) CellStage.StampOptions(progressRoot, optionsKey);
        var toppedUp = !string.IsNullOrWhiteSpace(args.ToppedUp)
            && OpenCommonwealth.Services.GameDataConversion.ConvertCacheProbe.ListRunFinished(rootAbs, ProjectSettings.GlobalizePath(args.ToppedUp!));
        CellHoles holes;
        try
        {
            Func<string, bool> arrived = scene => ResourceLoader.Exists(scene) || Godot.FileAccess.FileExists(Path.ChangeExtension(scene, ".none"));
            holes = WorldspaceBatchBridge.IsAvailable()
                ? CompileCellsBatch(new InteriorBatchState(target, resume, progress, args.Resume ? args.Limit : -1, toppedUp, arrived, counts))
                : resume.CompileEach(cellIds, args.Resume ? args.Limit : -1, toppedUp, arrived,
                    (i, cellId) => CompileOneCell(target, i, cellId, counts),
                    (i, cellId) => AfterCompiledCell(progress, cellIds.Count, counts[2], i, cellId));
        }
        catch (CellCompileAbortedException ex)
        {
            GardenLog.Error(ex.Message);
            CellCompileMonitor.Stop();
            outcome = new CompileBatchOutcome(null!, resume, counts[0], counts[1], counts[2], null);
            return false;
        }
        CellCompileMonitor.Stop();
        outcome = new CompileBatchOutcome(holes, resume, counts[0], counts[1], counts[2],
            () => WriteProgress(false, counts[2] == 0 && resume.Settled > 0 ? $"{resume.Settled} cell(s) keep their holes" : ""));
        return true;
    }

    private sealed class InteriorBatchState(
        CompileRunTarget target,
        CellResume resume,
        CompileProgressScope progress,
        int limit,
        bool toppedUp,
        Func<string, bool> arrived,
        int[] counts)
    {
        public CompileRunTarget Target { get; } = target;
        public CellResume Resume { get; } = resume;
        public CompileProgressScope Progress { get; } = progress;
        public int Limit { get; } = limit;
        public bool ToppedUp { get; } = toppedUp;
        public Func<string, bool> Arrived { get; } = arrived;
        public int[] Counts { get; } = counts;
        public CellHoles Run { get; } = new();
        public List<CellCompiler.PreparedInteriorCell> Pending { get; } = new(WorldspaceBatchBridge.DefaultChunkSize);
        public List<WorldspaceCellBatchEntry> Entries { get; } = new(WorldspaceBatchBridge.DefaultChunkSize);
        public HashSet<string> ReservedStems { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static CellHoles CompileCellsBatch(InteriorBatchState state)
    {
        var target = state.Target;
        int attempted = 0;

        for (int i = 0; i < target.CellIds.Count; i++)
        {
            var cellId = target.CellIds[i];
            if (state.Resume.Done(cellId)) continue;
            if (state.Resume.StillMissingTheSame(cellId, state.Arrived))
            {
                state.Resume.RecordSkippedSameMissing(state.ToppedUp);
                continue;
            }
            if (state.Limit >= 0 && attempted >= state.Limit) break;
            attempted++;

            GardenLog.Info($"[{i + 1}/{target.CellIds.Count}] {cellId}");
            CellCompileMonitor.Phase($"cell {i + 1}/{target.CellIds.Count} {cellId}");
            try
            {
                var prepared = PrepareOneThroughDoorway(cellId, target.Args, target.OutDirAbs, target.Shared, state.ReservedStems);
                if (prepared == null)
                {
                    state.Counts[1]++;
                    RecordResumeCell(state.Resume, state.Run, cellId, target.Shared.LastCellHoles, state.ToppedUp);
                }
                else
                {
                    state.Pending.Add(prepared);
                    state.Entries.Add(prepared.Entry);
                }
            }
            catch (Exception ex) when (ex is not CellCompileAbortedException)
            {
                GardenLog.Error($"FAILED {cellId}: {ex}");
                state.Counts[2]++;
            }

            if (state.Pending.Count >= WorldspaceBatchBridge.DefaultChunkSize)
                FlushInteriorBatch(state, i);
        }

        if (state.Pending.Count > 0)
            FlushInteriorBatch(state, target.CellIds.Count - 1);
        return state.Run;
    }

    private static void FlushInteriorBatch(InteriorBatchState state, int lastIndex)
    {
        var target = state.Target;
        CellCompileMonitor.Phase($"batch-write-interiors {state.Pending.Count}");
        WorldspaceCellBatchResult batchResult;
        try
        {
            batchResult = WorldspaceBatchBridge.BakeBatch(target.OutDirAbs, state.Entries, target.Args.Threads, overwrite: true, chunkSize: state.Pending.Count);
        }
        catch (Exception ex) when (ex is not CellCompileAbortedException and not OperationCanceledException)
        {
            batchResult = new WorldspaceCellBatchResult(
                0, 0, state.Pending.Count, 0, 0, Array.Empty<string>(),
                [new WorldspaceCellBatchError(string.Empty, ex.ToString())]);
        }
        var errorLookup = WorldspaceBatchBridge.CreateErrorLookup(batchResult);

        foreach (var p in state.Pending)
        {
            if (errorLookup.ErrorFor(p.FileName) is { } batchError)
            {
                GardenLog.Error($"FAILED {p.CellId}: {batchError}");
                state.Counts[2]++;
                continue;
            }
            try
            {
                FinalizePreparedThroughDoorway(p, target.Args, target.OutDirAbs, target.Shared);
                state.Counts[0]++;
                RecordResumeCell(state.Resume, state.Run, p.CellId, p.Holes, state.ToppedUp);
            }
            catch (Exception ex) when (ex is not CellCompileAbortedException)
            {
                GardenLog.Error($"FAILED {p.CellId}: {ex}");
                state.Counts[2]++;
            }
        }

        string lastCellId = state.Pending[^1].CellId;
        state.Pending.Clear();
        state.Entries.Clear();
        state.ReservedStems.Clear();
        AfterCompiledCell(state.Progress, target.CellIds.Count, state.Counts[2], lastIndex, lastCellId);
    }

    private static void RecordResumeCell(CellResume resume, CellHoles run, string cellId, CellHoles? holes, bool toppedUp)
    {
        if (holes == null) return;
        run.Add(holes);
        resume.RecordSafe(cellId, holes, toppedUp);
    }

    private static CellCompiler.PreparedInteriorCell? PrepareOneThroughDoorway(
        string cellId,
        Args args,
        string outDirAbs,
        SharedAssets shared,
        ISet<string>? reservedStems = null)
    {
        CellCompiler.PreparedInteriorCell? result = null;
        Exception? failure = null;
        if (!PlayRecordAccess.TryReadRecords(
                records => result = CellCompiler.PrepareOne(
                    cellId,
                    new CellCompiler.CompileOptions(records, args.MeshesDir, args.OutDir, outDirAbs, shared, msg => GardenLog.Info(msg)),
                    reservedStems),
                out _,
                ex => failure = ex))
        {
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("no active record source is available");
        }
        return result;
    }

    private static void FinalizePreparedThroughDoorway(CellCompiler.PreparedInteriorCell prepared, Args args, string outDirAbs, SharedAssets shared)
    {
        Exception? failure = null;
        if (!PlayRecordAccess.TryReadRecords(
                records => CellCompiler.FinalizePrepared(
                    prepared,
                    new CellCompiler.CompileOptions(records, args.MeshesDir, args.OutDir, outDirAbs, shared, msg => GardenLog.Info(msg)),
                    Visibility.RoomLeakBaker.TryStamp),
                out _,
                ex => failure = ex))
        {
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("no active record source is available");
        }
    }

    private static string? CompileOneThroughDoorway(string cellId, Args args, string outDirAbs, SharedAssets shared)
    {
        string? result = null;
        Exception? failure = null;
        if (!PlayRecordAccess.TryReadRecords(
                records => result = CellCompiler.CompileOne(
                    cellId,
                    new CellCompiler.CompileOptions(records, args.MeshesDir, args.OutDir, outDirAbs, shared, msg => GardenLog.Info(msg)),
                    Visibility.RoomLeakBaker.TryStamp),
                out _,
                ex => failure = ex))
        {
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("no active record source is available");
        }
        return result;
    }

    private static CellHoles? CompileOneCell(CompileRunTarget target, int i, string cellId, int[] counts)
    {
        GardenLog.Info($"[{i + 1}/{target.CellIds.Count}] {cellId}");
        try
        {
            CellCompileMonitor.Phase($"cell {i + 1}/{target.CellIds.Count} {cellId}");
            if (CompileOneThroughDoorway(cellId, target.Args, target.OutDirAbs, target.Shared) != null)
                counts[0]++;
            else
                counts[1]++;
            return target.Shared.LastCellHoles;
        }
        catch (Exception ex) when (ex is not CellCompileAbortedException)
        {
            GardenLog.Error($"FAILED {cellId}: {ex}");
            counts[2]++;
            return null;
        }
    }

    private static void AfterCompiledCell(CompileProgressScope progress, int totalCells, int failed, int i, string cellId)
    {
        try
        {
            OpenCommonwealth.Services.GameDataConversion.StageProgress.Write(progress.Root, "cells",
                new OpenCommonwealth.Services.GameDataConversion.StageProgressData(progress.Resume.DoneCount, totalCells, failed, true) { Scope = progress.Scope, Fingerprint = progress.Fingerprint });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"Could not write the cell progress record after {cellId}: {ex.Message}");
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        CellCompileMonitor.Emit($"[cellcompile] cell {i + 1}/{totalCells} {cellId} done, workingset={CellCompileMonitor.WorkingSetBytes() >> 20} MB");
    }

    private static void ReportCompileOutcome(CompileRunTarget target, PlacementDedupe? dedupe, CompileBatchOutcome outcome)
    {
        if (dedupe != null)
        {
            dedupe.WriteReport(target.OutDirAbs, merge: true);
            GardenLog.Info($"Exact duplicates left out: {dedupe.Report.Rows.Count} in {dedupe.Report.Examined.Count} cell(s) (listed in {PlacementDedupe.ReportFile}).");
        }
        else PlacementDedupe.WriteOff(target.OutDirAbs);
        GardenLog.Info($"Interior enable state: {target.Shared.StartDisabled} reference(s) start disabled, " +
                 $"{target.Shared.EnableUnresolved} enable parent(s) not found (link ignored).");
        GardenLog.Info($"Fixture shells: {target.Shared.FixtureCounts}.");
        GardenLog.Info(outcome.Holes.SummaryLine);
        if (outcome.Resume.LeftAsTheyAre > 0)
            GardenLog.Info($"{outcome.Resume.LeftAsTheyAre} cell(s) left as they are: the models they were built without are still missing.");
        if (outcome.Resume.NotRecorded > 0)
            GardenLog.Warn($"{outcome.Resume.NotRecorded} compiled cell(s) could not be written to the resume lists and are compiled again on the next run.");
        if (outcome.Resume.Settled > 0)
            GardenLog.Warn($"{outcome.Resume.Settled} cell(s) keep their holes: the converter was given their missing models and could not make them. " +
                           "They count as finished until Cells is run with Force or the load order changes.");
        GardenLog.Info($"Done. Compiled {outcome.Compiled}, empty/errored {outcome.Empty}, failed {outcome.Failed}.");
    }

    private readonly record struct CompileRunTarget(Args Args, List<string> CellIds, SharedAssets Shared, string OutDirAbs);
    private readonly record struct CompileProgressScope(string Root, CellResume Resume, string Scope, string Fingerprint);
    private readonly record struct CompileBatchOutcome(CellHoles Holes, CellResume Resume, int Compiled, int Empty, int Failed, Action? RecordFinished);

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
