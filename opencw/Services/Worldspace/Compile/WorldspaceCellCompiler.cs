using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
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
    public const int ManifestEvery = 500;
    public int CompiledScenes => _terrain.CompiledScenes;

    public sealed record StandInStampRun(Hlod.StandInStamp Stamp, IReadOnlySet<Vector2I> Cells, IReadOnlySet<Vector2I> Buckets,
                                         string? HlodSourceHash = null, bool FullLod = false, string? TerrainMaterials = null,
                                         string? CompileStamp = null, string? PluginsFingerprint = null)
    {
        public JObject ToStamp() => WorldspaceTerrainCoordinator.FreshStandIn(Stamp.Version, Stamp.MinRadiusMetres, HlodSourceHash, TerrainMaterials, CompileStamp, PluginsFingerprint);
    }

    public StandInStampRun StampRun => new(CoverageStamp, _terrain.CompiledCells, _terrain.CompiledBuckets, _terrain.HlodSourceHash,
        _terrain.FullLodCompiled, _terrain.TerrainMaterialsStamp, CompileStamp, _terrain.PluginsFingerprint);

    public string? CrossCheckStandIns() => _terrain.CrossCheckStandIns();
    public string? CrossCheckDuplicates(out bool failed) => _terrain.CrossCheckDuplicates(out failed);
    public IEnumerable<string> MissingMeshLines => _terrain.MissingMeshLines;
    public string LodSummary => _terrain.BuildLodSummary(_totals);
    public string? LodWarning => _terrain.LodWarning;
    public string GroundOcclusionReport => _lighting.GroundOcclusionReport;
    public string PocketReport => _lighting.PocketReport;
    public string FixtureSummary => $"Fixture shells: {_shared.FixtureCounts}.";
    public string? RefreshGroundOcclusionPages() => _lighting.RefreshGroundOcclusionPages();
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
    }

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
        if (_references.Count >= 128) _references.Clear();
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
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        var sceneRel = $"{CellsFolder}/{WorldspaceCellRetry.CellStem(gx, gy)}.tscn";
        var cellsDirAbs = Path.Combine(_wsDirAbs, CellsFolder);
        var outAbs = Path.Combine(cellsDirAbs, $"{WorldspaceCellRetry.CellStem(gx, gy)}.tscn");
        var result = new CellCompileResult();

        PlacedCell placed;
        try { placed = CellService.ReadPlacedCell(cell.FormKey.ToString(), _env); }
        catch (Exception ex) when (ex is not CellCompileAbortedException and not OperationCanceledException)
        {
            placed = new PlacedCell { Error = ex.Message };
        }
        if (placed.Error is { } readError)
        {
            try
            {
                WorldspaceCellReadFailure.Record(_wsDirAbs, gx, gy, readError);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.RetryMarkerFailed = true;
                readError = $"{readError}; could not write retry marker: {ex.Message}";
            }
            onProgress?.Invoke($"  {WorldspaceCellRetry.CellStem(gx, gy)}: cell read failed: {readError}");
            result.Failed = result.SourceReadFailed = true;
            result.Error = readError;
            return result;
        }
        var land = WorldspaceService.ResolveWinningLandscape(cell.FormKey, elevation: true);
        bool hasLand = !_noLandscape && land?.HasHeights == true;
        var refs = placed.References.ToList();
        bool onDisk = !force && _terrain.OnDisk().Cells.TryGetValue(cell.Grid, out var oldCell)
                      && string.Equals((string?)oldCell["formKey"], cell.FormKey.ToString(), StringComparison.OrdinalIgnoreCase)
                      && string.Equals((string?)oldCell["scene"], sceneRel, StringComparison.Ordinal)
                      && CellIsUpToDate(_wsDirAbs, gx, gy) && !(_noLandscape && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy))
                      && WorldspaceTerrainCoordinator.Current(_terrain.StaleReason(false, new Vector2I(gx, gy), _lighting.PocketStamp(), RemovedReferences), WorldspaceCellRetry.CellStem(gx, gy), onProgress);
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
            onProgress?.Invoke($"  {WorldspaceCellRetry.CellStem(gx, gy)}: empty (no refs, no land).");
            return result;
        }

        if (onDisk)
        {
            onProgress?.Invoke($"  {WorldspaceCellRetry.CellStem(gx, gy)}: skip (already on disk, pass --force to rebuild).");
            result.Skipped = true;
            result.HasLand = hasLand && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy);
            _terrain.BakeCellNavmesh(cell, false, onProgress);
            return result;
        }

        var writer = _terrain.NewWriter();
        writer.Shells = _lighting.ShellsFor($"{CellsFolder}/{WorldspaceCellRetry.CellStem(gx, gy)}");
        writer.EmitLayers(placed.Layers);

        float ox = gx * WorldGrid.CellSizeFo4;
        float oy = gy * WorldGrid.CellSizeFo4;
        CellTscnWriter.Stats stats = default;
        if (refCount > 0 || writer.Shells.Count > 0) stats = writer.EmitReferences(refs, _shared, _meshesDirRes, ox, oy);
        _terrain.RecordHandover(false, gx, gy, writer);
        _totals.Accumulate(stats);
        _terrain.NoteMissing(writer, stats);
        WorldspaceLightingBakes.ReportShells(writer, WorldspaceCellRetry.CellStem(gx, gy), onProgress);
        _terrain.ReportMissingLod(onProgress);

        hasLand = _terrain.TryBuildCellTerrain(writer, cell, hasLand ? land : null, refCount, force, _lighting, onProgress, out var heightsForPockets, out var terrainError);
        result.HasLand = hasLand;
        result.MissingMeshes = stats.Missing;

        int pockets = _lighting.EmitPocketProbesAndCloseLights(writer, cell.Grid, heightsForPockets, ox, oy, refCount, stats.LightsEmitted, onProgress);
        int occluderTris = ExteriorOccluderEmitter.Emit(writer, refs, _meshesDirRes, ox, oy, heightsForPockets);

        var text = writer.BuildScene("Cell");
        Directory.CreateDirectory(cellsDirAbs);
        var cellStem = Path.Combine(cellsDirAbs, WorldspaceCellRetry.CellStem(gx, gy));
        ProcessTemp.SweepDeadInOnce(cellsDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(cellStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, text);
        var markerAbs = CellFailureMarkerPath(_wsDirAbs, gx, gy);
        if (terrainError != null) File.WriteAllText(markerAbs, terrainError);
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        if (terrainError == null) File.Delete(markerAbs);
        _terrain.ExaminedDedupe(false, gx, gy);

        onProgress?.Invoke($"  {WorldspaceCellRetry.CellStem(gx, gy)}: placed {stats.Placed}, missing {stats.Missing}, marker {stats.Markers}, land {hasLand}, pocket probes {pockets}, occluder tris {occluderTris}{WorldspaceTerrainCoordinator.LodCounts(stats)}" +
                           (duplicates > 0 ? $", exact duplicates left out {duplicates}" : "") + $" -> {sceneRel}");
        _terrain.RecordCompiledCell(new Vector2I(gx, gy));
        _terrain.BakeCellNavmesh(cell, true, onProgress);
        result.Compiled = terrainError == null;
        if (terrainError != null)
        {
            result.Failed = true;
            result.Error = terrainError;
            onProgress?.Invoke($"  {WorldspaceCellRetry.CellStem(gx, gy)}: terrain failed, cell left out of date so the next run retries it.");
        }
        return result;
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

    public void RecordExternalCompiledCell(Vector2I grid) => _terrain.RecordCompiledCell(grid);

    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> HandedOver => _terrain.HandedOver;

    public void RecordExternalHandover(string owner, IReadOnlyCollection<string> standIns) => _terrain.RecordExternalHandover(owner, standIns);

    public string? CompileFullLod(FormKey worldspace, IEnumerable<WorldspaceService.ExteriorCell> cells, FormKey? topCell, bool force,
                                  Action<string>? onProgress = null) =>
        _terrain.CompileFullLod(worldspace, cells, topCell, force, RemovedReferences, _lighting.PocketStamp(), onProgress);

    internal static JToken? MissingMeshesFor(CellManifestEntry c, IReadOnlyDictionary<Vector2I, JObject> previousCells, bool sameCell) =>
        WorldspaceTerrainCoordinator.MissingMeshesFor(new WorldspaceTerrainCoordinator.CellManifestRow(
            c.Grid, c.FormKey, c.EditorId, c.Scene, c.HasLand, c.RefCount, c.MissingMeshes, c.PreservePrevious, c.SourceReadFailed, c.InvalidateStamp),
            previousCells, sameCell);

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
            standIns == null ? null : standIns.ToStamp,
            standIns?.Cells,
            standIns?.Buckets,
            standIns?.FullLod == true,
            standIns?.CompileStamp);

    public static void UpdateIndex(string worldspacesRootAbs, string wsDirName, WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.UpdateIndex(worldspacesRootAbs, wsDirName, info);

    public static string WorldspaceDirName(WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.WorldspaceDirName(info);

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        WorldspaceTerrainCoordinator.WorldspaceDirName(editorId, formKey);

    public static Lazy<WorldHeightfield>? ParentHeightsFor(WorldspaceService.WorldspaceInfo info) =>
        WorldspaceTerrainCoordinator.ParentHeightsFor(info);
}
