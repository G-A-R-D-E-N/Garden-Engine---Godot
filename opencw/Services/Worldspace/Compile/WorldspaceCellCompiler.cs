using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services;

public sealed partial class WorldspaceCellCompiler
{
    public const string ManifestFile = "worldspace.json";
    public const string TempJsonSuffix = ".tmp.json";
    public const string CellsFolder = "cells";
    public const string PersistentFolder = "persistent";

    public static string PersistentStem(Vector2I bucket) => $"pers_{bucket.X}_{bucket.Y}";

    private readonly RadicleEnvironment _env;
    private readonly bool _noLandscape;
    private readonly string _meshesDirRes;
    private readonly string _wsDirRes;
    private readonly string _wsDirAbs;
    private readonly SharedAssets _shared;
    private readonly Dictionary<Vector2I, FormKey> _cellsByGrid = new();
    private readonly Dictionary<Vector2I, List<PlacedRef>?> _references = new();
    private readonly WorldspaceTerrainCoordinator _terrain;
    private readonly WorldspaceLightingBakes _lighting;

    public IReadOnlyDictionary<Vector2I, List<PlacedRef>>? PersistentBuckets { get; set; }
    public bool PocketProbes { get => _lighting.PocketProbes; set => _lighting.PocketProbes = value; }
    public AirPocketFinder? PocketSettings { get => _lighting.PocketSettings; set => _lighting.PocketSettings = value; }
    public string? PocketSlices { get => _lighting.PocketSlices; set => _lighting.PocketSlices = value; }
    public WorldspaceDetailFootprints Footprints => _terrain.Footprints;
    public TerrainReliefBaker Relief => _terrain.Relief;
    public PlacementDedupe? Deduper { get => _terrain.Deduper; init => _terrain.Deduper = value; }
    public Lazy<WorldHeightfield>? ParentHeights { get => _terrain.ParentHeights; init => _terrain.ParentHeights = value; }
    public double StandInMinRadiusMetres { get => _terrain.StandInMinRadiusMetres; init => _terrain.StandInMinRadiusMetres = value; }
    public Hlod.StandInStamp CoverageStamp => _terrain.CoverageStamp;

    private CellTscnWriter.Stats _totals;
    public const int ManifestEvery = WorldspaceBatchBridge.DefaultManifestCheckpointInterval;
    public int CompiledScenes => _terrain.CompiledScenes;

    public sealed record StandInStampRun(Hlod.StandInStamp Stamp, IReadOnlySet<Vector2I> Cells, IReadOnlySet<Vector2I> Buckets,
                                         string? HlodSourceHash = null, bool FullLod = false, string? TerrainMaterials = null,
                                         string? CompileStamp = null)
    {
        public string? PluginsFingerprint { get; init; }
        public IReadOnlyDictionary<Vector2I, string>? CellPlugins { get; init; }
        public string? CellStampWithoutPlugins { get; init; }

        public JObject ToStamp() => WorldspaceTerrainCoordinator.FreshStandIn(Stamp.Version, Stamp.MinRadiusMetres, HlodSourceHash, TerrainMaterials, CompileStamp, PluginsFingerprint);

        public JObject ToCellStamp(Vector2I grid)
        {
            if (CellPlugins == null || CellStampWithoutPlugins == null || !CellPlugins.TryGetValue(grid, out var plugins))
                return ToStamp();
            var stamp = WorldspaceTerrainCoordinator.FreshStandIn(Stamp.Version, Stamp.MinRadiusMetres, HlodSourceHash, TerrainMaterials,
                CellCompileStamp.WithPlugins(CellStampWithoutPlugins, plugins), PluginsFingerprint);
            CellCompileStamp.SetCellPlugins(stamp, plugins);
            return stamp;
        }
    }

    public StandInStampRun StampRun => new(CoverageStamp, _terrain.CompiledCells, _terrain.CompiledBuckets, _terrain.HlodSourceHash,
        _terrain.FullLodCompiled, _terrain.TerrainMaterialsStamp, CompileStamp)
    {
        PluginsFingerprint = _terrain.PluginsFingerprint,
        CellPlugins = _terrain.CompiledCellPlugins,
        CellStampWithoutPlugins = _terrain.CompileStamp(_lighting.PocketStamp(), RemovedReferences, null),
    };

    public string? CrossCheckStandIns() => _terrain.CrossCheckStandIns();
    public string? CrossCheckDuplicates(out bool failed) => _terrain.CrossCheckDuplicates(out failed);
    public IEnumerable<string> MissingMeshLines => _terrain.MissingMeshLines;
    public string LodSummary => _terrain.BuildLodSummary(_totals);
    public string? LodWarning => _terrain.LodWarning;
    public string GroundOcclusionReport => _lighting.GroundOcclusionReport;
    public string PocketReport => _lighting.PocketReport;
    public string FixtureSummary => $"Fixture shells: {_shared.FixtureCounts}.";
    public string? RefreshGroundOcclusionPages(IReadOnlyDictionary<Vector2I, CellCompileResult>? shardResults = null, bool shardResultsComplete = true) =>
        _lighting.RefreshGroundOcclusionPages(shardResults, shardResultsComplete);
    public string CompileStamp => _terrain.CompileStamp(_lighting.PocketStamp(), RemovedReferences);

    public bool SkipPlacedWater { get => _terrain.SkipPlacedWater; set => _terrain.SkipPlacedWater = value; }

    public WorldspaceCellCompiler(RadicleEnvironment env, FormKey worldspace, string meshesDirRes,
        string wsDirRes, string wsDirAbs, string worldspacesRootRes, string worldspacesRootAbs,
        Lazy<WorldHeightfield> heights, IEnumerable<WorldspaceService.ExteriorCell> cells, float reliefStrength = 1f)
    {
        foreach (var c in cells) _cellsByGrid[c.Grid] = c.FormKey;
        _env = env;
        _noLandscape = WorldspaceService.GetWorldspaceInfo(worldspace).NoLandscape;
        _meshesDirRes = meshesDirRes;
        _wsDirRes = wsDirRes.TrimEnd('/');
        _wsDirAbs = wsDirAbs;
        _shared = new SharedAssets(_wsDirRes, _wsDirAbs);
        _terrain = new WorldspaceTerrainCoordinator(env, worldspace, meshesDirRes, _wsDirRes, _wsDirAbs, worldspacesRootRes,
            worldspacesRootAbs, ManifestFile, heights, _cellsByGrid, _shared, reliefStrength);
        _lighting = new WorldspaceLightingBakes(meshesDirRes, _wsDirRes, _wsDirAbs, _shared, HiddenFromBakes, Sources);
        _terrain.Footprints.LoadMeshRoot = _lighting.Triangles.LoadMeshRoot;
    }

    public bool IsShard { get => _lighting.IsShard; init => _lighting.IsShard = value; }

    public RemovedRefSet RemovedReferences { get; init; } = RemovedRefSet.Empty;

    private bool Removed(PlacedRef r) => RemovedReferences.Matched(r.FormKey);
    private void LeaveOutRemoved(List<PlacedRef> refs) => refs.RemoveAll(r => Removed(r));
    private bool HiddenFromBakes(PlacedRef r) => _terrain.HiddenFromBakes(r, RemovedReferences);

    private List<PlacedRef>? CellReferences(Vector2I grid)
    {
        if (_references.TryGetValue(grid, out var refs)) return refs;
        refs = _cellsByGrid.TryGetValue(grid, out var key) && CellService.ReadPlacedCell(key.ToString(), _env) is { Error: null } placed
            ? placed.References.ToList() : null;
        if (refs != null) _terrain.LeaveOutDedupe(false, grid.X, grid.Y, refs);
        if (_references.Count >= 32) _references.Clear();
        return _references[grid] = refs;
    }

    private List<List<PlacedRef>> Sources(Vector2I grid, int radius)
    {
        var sources = new List<List<PlacedRef>>();
        var buckets = new HashSet<Vector2I>();
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                var neighbour = grid + new Vector2I(dx, dy);
                var bucket = WorldGrid.ToBucket(neighbour);
                if (CellReferences(neighbour) is { } cellRefs) sources.Add(cellRefs);
                if (buckets.Add(bucket) && PersistentBuckets?.GetValueOrDefault(bucket) is { } persistent)
                {
                    _terrain.LeaveOutDedupeBucket(bucket, persistent);
                    sources.Add(persistent);
                }
            }
        return sources;
    }

    public CellCompileResult CompileCell(WorldspaceService.ExteriorCell cell, bool force, Action<string>? onProgress = null)
    {
        var result = PrepareCell(cell, force, onProgress, out var prepared);
        if (prepared == null) return result;

        var cellsDirAbs = Path.Combine(_wsDirAbs, CellsFolder);
        var outAbs = Path.Combine(cellsDirAbs, $"{prepared.Stem}.tscn");
        var text = WorldspaceBatchBridge.FormatSceneText(prepared.Entry);
        Directory.CreateDirectory(cellsDirAbs);
        var cellStem = Path.Combine(cellsDirAbs, prepared.Stem);
        ProcessTemp.SweepDeadInOnce(cellsDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(cellStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, text);
        var markerAbs = CellFailureMarkerPath(_wsDirAbs, cell.Grid.X, cell.Grid.Y);
        if (prepared.TerrainError != null) File.WriteAllText(markerAbs, prepared.TerrainError);
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        if (prepared.TerrainError == null && File.Exists(markerAbs)) File.Delete(markerAbs);

        FinalizeCompiledCell(prepared, result, batchError: null, onProgress);
        return result;
    }

    public sealed record BatchCompileOptions
    {
        public bool Force { get; init; }
        public int Threads { get; init; }
        public required Dictionary<Vector2I, CellCompileResult> Results { get; init; }
        public required Action Persist { get; init; }
        public required Action<int, int> OnCellProgress { get; init; }
        public bool EmitShardMarkers { get; init; }
        public Action<string>? OnProgress { get; init; }
    }

    private static readonly string[] CellPhaseNames = ["read", "place", "terrain", "ground-ao", "pockets", "occluders", "write", "navmesh"];
    private readonly long[] _phaseTicks = new long[CellPhaseNames.Length];

    private int _phase = -1;
    private long _phaseStart;

    // Invariant: elapsed time is charged to the open phase on every switch, so callers close with EnterPhase(-1) in a finally.
    private void EnterPhase(int phase)
    {
        long now = Stopwatch.GetTimestamp();
        if (_phase >= 0) _phaseTicks[_phase] += now - _phaseStart;
        _phase = phase;
        _phaseStart = now;
    }

    private string CellTimingLine(long groundAoTicksAtStart)
    {
        long ao = _lighting.GroundAoTicks - groundAoTicksAtStart;
        var ticks = (long[])_phaseTicks.Clone();
        ticks[2] -= ao;
        ticks[3] = ao;
        return "[cell-timing] " + string.Join(" ", CellPhaseNames.Select((name, i) => $"{name}={ticks[i] / (double)Stopwatch.Frequency:F1}s"));
    }

    public int CompileCellsBatch(IEnumerable<WorldspaceService.ExteriorCell> targets, BatchCompileOptions options)
    {
        int compiled = 0, skipped = 0, empty = 0, failed = 0;
        Array.Clear(_phaseTicks);
        long groundAoTicksAtStart = _lighting.GroundAoTicks;
        var cellsDirAbs = Path.Combine(_wsDirAbs, CellsFolder);
        Directory.CreateDirectory(cellsDirAbs);
        ProcessTemp.SweepDeadInOnce(cellsDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);

        const int chunkSize = 8;
        string total = targets.TryGetNonEnumeratedCount(out int known) ? known.ToString() : "?";
        int offset = 0;
        foreach (var chunk in targets.Chunk(chunkSize))
        {
            int count = chunk.Length;
            var pending = new List<PreparedCell>(count);
            var pendingResults = new List<CellCompileResult>(count);
            var pendingEntries = new List<WorldspaceCellBatchEntry>(count);

            for (int i = 0; i < count; i++)
            {
                int idx = offset + i;
                var c = chunk[i];
                CellCompileMonitor.Phase($"cell {idx + 1}/{total} ({c.Grid.X},{c.Grid.Y})");
                try
                {
                    var r = PrepareCell(c, options.Force, options.OnProgress, out var prepared);
                    if (prepared != null)
                    {
                        pending.Add(prepared);
                        pendingResults.Add(r);
                        pendingEntries.Add(prepared.Entry);
                    }
                    else
                    {
                        options.Results[c.Grid] = r;
                        if (r.Failed) { failed++; if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] fail"); }
                        else if (r.Skipped) { skipped++; if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] ok"); }
                        else { empty++; if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] ok"); }
                    }
                }
                catch (Exception ex) when (ex is not CellCompileAbortedException)
                {
                    GardenLog.Error($"FAILED cell ({c.Grid.X},{c.Grid.Y}): {ex}");
                    options.Results[c.Grid] = new CellCompileResult { Failed = true, MetadataUnknown = true, Error = ex.Message };
                    failed++;
                    TryWriteFailureMarkerSafe(c.Grid, ex.Message);
                    if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] fail");
                }
                TrimMemoryIfNeeded(clearCaches: false);
            }

            if (pending.Count > 0)
            {
                CellCompileMonitor.Phase($"batch-write {offset + 1}..{offset + count}/{total}");
                var (chunkCompiled, chunkFailed) = FlushPreparedBatch(cellsDirAbs, pending, pendingResults, pendingEntries, options);
                compiled += chunkCompiled;
                failed += chunkFailed;
            }

            offset += count;
            options.OnCellProgress(offset, failed);
            options.Persist();
            TrimMemoryIfNeeded(clearCaches: true);
        }

        GardenLog.Info($"Cells: compiled {compiled}, skipped {skipped}, empty {empty}, failed {failed}.");
        GardenLog.Info(CellTimingLine(groundAoTicksAtStart));
        return failed;
    }

    private void TrimMemoryIfNeeded(bool clearCaches)
    {
        const long ManagedTrimBytes = 768L * 1024 * 1024;
        const long WorkingSetTrimBytes = 3584L * 1024 * 1024;
        bool overManaged = GC.GetTotalMemory(false) > ManagedTrimBytes;
        bool overWs = clearCaches && System.Environment.WorkingSet > WorkingSetTrimBytes;
        if (!overManaged && !overWs) return;
        if (clearCaches)
        {
            CellTerrainMesh.ClearGroundTextures();
            Footprints.ClearColumnTriangles();
        }
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    private (int Compiled, int Failed) FlushPreparedBatch(
        string cellsDirAbs,
        List<PreparedCell> pending,
        List<CellCompileResult> pendingResults,
        List<WorldspaceCellBatchEntry> pendingEntries,
        BatchCompileOptions options)
    {
        int compiled = 0, failed = 0;
        EnterPhase(6);
        WorldspaceCellBatchResult batchResult;
        try { batchResult = WorldspaceBatchBridge.BakeBatch(cellsDirAbs, pendingEntries, options.Threads, overwrite: true, chunkSize: pending.Count); }
        finally { EnterPhase(-1); }
        var errorLookup = WorldspaceBatchBridge.CreateErrorLookup(batchResult);

        for (int i = 0; i < pending.Count; i++)
        {
            var p = pending[i];
            var r = pendingResults[i];
            FinalizeCompiledCell(p, r, errorLookup.ErrorFor(p.Stem), options.OnProgress);
            options.Results[p.Cell.Grid] = r;
            if (r.Failed) { failed++; if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] fail"); }
            else { compiled++; if (options.EmitShardMarkers) GardenLog.Info("[shard_cell] ok"); }
        }
        return (compiled, failed);
    }

    private sealed record PreparedCell(
        WorldspaceService.ExteriorCell Cell,
        string Stem,
        string SceneRel,
        WorldspaceCellBatchEntry Entry,
        CellTscnWriter.Stats Stats,
        bool HasLand,
        int Pockets,
        int OccluderTris,
        int Duplicates,
        string? TerrainError,
        string? Plugins);

    private bool TryReadPlacedCell(
        WorldspaceService.ExteriorCell cell,
        string stem,
        CellCompileResult result,
        Action<string>? onProgress,
        out PlacedCell placed)
    {
        try { placed = CellService.ReadPlacedCell(cell.FormKey.ToString(), _env); }
        catch (Exception ex) when (ex is not CellCompileAbortedException and not OperationCanceledException)
        {
            placed = new PlacedCell { Error = ex.Message };
        }
        if (placed.Error is not { } readError) return true;

        try { WorldspaceCellReadFailure.Record(_wsDirAbs, cell.Grid.X, cell.Grid.Y, readError); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.RetryMarkerFailed = true;
            readError = $"{readError}; could not write retry marker: {ex.Message}";
        }
        onProgress?.Invoke($"  {stem}: cell read failed: {readError}");
        result.Failed = result.SourceReadFailed = true;
        result.Error = readError;
        return false;
    }

    private bool IsCellOnDisk(
        WorldspaceService.ExteriorCell cell,
        string stem,
        string sceneRel,
        string outAbs,
        bool force,
        string? plugins,
        Action<string>? onProgress)
    {
        if (force || !_terrain.OnDisk().Cells.TryGetValue(cell.Grid, out var oldCell))
            return false;
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        return string.Equals((string?)oldCell["formKey"], cell.FormKey.ToString(), StringComparison.OrdinalIgnoreCase)
            && string.Equals((string?)oldCell["scene"], sceneRel, StringComparison.Ordinal)
            && CellIsUpToDate(_wsDirAbs, gx, gy)
            && !(_noLandscape && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy))
            && WorldspaceTerrainCoordinator.Current(_terrain.StaleReason(false, new Vector2I(gx, gy), _lighting.PocketStamp(), RemovedReferences, plugins), stem, onProgress);
    }

    private CellCompileResult PrepareCell(
        WorldspaceService.ExteriorCell cell,
        bool force,
        Action<string>? onProgress,
        out PreparedCell? prepared)
    {
        EnterPhase(0);
        try { return PrepareCellTimed(cell, force, onProgress, out prepared); }
        finally { EnterPhase(-1); }
    }

    private CellCompileResult PrepareCellTimed(WorldspaceService.ExteriorCell cell, bool force, Action<string>? onProgress, out PreparedCell? prepared)
    {
        prepared = null;
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        var stem = WorldspaceCellRetry.CellStem(gx, gy);
        var sceneRel = $"{CellsFolder}/{stem}.tscn";
        var outAbs = Path.Combine(_wsDirAbs, CellsFolder, $"{stem}.tscn");
        var result = new CellCompileResult();
        if (!TryReadPlacedCell(cell, stem, result, onProgress, out var placed))
            return result;

        var land = WorldspaceService.ResolveWinningLandscape(cell.FormKey, elevation: true);
        EnterPhase(1);
        bool hasLand = !_noLandscape && land?.HasHeights == true;
        var refs = placed.References.ToList();
        var plugins = _terrain.CellPlugins(cell.Grid);
        result.Plugins = plugins;
        bool onDisk = IsCellOnDisk(cell, stem, sceneRel, outAbs, force, plugins, onProgress);
        int duplicates = _terrain.LeaveOutDedupe(false, gx, gy, refs);
        LeaveOutRemoved(refs);
        _terrain.LeaveOutFullLod(refs);
        int refCount = refs.Count;
        result.RefCount = refCount;
        result.HasLand = hasLand;

        if (refCount == 0 && !hasLand)
        {
            if (File.Exists(outAbs)) File.Delete(outAbs);
            if (File.Exists(CellFailureMarkerPath(_wsDirAbs, gx, gy))) File.Delete(CellFailureMarkerPath(_wsDirAbs, gx, gy));
            onProgress?.Invoke($"  {stem}: empty (no refs, no land).");
            return result;
        }

        if (onDisk)
        {
            onProgress?.Invoke($"  {stem}: skip (already on disk, pass --force to rebuild).");
            result.Skipped = true;
            result.HasLand = hasLand && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy);
            EnterPhase(7);
            _terrain.BakeCellNavmesh(cell, false, onProgress, plugins);
            return result;
        }

        var writer = _terrain.NewWriter();
        writer.Shells = _lighting.ShellsFor($"{CellsFolder}/{stem}");
        writer.EmitLayers(placed.Layers);

        float ox = gx * WorldGrid.CellSizeFo4;
        float oy = gy * WorldGrid.CellSizeFo4;
        CellTscnWriter.Stats stats = refCount > 0 || writer.Shells.Count > 0
            ? writer.EmitReferences(refs, _shared, _meshesDirRes, ox, oy)
            : default;
        _terrain.RecordHandover(false, gx, gy, writer);
        _totals.Accumulate(stats);
        _terrain.NoteMissing(writer, stats);
        WorldspaceLightingBakes.ReportShells(writer, stem, onProgress);
        _terrain.ReportMissingLod(onProgress);
        EnterPhase(2);
        hasLand = _terrain.TryBuildCellTerrain(writer, cell, hasLand ? land : null, refCount, force, _lighting, onProgress, out var heightsForPockets, out var terrainError);
        EnterPhase(4);
        result.HasLand = hasLand;
        result.GroundAoBaked = _lighting.GroundAoBaked(cell.Grid);
        result.MissingMeshes = stats.Missing;

        int pockets = _lighting.EmitPocketProbesAndCloseLights(writer, cell.Grid, heightsForPockets, ox, oy, refCount, stats.LightsEmitted, onProgress);
        EnterPhase(5);
        int occluderTris = ExteriorOccluderEmitter.Emit(writer, refs, ox, oy, heightsForPockets, _lighting.Triangles);

        var entry = writer.ToBatchEntry(stem, "Cell", CellFailureMarkerPath(_wsDirAbs, gx, gy), terrainError);
        prepared = new PreparedCell(cell, stem, sceneRel, entry, stats, hasLand, pockets, occluderTris, duplicates, terrainError, plugins);
        return result;
    }

    private void FinalizeCompiledCell(PreparedCell prepared, CellCompileResult result, string? batchError, Action<string>? onProgress)
    {
        int gx = prepared.Cell.Grid.X, gy = prepared.Cell.Grid.Y;
        if (batchError != null)
        {
            TryWriteFailureMarkerSafe(prepared.Cell.Grid, batchError);
            result.Failed = true;
            result.Error = batchError;
            GardenLog.Error($"FAILED cell ({gx},{gy}): {batchError}");
            return;
        }

        _terrain.ExaminedDedupe(false, gx, gy);
        onProgress?.Invoke($"  {prepared.Stem}: placed {prepared.Stats.Placed}, missing {prepared.Stats.Missing}, marker {prepared.Stats.Markers}, land {prepared.HasLand}, pocket probes {prepared.Pockets}, occluder tris {prepared.OccluderTris}{WorldspaceTerrainCoordinator.LodCounts(prepared.Stats)}" +
                           (prepared.Duplicates > 0 ? $", exact duplicates left out {prepared.Duplicates}" : "") + $" -> {prepared.SceneRel}");
        _terrain.RecordCompiledCell(new Vector2I(gx, gy), prepared.Plugins);
        EnterPhase(7);
        try { _terrain.BakeCellNavmesh(prepared.Cell, true, onProgress, prepared.Plugins); }
        finally { EnterPhase(-1); }
        result.Compiled = prepared.TerrainError == null;
        if (prepared.TerrainError != null)
        {
            result.Failed = true;
            result.Error = prepared.TerrainError;
            onProgress?.Invoke($"  {prepared.Stem}: terrain failed, cell left out of date so the next run retries it.");
        }
    }

    private void TryWriteFailureMarkerSafe(Vector2I grid, string reason)
    {
        try { WriteFailureMarker(_wsDirAbs, grid.X, grid.Y, reason); }
        catch (Exception markerEx) when (markerEx is IOException or UnauthorizedAccessException)
        {
            GardenLog.Error($"  could not write {CellFailureMarkerPath(_wsDirAbs, grid.X, grid.Y)}: {markerEx.Message}");
        }
    }

    public static string CellFailureMarkerPath(string wsDirAbs, int gx, int gy) =>
        WorldspaceCellRetry.FailureMarkerPath(wsDirAbs, gx, gy);

    public static void WriteFailureMarker(string wsDirAbs, int gx, int gy, string reason)
    {
        var marker = CellFailureMarkerPath(wsDirAbs, gx, gy);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, reason);
    }

    public static bool CellIsUpToDate(string wsDirAbs, int gx, int gy) => WorldspaceCellRetry.IsUpToDate(wsDirAbs, gx, gy);

    public static void PruneStalePersistentScenes(string wsDirAbs, HashSet<Vector2I>? keepBuckets, HashSet<Vector2I>? scopeBuckets) =>
        WorldspaceManifestStore.PruneStalePersistentScenes(wsDirAbs, PersistentFolder, keepBuckets, scopeBuckets);

    public static List<PersistentManifestEntry> CollectPersistentManifestEntries(string wsDirAbs, Action<string>? warn = null) =>
        WorldspaceManifestStore.CollectPersistentScenes(wsDirAbs, PersistentFolder, warn)
            .Select(item => new PersistentManifestEntry { Bucket = item.Bucket, Scene = item.Scene })
            .ToList();

    public string? CompileBucket(Vector2I bucket, List<PlacedRef> refs, IReadOnlyList<PlacedLayer> layers, bool force, Action<string>? onProgress = null)
        => CompileBucket(bucket, refs, layers, force, out _, onProgress);

    public string? CompileBucket(Vector2I bucket, List<PlacedRef> refs, IReadOnlyList<PlacedLayer> layers, bool force, out bool skipped,
        Action<string>? onProgress = null)
    {
        skipped = false;
        var sceneRel = $"{PersistentFolder}/{PersistentStem(bucket)}.tscn";
        var persDirAbs = Path.Combine(_wsDirAbs, PersistentFolder);
        var outAbs = Path.Combine(persDirAbs, $"{PersistentStem(bucket)}.tscn");
        bool onDisk = !force && File.Exists(outAbs) && new FileInfo(outAbs).Length > 0
                      && WorldspaceTerrainCoordinator.Current(_terrain.StaleReason(true, bucket, _lighting.PocketStamp(), RemovedReferences), PersistentStem(bucket), onProgress);
        _terrain.LeaveOutDedupe(true, bucket.X, bucket.Y, refs);
        LeaveOutRemoved(refs);
        _terrain.LeaveOutFullLod(refs);
        if (refs.Count == 0)
        {
            if (File.Exists(outAbs)) File.Delete(outAbs);
            onProgress?.Invoke($"  {PersistentStem(bucket)}: empty (no references outside the Is Full LOD layer).");
            return null;
        }

        if (onDisk)
        {
            onProgress?.Invoke($"  {PersistentStem(bucket)}: skip (already on disk, pass --force to rebuild).");
            skipped = true;
            return sceneRel;
        }

        var (ox, oy) = WorldGrid.BucketOriginFo4(bucket);
        var writer = _terrain.NewWriter();
        writer.Shells = _lighting.ShellsFor($"{PersistentFolder}/{PersistentStem(bucket)}");
        writer.EmitLayers(layers);
        var stats = writer.EmitReferences(refs, _shared, _meshesDirRes, ox, oy);
        _totals.Accumulate(stats);
        _terrain.NoteMissing(writer, stats);
        WorldspaceLightingBakes.ReportShells(writer, PersistentStem(bucket), onProgress);
        _terrain.ReportMissingLod(onProgress);
        _terrain.RecordHandover(true, bucket.X, bucket.Y, writer);
        WorldspaceLightingBakes.CloseLights(writer, stats.LightsEmitted);
        var text = writer.BuildScene("Persistent");
        Directory.CreateDirectory(persDirAbs);
        var persStem = Path.Combine(persDirAbs, PersistentStem(bucket));
        ProcessTemp.SweepDeadInOnce(persDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(persStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, text);
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        _terrain.ExaminedDedupe(true, bucket.X, bucket.Y);

        onProgress?.Invoke($"  {PersistentStem(bucket)}: {refs.Count} ref(s), placed {stats.Placed}{WorldspaceTerrainCoordinator.LodCounts(stats)} -> {sceneRel}");
        _terrain.RecordCompiledBucket(bucket);
        return sceneRel;
    }

    public void RecordExternalCompiledCell(Vector2I grid, string? plugins = null) => _terrain.RecordCompiledCell(grid, plugins);

    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> HandedOver => _terrain.HandedOver;

    public void RecordExternalHandover(string owner, IReadOnlyCollection<string> standIns) => _terrain.RecordExternalHandover(owner, standIns);

    public string? CompileFullLod(FormKey worldspace, IEnumerable<WorldspaceService.ExteriorCell> cells, FormKey? topCell, bool force,
                                  Action<string>? onProgress = null) =>
        _terrain.CompileFullLod(worldspace, cells, topCell, force, RemovedReferences, _lighting.PocketStamp(), onProgress);

    internal static JToken? MissingMeshesFor(CellManifestEntry c, IReadOnlyDictionary<Vector2I, JObject> previousCells, bool sameCell) =>
        WorldspaceTerrainCoordinator.MissingMeshesFor(new WorldspaceTerrainCoordinator.CellManifestRow(
            c.Grid, c.FormKey, c.EditorId, c.Scene, c.HasLand, c.RefCount, c.MissingMeshes, c.PreservePrevious, c.SourceReadFailed, c.InvalidateStamp),
            previousCells, sameCell);

    public readonly record struct WorldspaceManifestWriteRequest(
        string WsDirAbs,
        string RootAbs,
        string WsDirName,
        WorldspaceService.WorldspaceInfo Info,
        List<WorldspaceService.ExteriorCell> AllCells,
        Dictionary<Vector2I, CellCompileResult> Results,
        StandInStampRun StandIns);

    public static void WriteWorldspaceManifest(in WorldspaceManifestWriteRequest request, Action<string> onError)
    {
        var cells = new List<CellManifestEntry>(request.AllCells.Count);
        foreach (var c in request.AllCells)
        {
            var stem = WorldspaceCellRetry.CellStem(c.Grid.X, c.Grid.Y);
            var sceneAbs = Path.Combine(request.WsDirAbs, CellsFolder, $"{stem}.tscn");
            bool sceneExists = File.Exists(sceneAbs) && new FileInfo(sceneAbs).Length > 0;
            var landAbs = Path.Combine(request.WsDirAbs, "terrain", $"land_{c.Grid.X}_{c.Grid.Y}.res");
            bool landExists = File.Exists(landAbs);
            request.Results.TryGetValue(c.Grid, out var r);
            cells.Add(new CellManifestEntry
            {
                Grid = c.Grid,
                FormKey = c.FormKey.ToString(),
                EditorId = c.EditorId,
                Scene = sceneExists ? $"{CellsFolder}/{stem}.tscn" : null,
                HasLand = r is null || r.MetadataUnknown ? landExists : r.HasLand,
                RefCount = r?.RefCount ?? 0,
                MissingMeshes = r?.MissingMeshes,
                PreservePrevious = r is null || r.SourceReadFailed || r.MetadataUnknown,
                SourceReadFailed = r?.SourceReadFailed == true,
                InvalidateStamp = r?.RetryMarkerFailed == true,
            });
        }

        var persistent = CollectPersistentManifestEntries(request.WsDirAbs, onError);
        WriteManifest(request.WsDirAbs, request.Info, cells, persistent, request.StandIns);
        UpdateIndex(request.RootAbs, request.WsDirName, request.Info);
    }

    public static void WriteManifest(string wsDirAbs, WorldspaceService.WorldspaceInfo info,
        List<CellManifestEntry> cells, List<PersistentManifestEntry> persistent, StandInStampRun? standIns = null) =>
        WorldspaceTerrainCoordinator.WriteManifest(
            wsDirAbs,
            ManifestFile,
            TempJsonSuffix,
            info,
            cells.Select(c => new WorldspaceTerrainCoordinator.CellManifestRow(
                c.Grid, c.FormKey, c.EditorId, c.Scene, c.HasLand, c.RefCount, c.MissingMeshes, c.PreservePrevious, c.SourceReadFailed, c.InvalidateStamp)).ToList(),
            persistent.Select(p => new WorldspaceTerrainCoordinator.PersistentManifestRow(p.Bucket, p.Scene)).ToList(),
            standIns);

    public static void UpdateIndex(string worldspacesRootAbs, string wsDirName, WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.UpdateIndex(worldspacesRootAbs, wsDirName, info);

    public static string WorldspaceDirName(WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.WorldspaceDirName(info);

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        WorldspaceTerrainCoordinator.WorldspaceDirName(editorId, formKey);

    public static Lazy<WorldHeightfield>? ParentHeightsFor(WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.ParentHeightsFor(info);
}
