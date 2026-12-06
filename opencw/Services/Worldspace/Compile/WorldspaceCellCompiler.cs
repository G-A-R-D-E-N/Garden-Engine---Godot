using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services;

public sealed partial class WorldspaceCellCompiler
{
    public const string ManifestFile = "worldspace.json";
    public const string IndexFile = "index.json";
    public const string TempJsonSuffix = ".tmp.json";
    public const string CellsFolder = "cells";
    public const string PersistentFolder = "persistent";

    public static string CellStem(int gx, int gy) => WorldspaceCellRetry.CellStem(gx, gy);

    public static string PersistentStem(Vector2I bucket) => $"pers_{bucket.X}_{bucket.Y}";

    private readonly RadicleEnvironment _env;
    private readonly bool _noLandscape;
    private readonly string _meshesDirRes;
    private readonly string _wsDirRes;
    private readonly string _wsDirAbs;
    private readonly SharedAssets _shared;
    private readonly TerrainService.TerrainTextureBaker _baker;
    private readonly Lazy<WorldHeightfield> _heights;
    private readonly TerrainReliefBaker _relief;
    private readonly Dictionary<Vector2I, FormKey> _cellsByGrid = new();
    private readonly Dictionary<Vector2I, List<LandLayer>?> _layersByGrid = new();
    private readonly GroundOcclusionBaker _groundOcclusion;
    private readonly ExteriorPockets _pockets;
    private readonly Dictionary<Vector2I, List<PlacedRef>?> _references = new();

    public IReadOnlyDictionary<Vector2I, List<PlacedRef>>? PersistentBuckets { get; set; }
    public bool PocketProbes { get; set; } = true;
    public AirPocketFinder? PocketSettings { get; set; }
    public string? PocketSlices { get => _pockets.SliceDir; set => _pockets.SliceDir = value; }

    public WorldspaceDetailFootprints Footprints { get; }

    private readonly LodModelCoverage _lodCoverage;
    private readonly Hlod.FoliageHandover _foliage;
    private readonly LodModelCoverage _fullCoverage;
    private readonly EnableLinks _enableLinks;
    private CellTscnWriter.Stats _totals;

    public double StandInMinRadiusMetres { get; init; } = Hlod.StandInRule.DefaultMinRadiusMetres;

    public Hlod.StandInStamp CoverageStamp => Hlod.StandInRule.Stamp(StandInMinRadiusMetres);

    public sealed record StandInStampRun(Hlod.StandInStamp Stamp, IReadOnlySet<Vector2I> Cells, IReadOnlySet<Vector2I> Buckets,
                                         string? HlodSourceHash = null, bool FullLod = false, string? TerrainMaterials = null,
                                         string? CompileStamp = null, string? PluginsFingerprint = null)
    {
        public JObject Fresh() => CellCompileStamp.Fresh(Stamp.Version, Stamp.MinRadiusMetres, CellTscnWriter.CompilerVersion, HlodSourceHash, TerrainMaterials, CompileStamp,
            PluginsFingerprint);
    }

    private readonly HashSet<Vector2I> _compiledCells = new();
    private readonly HashSet<Vector2I> _compiledBuckets = new();
    private readonly string _hlodSourceHash;
    private readonly string? _pluginsFingerprint;
    private int _fullLodLeftOut;
    private bool _fullLodCompiled;

    public const int ManifestEvery = 500;

    public int CompiledScenes => _compiledCells.Count + _compiledBuckets.Count;

    public StandInStampRun StampRun => new(CoverageStamp, _compiledCells, _compiledBuckets, _hlodSourceHash, _fullLodCompiled, _materials?.Stamp,
        CompileStamp, _pluginsFingerprint);

    private readonly Dictionary<string, IReadOnlyCollection<string>> _handedOver = new();

    public string? CrossCheckStandIns() =>
        WorldspaceManifestStore.CrossCheckStandIns(_wsDirAbs, _handedOver);

    private bool _lodMissingReported, _foliageReported;
    private readonly SortedSet<string> _missingModels = new(StringComparer.OrdinalIgnoreCase);
    private int _missingReferences;

    public bool SkipPlacedWater { get; set; }

    public string LodSummary =>
        $"Cell LOD handover: {_totals.LodSummary()}; {_lodCoverage.Probed} LOD model(s) probed, " +
        $"{_lodCoverage.NotDrawable} without a drawable surface, {_lodCoverage.Missing} not converted; {CoverageStamp}: " +
        $"{_fullCoverage.Probed} stand-in model(s) probed, {_fullCoverage.NotDrawable} without a drawable surface, " +
        $"{_fullCoverage.Missing} not converted; foliage handed over per the HLOD store's list {_foliage.Stamp} ({_foliage.Count} models); " +
        $"{_totals.PlacedWater} placed water reference(s) {(SkipPlacedWater ? "left to the water layer" : "kept in the cells (no water store with placed water)")}; " +
        $"{_totals.BaseWater} base-game water mesh reference(s) kept (hidden at run time while the water layer is active); " +
        $"{_enableLinks.Unresolved} enable parent(s) not found (link ignored); " +
        $"{_fullLodLeftOut} Is Full LOD reference(s) left to the full LOD layer.";

    public IEnumerable<string> MissingMeshLines => MissingMeshReport.Lines(_missingReferences, _missingModels);

    private void NoteMissing(CellTscnWriter writer, CellTscnWriter.Stats stats)
    {
        _missingModels.UnionWith(writer.MissingModels);
        _missingReferences += stats.Missing;
    }

    public string? LodWarning => _lodCoverage.Missing == 0 ? null :
        $"{_lodCoverage.Missing} LOD model(s) are not converted (first: {_lodCoverage.FirstMissing}). References that " +
        $"only have unconverted LOD models were compiled as clutter and fade out by {Hlod.ClutterFade.MaxEndMetres:0} m. " +
        "An HLOD built after those models are converted hides them while their cell is loaded, so they would be missing " +
        "between the fade and the ring: convert the LOD meshes, then recompile the cells with --force.";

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
        _onDisk = new Lazy<(Dictionary<Vector2I, JObject>, Dictionary<Vector2I, JObject>, JObject?)>(() => PreviousStamps(Path.Combine(wsDirAbs, ManifestFile)),
            System.Threading.LazyThreadSafetyMode.PublicationOnly);
        _shared = new SharedAssets(_wsDirRes, _wsDirAbs);
        _lodCoverage = new LodModelCoverage(meshesDirRes);
        _foliage = Hlod.FoliageHandover.Load(Path.Combine(wsDirAbs, Hlod.HlodStore.DirName));
        _hlodSourceHash = Hlod.HlodStore.TryReadIndex(Path.Combine(wsDirAbs, Hlod.HlodStore.DirName), out _)?.SourceHash ?? Hlod.HlodStaleness.NoStore;
        // Invariant: null means the plugin set hash could not be computed, so every compiled scene must be rebuilt.
        _pluginsFingerprint = RecordFingerprint.PluginsHashOrNull(env);
        _fullCoverage = new LodModelCoverage(meshesDirRes);
        _enableLinks = new EnableLinks(GameLoader.Records.Environment);
        var catalog = new LandscapeTextureCatalog();
        var materialsDirAbs = TerrainMaterialPackage.DirFor(worldspacesRootAbs);
        _materials = TerrainMaterialTable.Load(materialsDirAbs, out var materialsError);
        if (materialsError != null) throw new InvalidDataException($"terrain material table: {materialsError}");
        _baker = new TerrainService.TerrainTextureBaker(catalog, worldspacesRootRes, worldspacesRootAbs, _materials, materialsDirAbs);
        _heights = heights;
        Footprints = new WorldspaceDetailFootprints(worldspace, meshesDirRes,
            (x, y) => heights.Value.TriangleHeight(x, y));
        _relief = new TerrainReliefBaker(catalog, worldspacesRootRes, worldspacesRootAbs, reliefStrength);
        var triangles = new ReferenceTriangles(meshesDirRes) { HiddenPlaced = HiddenFromBakes };
        _groundOcclusion = new GroundOcclusionBaker(triangles);
        _pockets = new ExteriorPockets(triangles);
    }

    public string GroundOcclusionReport =>
        $"Ground occlusion: {_groundOcclusion.Cells} cell(s) baked in {_groundOcclusion.Ticks / (double)System.Diagnostics.Stopwatch.Frequency:0.0} s; " +
        $"{CardCoverage.Unmeasured} card mesh surface(s) without a readable cutout kept the fixed card opacity.";

    public string PocketReport => _pockets.Report;

    private readonly Dictionary<Vector2I, byte[]> _groundAoBakes = new();

    public string? RefreshGroundOcclusionPages() =>
        _groundAoBakes.Count == 0 ? null : GroundOcclusionPages.Refresh(_wsDirRes, _wsDirAbs, _groundAoBakes);

    private const int GroundSourceRadius = 2;

    public RemovedRefSet RemovedReferences { get; init; } = RemovedRefSet.Empty;

    private bool Removed(PlacedRef r) => RemovedReferences.Matched(r.FormKey);

    private void LeaveOutRemoved(List<PlacedRef> refs) => refs.RemoveAll(r => Removed(r));

    private bool HiddenFromBakes(PlacedRef r) =>
        RemovedReferences.MatchedInBake(r.FormKey) || WorldRefRule.LeftOutOfBakes(r) || !CellTscnWriter.InitiallyEnabled(r, _enableLinks.Link);

    private List<PlacedRef>? References(Vector2I grid)
    {
        if (_references.TryGetValue(grid, out var refs)) return refs;
        refs = _cellsByGrid.TryGetValue(grid, out var key) && CellService.ReadPlacedCell(key.ToString(), _env) is { Error: null } placed
            ? placed.References.ToList() : null;
        if (refs != null) Dedupe?.LeaveOut(new Hlod.HlodOwner(false, grid.X, grid.Y).ToString(), refs, record: false);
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
                if (References(neighbour) is { } cellRefs) sources.Add(cellRefs);
                if (buckets.Add(bucket) && PersistentBuckets?.GetValueOrDefault(bucket) is { } persistent)
                {
                    if (_dedupedBuckets.Add(bucket)) Dedupe?.LeaveOut(new Hlod.HlodOwner(true, bucket.X, bucket.Y).ToString(), persistent, record: false);
                    sources.Add(persistent);
                }
            }
        return sources;
    }

    public TerrainReliefBaker Relief => _relief;

    public sealed class CellCompileResult
    {
        public bool Compiled;
        public bool Skipped;
        public bool Failed;
        public bool SourceReadFailed;
        public bool RetryMarkerFailed;
        public string? Error;
        public bool HasLand;
        public int RefCount;
        public int? MissingMeshes;
    }

    public CellCompileResult CompileCell(WorldspaceService.ExteriorCell cell, bool force, Action<string>? onProgress = null)
    {
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        var sceneRel = $"{CellsFolder}/{CellStem(gx, gy)}.tscn";
        var cellsDirAbs = Path.Combine(_wsDirAbs, CellsFolder);
        var outAbs = Path.Combine(cellsDirAbs, $"{CellStem(gx, gy)}.tscn");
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
            onProgress?.Invoke($"  {CellStem(gx, gy)}: cell read failed: {readError}");
            result.Failed = result.SourceReadFailed = true;
            result.Error = readError;
            return result;
        }
        var land = WorldspaceService.ResolveWinningLandscape(cell.FormKey, elevation: true);
        bool hasLand = !_noLandscape && land?.HasHeights == true;
        var refs = placed.References.ToList();
        bool onDisk = !force && OnDisk().Cells.TryGetValue(cell.Grid, out var oldCell)
                      && string.Equals((string?)oldCell["formKey"], cell.FormKey.ToString(), StringComparison.OrdinalIgnoreCase)
                      && string.Equals((string?)oldCell["scene"], sceneRel, StringComparison.Ordinal)
                      && CellIsUpToDate(_wsDirAbs, gx, gy) && !(_noLandscape && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy))
                      && Current(StaleReason(false, new Vector2I(gx, gy)), CellStem(gx, gy), onProgress);
        int duplicates = Dedupe?.LeaveOut(new Hlod.HlodOwner(false, gx, gy).ToString(), refs, record: false).Count ?? 0;
        LeaveOutRemoved(refs);
        LeaveOutFullLod(refs);
        int refCount = refs.Count;
        result.RefCount = refCount;
        result.HasLand = hasLand;

        if (refCount == 0 && !hasLand)
        {
            if (File.Exists(outAbs)) File.Delete(outAbs);
            if (File.Exists(CellFailureMarkerPath(_wsDirAbs, gx, gy))) File.Delete(CellFailureMarkerPath(_wsDirAbs, gx, gy));
            onProgress?.Invoke($"  {CellStem(gx, gy)}: empty (no refs, no land).");
            return result;
        }

        if (onDisk)
        {
            onProgress?.Invoke($"  {CellStem(gx, gy)}: skip (already on disk, pass --force to rebuild).");
            result.Skipped = true;
            result.HasLand = hasLand && WorldspaceSceneProbe.SceneHasTerrain(outAbs, gx, gy);
            BakeNavmesh(cell, false, onProgress);
            return result;
        }

        var writer = NewWriter();
        writer.Shells = ShellsFor($"{CellsFolder}/{CellStem(gx, gy)}");
        writer.EmitLayers(placed.Layers);

        float ox = gx * WorldGrid.CellSizeFo4;
        float oy = gy * WorldGrid.CellSizeFo4;
        CellTscnWriter.Stats stats = default;
        if (refCount > 0 || writer.Shells.Count > 0) stats = writer.EmitReferences(refs, _shared, _meshesDirRes, ox, oy);
        _handedOver[new Hlod.HlodOwner(false, gx, gy).ToString()] = writer.StandInRefs.ToArray();
        _totals.Add(stats);
        NoteMissing(writer, stats);
        ReportShells(writer, CellStem(gx, gy), onProgress);
        ReportMissingLod(onProgress);

        float[,]? heightsForPockets = null;
        string? terrainError = null;
        if (hasLand)
        {
            TerrainService.TerrainResult? terrain = null;
            try
            {
                var terrainDirRes = $"{_wsDirRes}/terrain";
                var terrainDirAbs = Path.Combine(_wsDirAbs, "terrain");
                byte[]? mask = null;
                try { mask = Footprints.MaskFor(gx, gy); }
                catch (Exception ex) { onProgress?.Invoke($"  {CellStem(gx, gy)}: detail mask failed: {ex.Message}"); }
                terrain = TerrainService.BuildCell(land!, cell.Grid, terrainDirRes, terrainDirAbs, _baker,
                    msg => onProgress?.Invoke(msg), CanonicalCellHeights(gx, gy, onProgress), ltex => _relief.Resolve(ltex, force), mask,
                    (dx, dy) => LayersAt(gx + dx, gy + dy), force);
            }
            catch (Exception ex)
            {
                terrainError = ex.Message;
                onProgress?.Invoke($"  {CellStem(gx, gy)}: terrain build failed: {ex.Message}");
            }
            if (terrain != null)
            {
                heightsForPockets = terrain.Heights;
                terrain.GroundOcclusionResPath = BakeGroundOcclusion(cell.Grid, GroundHeights(cell.Grid, terrain));
                CellTerrainEmitter.Emit(writer, terrain, _materials);
            }
            else hasLand = false;
        }
        else if (refCount > 0 && ParentHeights != null) BakeParentLandOcclusion(cell.Grid);
        result.HasLand = hasLand;
        result.MissingMeshes = stats.Missing;

        int pockets = 0;
        if (PocketProbes && refCount > 0)
        {
            var specs = _pockets.Plan(Sources(cell.Grid, 1), heightsForPockets, (float)WorldGrid.CellSizeGodot, ox, oy, PocketSettings);
            pockets = RoomProbePlanner.AppendSpecs(writer.NodeLines, specs, RoomProbePlanner.PocketGroupName, "PocketProbe");
            foreach (var line in _pockets.RoofReport) onProgress?.Invoke($"    {line}");
            _pockets.RoofReport.Clear();
            foreach (var p in _pockets.Last)
                onProgress?.Invoke(FormattableString.Invariant($"    pocket ({p.Center.X:F1}, {p.Center.Y:F1}, {p.Center.Z:F1}) size ({p.Size.X:F1}, {p.Size.Y:F1}, {p.Size.Z:F1}) yaw {p.YawDeg:F0} air {p.AirVolumeM3:F0} m3 closure {p.Closure:F2} walls {p.WallFaces} blend {p.BlendDistance:F2} open {p.Open}"));
        }
        CellLightWriter.CloseCell(writer.NodeLines, writer.EnsureExt, stats.Lights);

        var text = writer.BuildScene("Cell");
        Directory.CreateDirectory(cellsDirAbs);
        var cellStem = Path.Combine(cellsDirAbs, CellStem(gx, gy));
        ProcessTemp.SweepDeadInOnce(cellsDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(cellStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, text);
        var markerAbs = CellFailureMarkerPath(_wsDirAbs, gx, gy);
        if (terrainError != null) File.WriteAllText(markerAbs, terrainError);
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        if (terrainError == null) File.Delete(markerAbs);
        Dedupe?.Examined(new Hlod.HlodOwner(false, gx, gy).ToString());

        onProgress?.Invoke($"  {CellStem(gx, gy)}: placed {stats.Placed}, missing {stats.Missing}, marker {stats.Markers}, land {hasLand}, pocket probes {pockets}{LodCounts(stats)}" +
                           (duplicates > 0 ? $", exact duplicates left out {duplicates}" : "") + $" -> {sceneRel}");
        _compiledCells.Add(new Vector2I(gx, gy));
        BakeNavmesh(cell, true, onProgress);
        result.Compiled = terrainError == null;
        if (terrainError != null)
        {
            result.Failed = true;
            result.Error = terrainError;
            onProgress?.Invoke($"  {CellStem(gx, gy)}: terrain failed, cell left out of date so the next run retries it.");
        }
        return result;
    }

    // Invariant: a cell is current only while its scene exists and no failed terrain build is recorded beside it.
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

    private void BakeNavmesh(WorldspaceService.ExteriorCell cell, bool force, Action<string>? onProgress)
    {
        var rel = $"{CellsFolder}/{CellStem(cell.Grid.X, cell.Grid.Y)}{NavmeshCache.Extension}";
        var abs = Path.Combine(_wsDirAbs, rel);
        if (!force && File.Exists(abs))
        {
            var readable = NavmeshCache.TryReadPlugins($"{_wsDirRes}/{rel}", out var recorded);
            if (NavmeshCache.SidecarCurrent(readable, recorded, _pluginsFingerprint)) return;
            onProgress?.Invoke($"  {CellStem(cell.Grid.X, cell.Grid.Y)}: navmesh sidecar is stale (plugin set changed or unreadable), rebaking.");
        }
        var hadSidecar = File.Exists(abs);
        try
        {
            var baked = NavmeshCache.Bake(_env, cell.FormKey.ToString(), cell.Grid.X * WorldGrid.CellSizeFo4, cell.Grid.Y * WorldGrid.CellSizeFo4,
                $"{_wsDirRes}/{rel}", abs, onProgress);
            if (!baked && hadSidecar && File.Exists(abs))
                onProgress?.Invoke($"  {CellStem(cell.Grid.X, cell.Grid.Y)}: navmesh rebake failed, keeping the previous sidecar.");
        }
        catch (Exception ex) { onProgress?.Invoke($"  {CellStem(cell.Grid.X, cell.Grid.Y)}: navmesh failed: {ex.Message}"); }
    }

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
                      && Current(StaleReason(true, bucket), PersistentStem(bucket), onProgress);
        Dedupe?.LeaveOut(new Hlod.HlodOwner(true, bucket.X, bucket.Y).ToString(), refs, record: false);
        LeaveOutRemoved(refs);
        LeaveOutFullLod(refs);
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
        var writer = NewWriter();
        writer.Shells = ShellsFor($"{PersistentFolder}/{PersistentStem(bucket)}");
        writer.EmitLayers(layers);
        var stats = writer.EmitReferences(refs, _shared, _meshesDirRes, ox, oy);
        _totals.Add(stats);
        NoteMissing(writer, stats);
        ReportShells(writer, PersistentStem(bucket), onProgress);
        ReportMissingLod(onProgress);
        _handedOver[new Hlod.HlodOwner(true, bucket.X, bucket.Y).ToString()] = writer.StandInRefs.ToArray();
        CellLightWriter.CloseCell(writer.NodeLines, writer.EnsureExt, stats.Lights);
        var text = writer.BuildScene("Persistent");
        Directory.CreateDirectory(persDirAbs);
        var persStem = Path.Combine(persDirAbs, PersistentStem(bucket));
        ProcessTemp.SweepDeadInOnce(persDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(persStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, text);
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        Dedupe?.Examined(new Hlod.HlodOwner(true, bucket.X, bucket.Y).ToString());

        onProgress?.Invoke($"  {PersistentStem(bucket)}: {refs.Count} ref(s), placed {stats.Placed}{LodCounts(stats)} -> {sceneRel}");
        _compiledBuckets.Add(bucket);
        return sceneRel;
    }

    public string? CompileFullLod(FormKey worldspace, IEnumerable<WorldspaceService.ExteriorCell> cells, FormKey? topCell, bool force,
                                  Action<string>? onProgress = null)
    {
        var outAbs = Path.Combine(_wsDirAbs, Hlod.FullLodLayer.SceneFile);
        if (!force && File.Exists(outAbs) && new FileInfo(outAbs).Length > 0
            && Current(FullLodStaleReason(), Hlod.FullLodLayer.SceneFile, onProgress))
        {
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: skip (already on disk, pass --force to rebuild).");
            return Hlod.FullLodLayer.SceneFile;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (flagged, inTopCell) = WorldspaceService.FullLodSources(worldspace);
        var sources = cells.Where(c => flagged.Contains(c.FormKey)).OrderBy(c => c.Grid.X).ThenBy(c => c.Grid.Y).Select(c => c.FormKey).ToList();
        if (inTopCell && topCell is { } topKey) sources.Add(topKey);

        var writer = new CellTscnWriter { NoClutterFade = true, SkipPlacedWater = SkipPlacedWater, EnableParents = _enableLinks.Link };
        CellTscnWriter.Stats stats = default;
        int count = 0;
        var unnamedSky = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var gridOf = new Dictionary<FormKey, Vector2I>();
        foreach (var c in cells) gridOf.TryAdd(c.FormKey, c.Grid);
        var topDuplicates = (inTopCell && topCell is { } top ? Dedupe?.BucketDuplicates(_env, top, record: false) : null) ?? new HashSet<string>();
        foreach (var source in sources)
        {
            var sourceCell = CellService.ReadPlacedCell(source.ToString(), _env);
            var all = sourceCell.Error == null ? sourceCell.References.ToList() : new List<PlacedRef>();
            if (gridOf.TryGetValue(source, out var grid)) Dedupe?.LeaveOut(new Hlod.HlodOwner(false, grid.X, grid.Y).ToString(), all, record: false);
            var layer = all.Where(r => IsFullLod(r) && !Removed(r) && !topDuplicates.Contains(r.FormKey)).ToList();
            count += layer.Count;
            foreach (var r in layer)
                if (WorldRefRule.UnnamedSky(r) is { } sky) unnamedSky[sky] = unnamedSky.GetValueOrDefault(sky) + 1;
            if (layer.Count > 0) stats.Add(writer.EmitReferences(layer, _shared, _meshesDirRes));
        }
        NoteMissing(writer, stats);
        if (unnamedSky.Count > 0)
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: sky models drawn but never solid: " +
                               string.Join(", ", unnamedSky.Select(kv => $"{kv.Key} x{kv.Value}")) + ".");
        if (count == 0)
        {
            if (File.Exists(outAbs)) File.Delete(outAbs);
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: no Is Full LOD references in {sources.Count} flagged cell(s).");
            return null;
        }
        var fullStem = Path.Combine(_wsDirAbs, "fulllod");
        ProcessTemp.SweepDeadInOnce(_wsDirAbs, CellCompiler.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(fullStem, CellCompiler.TempSceneSuffix);
        File.WriteAllText(tmp, writer.BuildScene("FullLod"));
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        _fullLodCompiled = true;
        onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: {count} Is Full LOD reference(s) from {sources.Count} cell(s), placed {stats.Placed}, " +
                           $"missing {stats.Missing}, sky cards left out {stats.SkyCards}, in {sw.Elapsed.TotalSeconds:F1} s.");
        return Hlod.FullLodLayer.SceneFile;
    }

    private static bool IsFullLod(PlacedRef r) => Hlod.FullLodLayer.Includes(r.Flags, r.BaseType, r.ModelPath);

    private void LeaveOutFullLod(List<PlacedRef> refs) => _fullLodLeftOut += refs.RemoveAll(IsFullLod);

    private void ReportMissingLod(Action<string>? onProgress)
    {
        if (!_foliageReported && _foliage.Warning != null)
            onProgress?.Invoke($"  WARNING: {_foliage.Warning}; cells compiled now keep the clutter fade on all foliage. Rebuild the HLOD first.");
        _foliageReported = true;
        if (_lodMissingReported || _lodCoverage.Missing == 0) return;
        _lodMissingReported = true;
        onProgress?.Invoke($"  WARNING: LOD model {_lodCoverage.FirstMissing} is not converted; references that only have " +
                           "unconverted LOD models fade like clutter (see the LOD summary at the end of the run).");
    }

    private static string LodCounts(CellTscnWriter.Stats s) =>
        s.LodProxies + s.EditorMarkers + s.MixedScols + s.PartsFaded + s.ExtraNodes + s.UncoveredFaded + s.SkyCards == 0 ? "" : $" ({s.LodSummary()})";

    private List<LandLayer>? LayersAt(int gx, int gy)
    {
        var grid = new Vector2I(gx, gy);
        if (_layersByGrid.TryGetValue(grid, out var cached)) return cached;
        if (_layersByGrid.Count >= 1024) _layersByGrid.Clear();
        List<LandLayer>? layers = null;
        if (_cellsByGrid.TryGetValue(grid, out var cell) && WorldspaceService.ResolveWinningLandscape(cell, elevation: true) is { HasHeights: true } land)
            layers = TerrainService.DecodeLayers(land);
        return _layersByGrid[grid] = layers;
    }

    private bool _canonicalUnavailable;

    private float[]? CanonicalCellHeights(int gx, int gy, Action<string>? onProgress)
    {
        if (_canonicalUnavailable) return null;
        WorldHeightfield world;
        try { world = _heights.Value; }
        catch (Exception ex)
        {
            _canonicalUnavailable = true;
            onProgress?.Invoke($"  shared LAND heights unavailable ({ex.Message}); cells keep their own edges.");
            return null;
        }
        if (!world.HasCell(gx, gy)) return null;

        const int q = TerrainLodConstants.PatchQuads, r = TerrainLodConstants.PatchVerts + 2;
        long i0 = (long)gx * q, j0 = (long)gy * q;
        var heights = new float[r * r];
        for (int y = -1; y <= q + 1; y++)
            for (int x = -1; x <= q + 1; x++)
            {
                if (!world.TrySample(i0 + x, j0 + y, out float h))
                    h = world.Sample(i0 + Math.Clamp(x, 0, q), j0 + Math.Clamp(y, 0, q));
                heights[(y + 1) * r + x + 1] = h;
            }
        return heights;
    }

    public sealed class CellManifestEntry
    {
        public Vector2I Grid;
        public string FormKey = "";
        public string? EditorId;
        public string? Scene;
        public bool HasLand;
        public int RefCount;
        public int? MissingMeshes;
        public bool PreservePrevious;
        public bool SourceReadFailed;
        public bool InvalidateStamp;
    }

    public sealed class PersistentManifestEntry
    {
        public Vector2I Bucket;
        public string Scene = "";
    }

    public string FixtureSummary => $"Fixture shells: {_shared.FixtureCounts}.";

    private IReadOnlyList<FixtureShellRow> ShellsFor(string sceneRel) =>
        _shared.FixtureShells.For($"worldspaces/{Path.GetFileName(Path.TrimEndingDirectorySeparator(_wsDirAbs))}/{sceneRel}");

    private static void ReportShells(CellTscnWriter writer, string scene, Action<string>? onProgress)
    {
        if (writer.Shells.Count > 0) onProgress?.Invoke($"  {scene}: {writer.Fixture}.");
    }

    private CellTscnWriter NewWriter() =>
        new()
        {
            Coverage = _lodCoverage, FullCoverage = _fullCoverage, StandInMinRadiusMetres = StandInMinRadiusMetres,
            Foliage = _foliage, SkipPlacedWater = SkipPlacedWater, EnableParents = _enableLinks.Link,
        };

    internal static JToken? MissingMeshesFor(CellManifestEntry c, IReadOnlyDictionary<Vector2I, JObject> previousCells, bool sameCell) =>
        ManifestCellPolicy.MissingMeshes(c.MissingMeshes, c.Scene, previousCells.GetValueOrDefault(c.Grid), sameCell);

    public static void WriteManifest(string wsDirAbs, WorldspaceService.WorldspaceInfo info,
        List<CellManifestEntry> cells, List<PersistentManifestEntry> persistent, StandInStampRun? standIns = null)
    {
        var outPath = Path.Combine(wsDirAbs, ManifestFile);
        var (previousCells, previousBuckets, previous) = WorldspaceManifestStore.PreviousStamps(outPath);
        var cellsArr = new JArray();
        foreach (var c in cells)
        {
            previousCells.TryGetValue(c.Grid, out var old);
            var input = new ManifestCellWrite.CellInput(c.Grid.X, c.Grid.Y, c.FormKey, c.EditorId, c.Scene, c.HasLand, c.RefCount,
                c.MissingMeshes, c.PreservePrevious, c.SourceReadFailed);
            cellsArr.Add(ManifestCellWrite.Publish(old as JObject, input, old as JObject,
                standIns != null && standIns.Cells.Contains(c.Grid) ? standIns.Fresh() : null, c.InvalidateStamp));
        }

        var persArr = new JArray();
        foreach (var p in persistent)
        {
            var entry = new JObject
            {
                ["bucket"] = new JArray(p.Bucket.X, p.Bucket.Y),
                ["scene"] = p.Scene,
            };
            AddStamps(entry, p.Bucket, p.Scene.Length > 0, standIns, standIns?.Buckets, previousBuckets);
            persArr.Add(entry);
        }

        WorldspaceManifestStore.WriteManifestDocument(
            wsDirAbs,
            ManifestFile,
            TempJsonSuffix,
            info,
            cellsArr,
            persArr,
            standIns?.FullLod == true,
            standIns?.CompileStamp,
            previous,
            WorldspaceDirName);
    }

    private static void AddStamps(JObject entry, Vector2I key, bool hasScene, StandInStampRun? run, IReadOnlySet<Vector2I>? compiled,
                                  Dictionary<Vector2I, JObject> previous) =>
        CellCompileStamp.Apply(entry, hasScene, run != null && compiled != null && compiled.Contains(key) ? run.Fresh() : null,
            previous.GetValueOrDefault(key));

    public static void UpdateIndex(string worldspacesRootAbs, string wsDirName, WorldspaceService.WorldspaceInfo info) =>
        WorldspaceIndexMaintenance.Update(worldspacesRootAbs, wsDirName, info.FormKey.ToString(), info.EditorId, info.Name);

    private static (Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest) PreviousStamps(
        string manifestPath) => WorldspaceManifestStore.PreviousStamps(manifestPath);

    public static string WorldspaceDirName(WorldspaceService.WorldspaceInfo info) => WorldspaceDirName(info.EditorId, info.FormKey.ToString());

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        CellTscnWriter.SanitizeNodeName(string.IsNullOrWhiteSpace(editorId) ? formKey : editorId!);

    public PlacementDedupe? Dedupe { get; init; }

    private readonly HashSet<Vector2I> _dedupedBuckets = new();

    public string? CrossCheckDuplicates(out bool failed) =>
        WorldspaceManifestStore.CrossCheckDuplicates(_wsDirAbs, out failed);

    public Lazy<WorldHeightfield>? ParentHeights { get; init; }

    public static Lazy<WorldHeightfield>? ParentHeightsFor(WorldspaceService.WorldspaceInfo info)
    {
        if (!WorldspaceParentFlagNames.Has(info.ParentFlags, WorldspaceParentFlags.UseLandData)
            || !GameLoader.TryParseKey(info.ParentWorldspace ?? "", out var parent)) return null;
        return new Lazy<WorldHeightfield>(() =>
        {
            var world = WorldspaceService.ReadLandHeights(parent, WorldspaceService.GetWorldspaceInfo(parent).DefaultLandHeight, msg => GD.Print(msg));
            GD.Print($"Ground AO on the parent's land: read {world.CellCount} LAND cells of {parent}.");
            return world;
        });
    }

    private string BakeGroundOcclusion(Vector2I grid, Func<long, long, float> heights)
    {
        float quad = (float)(TerrainLodConstants.SampleSpacingFo4 * WorldScale.Fo4ToGodot);
        var texels = _groundOcclusion.Bake(heights, grid.X, grid.Y, quad, Sources(grid, GroundSourceRadius));
        _groundAoBakes[grid] = texels;
        var image = Image.CreateFromData(GroundOcclusion.Resolution, GroundOcclusion.Resolution, false, Image.Format.L8, texels);
        var rel = $"terrain/groundao_{grid.X}_{grid.Y}.res";
        Directory.CreateDirectory(Path.Combine(_wsDirAbs, "terrain"));
        TerrainService.SaveAtomic(ImageTexture.CreateFromImage(image), $"{_wsDirRes}/{rel}", Path.Combine(_wsDirAbs, rel));
        GroundOcclusionPages.WriteStamp(_wsDirAbs, grid.X, grid.Y);
        return $"{_wsDirRes}/{rel}";
    }

    private void BakeParentLandOcclusion(Vector2I grid)
    {
        var world = ParentHeights!.Value;
        if (world.HasCell(grid.X, grid.Y)) BakeGroundOcclusion(grid, HeightsOf(world, grid));
    }

    private static Func<long, long, float> HeightsOf(WorldHeightfield world, Vector2I grid)
    {
        const int q = TerrainLodConstants.PatchQuads;
        long i0 = (long)grid.X * q, j0 = (long)grid.Y * q;
        float s = WorldScale.Fo4ToGodot;
        return (i, j) => (world.TrySample(i, j, out float h) ? h : world.Sample(Math.Clamp(i, i0, i0 + q), Math.Clamp(j, j0, j0 + q))) * s;
    }

    private Func<long, long, float> GroundHeights(Vector2I grid, TerrainService.TerrainResult terrain)
    {
        if (!_canonicalUnavailable && _heights.Value.HasCell(grid.X, grid.Y)) return HeightsOf(_heights.Value, grid);
        const int q = TerrainLodConstants.PatchQuads;
        long i0 = (long)grid.X * q, j0 = (long)grid.Y * q;
        var own = terrain.Heights;
        return (i, j) => own[Math.Clamp(i - i0, 0, q), Math.Clamp(j - j0, 0, q)];
    }

    private readonly Lazy<(Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest)> _onDisk;

    private string? _compileStamp;

    public string CompileStamp => _compileStamp ??= CellCompileStamp.For(CellTscnWriter.CompilerVersion,
        Dedupe == null ? null : DuplicatePlacements.RuleVersion, PocketStamp(), StandInMinRadiusMetres, SkipPlacedWater,
        CellCompileStamp.RemovedRefs(RemovedReferences.Keys), _pluginsFingerprint);

    private string PocketStamp()
    {
        var s = PocketSettings;
        return CellCompileStamp.Pockets(PocketProbes, s?.CellSize ?? Lighting.AirPocketFinder.DefaultCellSize,
            s?.OpeningSize ?? Lighting.AirPocketFinder.DefaultOpeningSize, s?.VerticalOpeningSize ?? Lighting.AirPocketFinder.DefaultVerticalOpeningSize,
            s?.MinClosure ?? Lighting.AirPocketFinder.DefaultMinClosure, s?.BlendOverride);
    }

    private (Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest) OnDisk() => _onDisk.Value;

    private string? StaleReason(bool bucket, Vector2I key)
    {
        var (cells, buckets, _) = OnDisk();
        return CellCompileStamp.StaleReason((bucket ? buckets : cells).TryGetValue(key, out var entry) ? entry[CellCompileStamp.Field] : null, CompileStamp,
            _pluginsFingerprint == null);
    }

    private string? FullLodStaleReason() => CellCompileStamp.StaleReason(OnDisk().Manifest?[CellCompileStamp.FullLodField], CompileStamp, _pluginsFingerprint == null);

    private static bool Current(string? staleReason, string scene, Action<string>? onProgress)
    {
        if (staleReason == null) return true;
        onProgress?.Invoke($"  {scene}: on disk but stale ({staleReason}), rebuilding.");
        return false;
    }

    private readonly TerrainMaterialTable? _materials;

}
