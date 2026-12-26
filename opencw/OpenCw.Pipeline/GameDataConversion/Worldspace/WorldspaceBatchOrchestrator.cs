using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Water;
using Radicle.Interop;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WorldspaceBatchDispatchOptions
{
    public int Threads { get; init; }
    public int ChunkSize { get; init; } = 256;
    public bool Overwrite { get; init; } = true;
}

public sealed record WorldspaceBatchSummary(
    bool Ok,
    int Compiled,
    int Skipped,
    int Failed,
    string[] CompiledStems,
    WorldBakerBatchError[] Errors,
    string Error);

public sealed record WorldspacePipelineRequest
{
    public required IWorldspaceRecordDoorway Doorway { get; init; }
    public required FormKey WorldspaceKey { get; init; }
    public required string CacheRootAbs { get; init; }
    public required string MeshesDir { get; init; }
    public required string ProgressKey { get; init; }
    public required string Fingerprint { get; init; }
    public bool Force { get; init; }
    public bool BuildCells { get; init; } = true;
    public bool BuildClimate { get; init; } = true;
    public bool BuildTerrainLod { get; init; } = true;
    public bool BuildWater { get; init; } = true;
    public bool BuildHlod { get; init; }
    public bool WritePackManifest { get; init; } = true;
    public bool WriteProgressStamp { get; init; } = true;
    public bool Partial { get; init; }
    public int Threads { get; init; }
    public IReadOnlyList<WorldBakerBatchCellSpec>? CellSpecs { get; init; }
    // Null leaves persistent/ as it is.
    public IReadOnlyList<WorldBakerBatchCellSpec>? PersistentSpecs { get; init; }
    // Read only with PersistentSpecs; null then removes the old full-LOD scene.
    public WorldBakerBatchCellSpec? FullLodSpec { get; init; }
    public WorldspaceTerrainOptions? CellTerrain { get; init; }
    public WorldCellSelectionOptions Selection { get; init; } = new();
    public WorldspaceWaterOptions WaterOptions { get; init; } = new();
    public Func<WorldHeightfield, string, string?>? BuildHlodStore { get; init; }
    public bool ReplacePartialTerrainLod { get; init; }
    public bool OverwriteCells { get; init; }
    public Func<string, byte[]?>? ReadLut { get; init; }
    public Action<string>? Log { get; init; }
}

public sealed record WorldspacePipelineResult
{
    public bool Ok { get; init; }
    public string WorldspaceDirName { get; init; } = "";
    public string WorldspaceDirAbs { get; init; } = "";
    public int SelectedCells { get; init; }
    public int CompiledCells { get; init; }
    public bool CellsOk { get; init; }
    public bool ClimateOk { get; init; }
    public bool TerrainLodOk { get; init; }
    public bool WaterRan { get; init; }
    public bool WaterOk { get; init; }
    public bool HlodRan { get; init; }
    public bool HlodOk { get; init; }
    public bool HlodCompleted { get; init; }
    public string Error { get; init; } = "";
}

public static class WorldspaceBatchOrchestrator
{
    public const int MinThreads = 1;
    public const int MaxThreads = 64;
    public const int DefaultChunkSize = 256;

    public static int ResolveThreads(int requested) =>
        requested > 0
            ? Math.Clamp(requested, MinThreads, MaxThreads)
            : Math.Clamp(Environment.ProcessorCount, MinThreads, MaxThreads);

    public static IReadOnlyList<WorldBakerBatchCellSpec[]> ChunkCells(
        IReadOnlyList<WorldBakerBatchCellSpec> cells,
        int chunkSize = DefaultChunkSize)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0) return [];
        int size = Math.Max(1, chunkSize);
        var chunks = new List<WorldBakerBatchCellSpec[]>();
        for (int offset = 0; offset < cells.Count; offset += size)
        {
            int count = Math.Min(size, cells.Count - offset);
            var slice = new WorldBakerBatchCellSpec[count];
            for (int i = 0; i < count; i++) slice[i] = cells[offset + i];
            chunks.Add(slice);
        }
        return chunks;
    }

    public static WorldspaceBatchSummary DispatchCellBatch(
        IGardenBakerWorldClient client,
        string outDir,
        IReadOnlyList<WorldBakerBatchCellSpec> cells,
        WorldspaceBatchDispatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(outDir);
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0) return new WorldspaceBatchSummary(true, 0, 0, 0, [], [], "");
        var opts = options ?? new WorldspaceBatchDispatchOptions();
        return RunChunks(client, outDir, ChunkCells(cells, opts.ChunkSize), (ResolveThreads(opts.Threads), opts.Overwrite));
    }

    public static WorldBakerJsonResponse DispatchWorldspaceBake(
        IGardenBakerWorldClient client,
        WorldspaceHeaderInfo info,
        IReadOnlyList<WorldExteriorCell> cells,
        string wsDirAbs)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentException.ThrowIfNullOrWhiteSpace(wsDirAbs);
        var payload = new
        {
            worldspace_form_key = info.FormKey.ToString(),
            editor_id = info.EditorId ?? "",
            out_dir = wsDirAbs,
            default_land_height = info.DefaultLandHeight,
            default_water_height = info.DefaultWaterHeight,
            no_landscape = info.NoLandscape,
            cells = cells.Select(c => new { x = c.Grid.X, y = c.Grid.Y, form_key = c.FormKey.ToString() }).ToArray(),
        };
        return client.BakeWorldspace(JsonSerializer.Serialize(payload));
    }

    public static WorldspacePipelineResult Run(IGardenBakerWorldClient client, WorldspacePipelineRequest request)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        var info = WorldspaceRecordSelector.ReadWorldspaceInfo(request.Doorway, request.WorldspaceKey);
        string dirName = WorldspaceRecordSelector.WorldspaceDirName(info);
        string wsDirAbs = WorldspacePackLayout.WorldspaceFolderPath(request.CacheRootAbs, dirName);
        Directory.CreateDirectory(wsDirAbs);
        var (allCells, _) = WorldspaceRecordSelector.ListExteriorCells(request.Doorway, request.WorldspaceKey, request.Log);
        var selected = WorldspaceRecordSelector.SelectTargets(allCells, request.Selection);
        var heights = WorldspaceRecordSelector.ReadLandHeights(request.Doorway, request.WorldspaceKey, info.DefaultLandHeight, request.Log);
        bool cellGround = request.BuildCells && request.CellTerrain != null && !info.NoLandscape;
        if (request.BuildTerrainLod || request.BuildWater || cellGround) WorldspaceLandRepair.Apply(client, heights, request.Log);
        WorldspaceTerrainBuild? ground = null;
        if (cellGround && request.CellSpecs is { Count: > 0 } specs)
        {
            ground = WorldspaceCellTerrainBuilder.Build(client, new WorldspaceTerrainContext
            {
                Doorway = request.Doorway, Options = request.CellTerrain!, Cells = allCells, Heights = heights,
                CacheRootAbs = request.CacheRootAbs, DirName = dirName, Force = request.Force, Log = request.Log,
            }, specs);
            request = request with { CellSpecs = ground.Specs };
        }
        bool climateOk = RunClimateStep(request, dirName, wsDirAbs, out string climateError);
        var lodSources = new WorldspaceTerrainLodSources(request.Doorway, client, info.EditorId, allCells);
        bool terrainOk = RunTerrainLodStep(request, (info, heights, wsDirAbs, lodSources), out bool terrainComplete, out string terrainError);
        bool waterRan = request.BuildWater;
        bool waterOk = RunWaterStep(request, (heights, wsDirAbs), out string waterError);
        bool hlodRan = request.BuildHlod && request.BuildHlodStore is not null;
        bool hlodOk = RunHlodStep(request, heights, wsDirAbs, out string hlodError);
        bool hlodCompleted = hlodRan && hlodOk;
        var cellRun = RunCellsStep(client, request, (info, selected, wsDirAbs), out bool fullLodCompiled);
        bool cellsOk = cellRun.Ok;
        int compiledCells = cellRun.Compiled + cellRun.Skipped;
        var errors = CollectErrors(climateError, terrainError, waterError, hlodError, cellsOk ? "" : $"cells: {cellRun.Error}",
            ground is { Failed: > 0 } ? $"terrain: {ground.Error}" : "");
        bool ok = errors.Count == 0;
        if (request.WritePackManifest)
            WriteManifestAndIndex(request.CacheRootAbs, dirName, new WorldspaceManifestContext
            {
                WsDirAbs = wsDirAbs, DirName = dirName, Info = info, Cells = allCells,
                CellRun = cellRun, Doorway = request.Doorway,
                FullLodCompiled = fullLodCompiled,
                PluginsFingerprint = string.IsNullOrWhiteSpace(request.Doorway.PluginsHash) ? null : request.Doorway.PluginsHash,
            });
        if (request.WriteProgressStamp)
            WriteCompletionStamp(request, (selected.Count, ok, hlodCompleted, terrainComplete));
        return new WorldspacePipelineResult
        {
            Ok = ok, WorldspaceDirName = dirName, WorldspaceDirAbs = wsDirAbs,
            SelectedCells = selected.Count, CompiledCells = compiledCells, CellsOk = cellsOk,
            ClimateOk = climateOk, TerrainLodOk = terrainComplete, WaterRan = waterRan, WaterOk = waterOk, HlodRan = hlodRan, HlodOk = hlodOk,
            HlodCompleted = hlodCompleted, Error = string.Join("; ", errors),
        };
    }

    public static SortedDictionary<string, string> CollectPackOutputs(
        string cacheRootAbs,
        string wsDirAbs,
        string dirName,
        out string? packedClimateAbs) =>
        WorldspacePackWriter.CollectFiles(cacheRootAbs, wsDirAbs, dirName, out packedClimateAbs);

    public static void WriteManifestAndIndex(
        string cacheRootAbs,
        string wsDirAbs,
        string dirName,
        (WorldspaceHeaderInfo Info, IReadOnlyList<WorldExteriorCell> Cells) world) =>
        WriteManifestAndIndex(cacheRootAbs, dirName, new WorldspaceManifestContext
        {
            WsDirAbs = wsDirAbs, DirName = dirName, Info = world.Info, Cells = world.Cells,
        });

    private static void WriteManifestAndIndex(string cacheRootAbs, string dirName, WorldspaceManifestContext ctx)
    {
        var manifest = WorldspaceManifestBuilder.Build(ctx);
        ClimateDataPrep.WriteManifestAtomic(ctx.WsDirAbs, manifest);
        WorldspaceIndexMaintenance.Update(WorldspacePackLayout.FolderPath(cacheRootAbs), dirName, ctx.Info.FormKey.ToString(), ctx.Info.EditorId, ctx.Info.Name);
    }

    public static void WriteCompletionStamp(
        WorldspacePipelineRequest request,
        (int TotalCells, bool Ok, bool HlodCompleted, bool TerrainLodCompleted) status)
    {
        if (request.Selection.ShardCount > 1 || string.IsNullOrWhiteSpace(request.ProgressKey)) return;
        string fingerprint = request.Partial && request.BuildHlod ? "" : request.Fingerprint;
        string baseScope = request.Partial ? "partial" : "all";
        var existing = StageProgress.Read(request.CacheRootAbs, request.ProgressKey);
        fingerprint = CertificationFingerprint(existing, fingerprint, request.Partial && !request.BuildHlod);
        string scope = StageProgress.WithTerrainLodScope(baseScope, request.BuildTerrainLod && status.TerrainLodCompleted);
        scope = StageProgress.PreserveHlodTokens(existing, fingerprint, scope);
        bool hlodCompleted = request.BuildHlod && request.BuildHlodStore is not null && status.HlodCompleted;
        scope = StageProgress.WithHlodScope(scope, hlodCompleted, request.WorldspaceKey.ToString());
        StageProgress.Write(request.CacheRootAbs, request.ProgressKey, new StageProgressData(status.TotalCells, status.TotalCells, status.Ok ? 0 : 1, false)
        {
            Scope = scope,
            Fingerprint = fingerprint,
        });
    }

    // Call before an all-worlds run changes a pack, so an interrupted run does not keep the old completion.
    public static void MarkAggregateRunning(string meshesDir, string progressKey)
    {
        if (StageProgress.Read(meshesDir, progressKey) is { } previous)
            StageProgress.Write(meshesDir, progressKey, previous with { Running = true, RunToken = "" });
    }

    public static void WriteAggregateStamp(
        (string MeshesDir, string ProgressKey, string Fingerprint) target,
        (int TotalCells, int FailedWorlds, bool TerrainLod, bool Partial) status,
        IEnumerable<string> hlodCompletedWorlds,
        int worlds = 0)
    {
        if (string.IsNullOrWhiteSpace(target.ProgressKey)) return;
        var existing = StageProgress.Read(target.MeshesDir, target.ProgressKey);
        string scope = StageProgress.WithTerrainLodScope(status.Partial ? "partial" : "all", status.TerrainLod);
        string fingerprint = CertificationFingerprint(existing, target.Fingerprint, status.Partial && !hlodCompletedWorlds.Any());
        scope = StageProgress.PreserveHlodTokens(existing, fingerprint, scope);
        foreach (string worldId in hlodCompletedWorlds)
            scope = StageProgress.WithHlodScope(scope, true, worldId);
        long total = worlds > 0 ? worlds * ConvertCacheProbe.WorldspaceUnits : status.TotalCells;
        long done = worlds > 0 ? total - status.FailedWorlds * ConvertCacheProbe.WorldspaceUnits : total;
        StageProgress.Write(target.MeshesDir, target.ProgressKey, new StageProgressData(done, total, status.FailedWorlds, false)
        {
            Scope = scope,
            Fingerprint = fingerprint,
            Cursor = worlds,
        });
    }

    private static string CertificationFingerprint(StageProgressData? existing, string fingerprint, bool buildsNoHlod) =>
        buildsNoHlod && fingerprint.Length > 0 && existing is { Fingerprint.Length: > 0 } && StageProgress.HasHlod(existing)
            ? existing.Fingerprint
            : fingerprint;

    private static WorldspaceBatchSummary RunCellsStep(
        IGardenBakerWorldClient client,
        WorldspacePipelineRequest request,
        (WorldspaceHeaderInfo Info, List<WorldExteriorCell> Selected, string WsDirAbs) ctx,
        out bool fullLodCompiled)
    {
        fullLodCompiled = false;
        if (!request.BuildCells) return new WorldspaceBatchSummary(true, 0, 0, 0, [], [], "");
        var options = new WorldspaceBatchDispatchOptions { Overwrite = request.Force || request.OverwriteCells, Threads = request.Threads };
        WorldspaceBatchSummary cells;
        if (ctx.Selected.Count == 0)
            cells = new WorldspaceBatchSummary(true, 0, 0, 0, [], [], "");
        else if (request.CellSpecs is not { Count: > 0 } specs)
            return new WorldspaceBatchSummary(false, 0, 0, 0, [], [], "no cell specs supplied; native worldspace cell compilation requires CellSpecs.");
        else
            cells = DispatchCellBatch(client, Path.Combine(ctx.WsDirAbs, "cells"), specs, options);
        if (request.PersistentSpecs is not { } persistent) return cells;
        cells = WriteFullLod(client, request, ctx.WsDirAbs, cells, out fullLodCompiled);
        string dir = Path.Combine(ctx.WsDirAbs, "persistent");
        if (!request.Partial) PrunePersistent(dir, persistent);
        if (persistent.Count == 0) return cells;
        var run = DispatchCellBatch(client, dir, persistent, options);
        request.Log?.Invoke($"persistent: {run.Compiled} written, {run.Skipped} already there, {run.Failed} failed");
        return run.Ok ? cells : cells with { Ok = false, Error = $"{cells.Error} persistent: {run.Error}".Trim() };
    }

    private static WorldspaceBatchSummary WriteFullLod(
        IGardenBakerWorldClient client,
        WorldspacePipelineRequest request,
        string wsDirAbs,
        WorldspaceBatchSummary cells,
        out bool compiled)
    {
        compiled = false;
        if (request.FullLodSpec is not { } spec)
        {
            File.Delete(Path.Combine(wsDirAbs, FullLodLayer.SceneFile));
            return cells;
        }
        var run = DispatchCellBatch(client, wsDirAbs, [spec], new WorldspaceBatchDispatchOptions { Threads = request.Threads });
        compiled = run.Ok;
        return run.Ok ? cells : cells with { Ok = false, Error = $"{cells.Error} full LOD: {run.Error}".Trim() };
    }

    private static void PrunePersistent(string dir, IReadOnlyList<WorldBakerBatchCellSpec> keep)
    {
        if (!Directory.Exists(dir)) return;
        var stems = keep.Select(s => s.Stem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(dir, "pers_*.tscn"))
            if (!stems.Contains(Path.GetFileNameWithoutExtension(file))) File.Delete(file);
    }

    private static WorldspaceBatchSummary RunChunks(
        IGardenBakerWorldClient client,
        string outDir,
        IReadOnlyList<WorldBakerBatchCellSpec[]> chunks,
        (int Threads, bool Overwrite) runOpts)
    {
        int compiled = 0, skipped = 0, failed = 0;
        var stems = new List<string>();
        var errors = new List<WorldBakerBatchError>();
        string firstError = "";
        foreach (var chunk in chunks)
        {
            var resp = client.WriteWorldspaceBatch(new WorldBakerBatchRequest { OutDir = outDir, Threads = runOpts.Threads, Overwrite = runOpts.Overwrite, Cells = chunk });
            compiled += resp.Compiled;
            skipped += resp.Skipped;
            failed += resp.Failed;
            stems.AddRange(resp.CompiledStems);
            errors.AddRange(resp.Errors);
            if (!resp.Ok && string.IsNullOrEmpty(firstError)) firstError = resp.Error;
        }
        return new WorldspaceBatchSummary(failed == 0 && string.IsNullOrEmpty(firstError), compiled, skipped, failed, stems.ToArray(), errors.ToArray(), firstError);
    }

    private static bool RunClimateStep(WorldspacePipelineRequest request, string dirName, string wsDirAbs, out string error)
    {
        error = "";
        if (!request.BuildClimate) return true;
        var outcome = WorldspaceClimateBuilder.CompileToDirectory(request.Doorway, request.WorldspaceKey, (dirName, wsDirAbs), request.Log);
        if (outcome.Ok && request.ReadLut is { } read && outcome.Luts.Count > 0)
            WorldspaceClimateBuilder.BakeLuts(outcome.Luts, request.CacheRootAbs, read, request.Log);
        error = outcome.Ok ? "" : $"climate: {outcome.Error}";
        return outcome.Ok;
    }

    private static bool RunTerrainLodStep(
        WorldspacePipelineRequest request,
        (WorldspaceHeaderInfo Info, WorldHeightfield Heights, string WsDirAbs, WorldspaceTerrainLodSources? Sources) ctx,
        out bool complete,
        out string error)
    {
        error = "";
        complete = !request.BuildTerrainLod || ctx.Info.NoLandscape;
        if (!request.BuildTerrainLod || ctx.Info.NoLandscape) return true;
        string failure = WorldspaceTerrainLodBuilder.Bake(ctx.Heights, ctx.WsDirAbs, request.Force, request.Log,
            ctx.Sources, request.ReplacePartialTerrainLod);
        complete = failure.Length == 0 && ctx.Heights.Unread.Count == 0 && ctx.Heights.PartialAccepted == null;
        error = failure.Length == 0 ? "" : $"terrain_lod: {failure}";
        return failure.Length == 0;
    }

    private static bool RunWaterStep(WorldspacePipelineRequest request, (WorldHeightfield Heights, string WsDirAbs) ctx, out string error)
    {
        error = "";
        if (!request.BuildWater) return true;
        try
        {
            new WorldspaceWaterBuilder(new WorldspaceWaterBuildRequest
            {
                Doorway = request.Doorway, WorldspaceKey = request.WorldspaceKey,
                Land = ctx.Heights, WorldspaceDirAbs = ctx.WsDirAbs,
                Options = request.WaterOptions, Log = request.Log,
            }).Build();
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or RadicleException)
        {
            error = $"water: {ex.Message}";
            return false;
        }
    }

    private static bool RunHlodStep(WorldspacePipelineRequest request, WorldHeightfield heights, string wsDirAbs, out string error)
    {
        error = "";
        if (!request.BuildHlod || request.BuildHlodStore is not { } build) return true;
        if (build(heights, wsDirAbs) is { } problem) error = $"hlod: {problem}";
        return error.Length == 0;
    }

    private static List<string> CollectErrors(params string[] candidates) =>
        candidates.Where(c => !string.IsNullOrEmpty(c)).ToList();
}
