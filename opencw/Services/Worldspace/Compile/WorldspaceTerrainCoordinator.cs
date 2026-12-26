using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services;

internal sealed class WorldspaceTerrainCoordinator
{
    internal sealed record CellManifestRow(Vector2I Grid, string FormKey, string? EditorId, string? Scene, bool HasLand,
        int RefCount, int? MissingMeshes, bool PreservePrevious, bool SourceReadFailed, bool InvalidateStamp);

    internal sealed record PersistentManifestRow(Vector2I Bucket, string Scene);

    private readonly RadicleEnvironment _env;
    private readonly string _meshesDirRes;
    private readonly string _wsDirRes;
    private readonly string _wsDirAbs;
    private readonly SharedAssets _shared;
    private readonly IReadOnlyDictionary<Vector2I, FormKey> _cellsByGrid;
    private readonly TerrainService.TerrainTextureBaker _baker;
    private readonly Lazy<WorldHeightfield> _heights;
    private readonly TerrainReliefBaker _relief;
    private readonly Dictionary<Vector2I, List<LandLayer>?> _layersByGrid = new();
    private readonly TerrainMaterialTable? _materials;
    private readonly LodModelCoverage _lodCoverage;
    private readonly Hlod.FoliageHandover _foliage;
    private readonly LodModelCoverage _fullCoverage;
    private readonly EnableLinks _enableLinks;
    private readonly HashSet<Vector2I> _compiledCells = new();
    private readonly HashSet<Vector2I> _compiledBuckets = new();
    private readonly string _hlodSourceHash;
    private readonly string? _pluginsFingerprint;
    private readonly CellPluginStamp? _pluginStamps;
    private readonly Lazy<FormKey?> _topCell;
    private readonly Dictionary<Vector2I, string> _cellPlugins = new();
    private const int MaxStampFailureLogs = 5;
    private int _stampFailures;
    private int _fullLodLeftOut;
    private bool _fullLodCompiled;
    private readonly Dictionary<string, IReadOnlyCollection<string>> _handedOver = new();
    private bool _lodMissingReported, _foliageReported;
    private readonly SortedSet<string> _missingModels = new(StringComparer.OrdinalIgnoreCase);
    private int _missingReferences;
    private readonly Lazy<(Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest)> _onDisk;
    private string? _stampWithoutPlugins;
    private bool _canonicalUnavailable;
    private readonly HashSet<Vector2I> _dedupedBuckets = new();

    public WorldspaceDetailFootprints Footprints { get; }
    public TerrainReliefBaker Relief => _relief;
    public PlacementDedupe? Deduper { get; set; }
    public Lazy<WorldHeightfield>? ParentHeights { get; set; }
    public double StandInMinRadiusMetres { get; set; } = Hlod.StandInRule.DefaultMinRadiusMetres;
    public Hlod.StandInStamp CoverageStamp => Hlod.StandInRule.Stamp(StandInMinRadiusMetres);
    public int CompiledScenes => _compiledCells.Count + _compiledBuckets.Count;
    public IReadOnlySet<Vector2I> CompiledCells => _compiledCells;
    public IReadOnlyDictionary<Vector2I, string> CompiledCellPlugins => _cellPlugins;
    public IReadOnlySet<Vector2I> CompiledBuckets => _compiledBuckets;
    public string HlodSourceHash => _hlodSourceHash;
    public bool FullLodCompiled => _fullLodCompiled;
    public string? TerrainMaterialsStamp => _materials?.Stamp;
    public string? PluginsFingerprint => _pluginsFingerprint;
    public bool SkipPlacedWater { get; set; }

    public WorldspaceTerrainCoordinator(RadicleEnvironment env, FormKey worldspace, string meshesDirRes, string wsDirRes, string wsDirAbs,
        string worldspacesRootRes, string worldspacesRootAbs, string manifestFile, Lazy<WorldHeightfield> heights,
        IReadOnlyDictionary<Vector2I, FormKey> cellsByGrid, SharedAssets shared, float reliefStrength)
    {
        _env = env;
        _meshesDirRes = meshesDirRes;
        _wsDirRes = wsDirRes;
        _wsDirAbs = wsDirAbs;
        _cellsByGrid = cellsByGrid;
        _shared = shared;
        _onDisk = new Lazy<(Dictionary<Vector2I, JObject>, Dictionary<Vector2I, JObject>, JObject?)>(
            () => WorldspaceManifestStore.PreviousStamps(Path.Combine(wsDirAbs, manifestFile)),
            System.Threading.LazyThreadSafetyMode.PublicationOnly);
        _lodCoverage = new LodModelCoverage(meshesDirRes);
        _foliage = Hlod.FoliageHandover.Load(Path.Combine(wsDirAbs, Hlod.HlodStore.DirName));
        _hlodSourceHash = Hlod.HlodStore.TryReadIndex(Path.Combine(wsDirAbs, Hlod.HlodStore.DirName), out _)?.SourceHash ?? Hlod.HlodStaleness.NoStore;
        _pluginsFingerprint = RecordFingerprint.PluginsHashOrNull(env);
        _pluginStamps = EnvPluginStamps.For(env);
        _topCell = new Lazy<FormKey?>(() => WorldspaceService.EffectiveTopCellKey(env, worldspace));
        _fullCoverage = new LodModelCoverage(meshesDirRes);
        _enableLinks = new EnableLinks(GameLoader.Records.Environment);
        var catalog = new LandscapeTextureCatalog(WorldspaceTerrainLod.ReadLandscapeTexture);
        var materialsDirAbs = TerrainMaterialPackage.DirFor(worldspacesRootAbs);
        _materials = TerrainMaterialTable.Load(materialsDirAbs, out var materialsError);
        if (materialsError != null) throw new InvalidDataException($"terrain material table: {materialsError}");
        _baker = new TerrainService.TerrainTextureBaker(catalog, worldspacesRootRes, worldspacesRootAbs, _materials, materialsDirAbs);
        _heights = heights;
        Footprints = new WorldspaceDetailFootprints(worldspace, meshesDirRes, (x, y) => heights.Value.TriangleHeight(x, y));
        _relief = new TerrainReliefBaker(catalog, worldspacesRootRes, worldspacesRootAbs, reliefStrength);
    }

    public IEnumerable<string> MissingMeshLines => MissingMeshReport.Lines(_missingReferences, _missingModels);

    public string? CrossCheckStandIns() => WorldspaceManifestStore.CrossCheckStandIns(_wsDirAbs, _handedOver);

    public string? CrossCheckDuplicates(out bool failed) => WorldspaceManifestStore.CrossCheckDuplicates(_wsDirAbs, out failed);

    public string BuildLodSummary(CellTscnWriter.Stats totals) =>
        $"Cell LOD handover: {totals.LodSummary()}; {_lodCoverage.Probed} LOD model(s) probed, " +
        $"{_lodCoverage.NotDrawable} without a drawable surface, {_lodCoverage.Missing} not converted; {CoverageStamp}: " +
        $"{_fullCoverage.Probed} stand-in model(s) probed, {_fullCoverage.NotDrawable} without a drawable surface, " +
        $"{_fullCoverage.Missing} not converted; foliage handed over per the HLOD store's list {_foliage.Stamp} ({_foliage.Count} models); " +
        $"{totals.PlacedWater} placed water reference(s) {(SkipPlacedWater ? "left to the water layer" : "kept in the cells (no water store with placed water)")}; " +
        $"{totals.BaseWater} base-game water mesh reference(s) kept (hidden at run time while the water layer is active); " +
        $"{_enableLinks.Unresolved} enable parent(s) not found (link ignored); " +
        $"{_fullLodLeftOut} Is Full LOD reference(s) left to the full LOD layer.";

    public string? LodWarning => _lodCoverage.Missing == 0 ? null :
        $"{_lodCoverage.Missing} LOD model(s) are not converted (first: {_lodCoverage.FirstMissing}). References that " +
        $"only have unconverted LOD models were compiled as clutter and fade out by {Hlod.ClutterFade.MaxEndMetres:0} m. " +
        "An HLOD built after those models are converted hides them while their cell is loaded, so they would be missing " +
        "between the fade and the ring: convert the LOD meshes, then recompile the cells with --force.";

    public CellTscnWriter NewWriter(bool full = true) => full
        ? new()
        {
            Coverage = _lodCoverage, FullCoverage = _fullCoverage, StandInMinRadiusMetres = StandInMinRadiusMetres,
            Foliage = _foliage, SkipPlacedWater = SkipPlacedWater, EnableParents = _enableLinks.Link,
        }
        : new() { NoClutterFade = true, SkipPlacedWater = SkipPlacedWater, EnableParents = _enableLinks.Link };

    public bool HiddenFromBakes(PlacedRef r, RemovedRefSet removed) =>
        removed.MatchedInBake(r.FormKey) || WorldRefRule.LeftOutOfBakes(r) || !CellCompiler.PlacedInitiallyEnabled(r, _enableLinks.Link);

    public int LeaveOutDedupe(bool persistent, int x, int y, List<PlacedRef> refs) =>
        Deduper?.LeaveOut(new Hlod.HlodOwner(persistent, x, y).ToString(), refs, record: false).Count ?? 0;

    public void LeaveOutDedupeBucket(Vector2I bucket, List<PlacedRef> persistent)
    {
        if (_dedupedBuckets.Add(bucket))
            Deduper?.LeaveOut(new Hlod.HlodOwner(true, bucket.X, bucket.Y).ToString(), persistent, record: false);
    }

    public void ExaminedDedupe(bool persistent, int x, int y) =>
        Deduper?.Examined(new Hlod.HlodOwner(persistent, x, y).ToString());

    public void RecordHandover(bool persistent, int x, int y, CellTscnWriter writer) =>
        _handedOver[new Hlod.HlodOwner(persistent, x, y).ToString()] = writer.StandInRefs.ToArray();

    public IReadOnlyDictionary<string, IReadOnlyCollection<string>> HandedOver => _handedOver;

    public void RecordExternalHandover(string owner, IReadOnlyCollection<string> standIns) =>
        _handedOver[owner] = standIns;

    public void RecordCompiledCell(Vector2I grid, string? plugins = null)
    {
        _compiledCells.Add(grid);
        if (plugins != null) _cellPlugins[grid] = plugins;
    }

    public string? CellPlugins(Vector2I grid)
    {
        if (_pluginStamps is not { } stamps || ParentHeights != null) return _pluginsFingerprint;
        try
        {
            if (PluginsOfCell(grid) is not { Length: > 0 }) return _pluginsFingerprint;
            var cells = CellPluginStamp.Around(grid.X, grid.Y, CellPluginStamp.NeighbourRadius, (x, y) => PluginsOfCell(new Vector2I(x, y)));
            return stamps.For(_topCell.Value is { } top ? cells.Concat(EnvPluginStamps.PersistentAround(_env, top, WorldGrid.BucketsAround(grid, CellPluginStamp.NeighbourRadius))) : cells);
        }
        catch (Radicle.Interop.RadicleException e)
        {
            if (System.Threading.Interlocked.Increment(ref _stampFailures) <= MaxStampFailureLogs)
                GD.PushWarning($"[Stamp] cell {grid}: its plugin contributors could not be read ({e.Message}); stamping it against the whole plugin set.");
            return _pluginsFingerprint;
        }
    }

    private int[]? PluginsOfCell(Vector2I grid) =>
        _cellsByGrid.TryGetValue(grid, out var key) ? EnvPluginStamps.Contributors(_env, key) : null;

    public void RecordCompiledBucket(Vector2I bucket) => _compiledBuckets.Add(bucket);

    public bool TryBuildCellTerrain(CellTscnWriter writer, WorldspaceService.ExteriorCell cell, TerrainService.LandData? land, int refCount, bool force,
        WorldspaceLightingBakes lighting, Action<string>? onProgress, out float[,]? heightsForPockets, out string? terrainError)
    {
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        heightsForPockets = null;
        terrainError = null;
        if (land != null)
        {
            TerrainService.TerrainResult? terrain = null;
            try
            {
                var terrainDirRes = $"{_wsDirRes}/terrain";
                var terrainDirAbs = Path.Combine(_wsDirAbs, "terrain");
                byte[]? mask = null;
                try { mask = Footprints.MaskFor(gx, gy); }
                catch (Exception ex) { ReportOrWarn(onProgress, $"  {WorldspaceCellRetry.CellStem(gx, gy)}: detail mask failed: {ex.Message}"); }
                terrain = TerrainService.BuildCell(land, cell.Grid, terrainDirRes, terrainDirAbs, _baker,
                    msg => onProgress?.Invoke(msg), CanonicalCellHeights(gx, gy, onProgress), ltex => _relief.Resolve(ltex, force), mask,
                    (dx, dy) => LayersAt(gx + dx, gy + dy), force);
            }
            catch (Exception ex)
            {
                terrainError = ex.Message;
                ReportOrWarn(onProgress, $"  {WorldspaceCellRetry.CellStem(gx, gy)}: terrain build failed: {ex.Message}");
            }
            if (terrain != null)
            {
                heightsForPockets = terrain.Heights;
                terrain.GroundOcclusionResPath = lighting.BakeGroundOcclusion(cell.Grid, GroundHeights(cell.Grid, terrain));
                CellTerrainEmitter.EmitTerrain(writer, terrain, _materials);
                return true;
            }
            return false;
        }
        if (refCount > 0 && ParentHeights != null) lighting.BakeParentLandOcclusion(cell.Grid, ParentHeights.Value);
        return false;
    }

    private Func<long, long, float> GroundHeights(Vector2I grid, TerrainService.TerrainResult terrain)
    {
        if (!_canonicalUnavailable && _heights.Value.HasCell(grid.X, grid.Y)) return WorldspaceLightingBakes.HeightsOf(_heights.Value, grid);
        const int q = TerrainLodConstants.PatchQuads;
        long i0 = (long)grid.X * q, j0 = (long)grid.Y * q;
        var own = terrain.Heights;
        return (i, j) => own[Math.Clamp(i - i0, 0, q), Math.Clamp(j - j0, 0, q)];
    }

    public void NoteMissing(CellTscnWriter writer, CellTscnWriter.Stats stats)
    {
        _missingModels.UnionWith(writer.MissingModels);
        _missingReferences += stats.Missing;
    }

    public void BakeCellNavmesh(WorldspaceService.ExteriorCell cell, bool force, Action<string>? onProgress, string? plugins)
    {
        var stem = WorldspaceCellRetry.CellStem(cell.Grid.X, cell.Grid.Y);
        var rel = $"cells/{stem}{NavmeshCache.Extension}";
        var abs = Path.Combine(_wsDirAbs, rel);
        if (!force && File.Exists(abs))
        {
            var readable = NavmeshCache.TryReadPlugins($"{_wsDirRes}/{rel}", out var recorded);
            if (NavmeshCache.SidecarCurrent(readable, recorded, plugins)) return;
            onProgress?.Invoke($"  {stem}: navmesh sidecar is stale (plugin set changed or unreadable), rebaking.");
        }
        var hadSidecar = File.Exists(abs);
        try
        {
            var baked = NavmeshCache.Bake(RecordSource.FromEnvironment(_env), cell.FormKey.ToString(), new Vector2(cell.Grid.X, cell.Grid.Y) * WorldGrid.CellSizeFo4,
                $"{_wsDirRes}/{rel}", abs, onProgress, plugins);
            if (!baked && hadSidecar && File.Exists(abs))
                ReportOrWarn(onProgress, $"  {stem}: navmesh rebake failed, keeping the previous sidecar.");
        }
        catch (Exception ex) { ReportOrWarn(onProgress, $"  {stem}: navmesh failed: {ex.Message}"); }
    }

    public string? CompileFullLod(FormKey worldspace, IEnumerable<WorldspaceService.ExteriorCell> cells, FormKey? topCell, bool force,
        RemovedRefSet removed, string pocketStamp, Action<string>? onProgress)
    {
        var outAbs = Path.Combine(_wsDirAbs, Hlod.FullLodLayer.SceneFile);
        if (!force && File.Exists(outAbs) && new FileInfo(outAbs).Length > 0
            && Current(FullLodStaleReason(pocketStamp, removed), Hlod.FullLodLayer.SceneFile, onProgress))
        {
            _fullLodCompiled = true;
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: skip (already on disk, pass --force to rebuild).");
            return Hlod.FullLodLayer.SceneFile;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cellList = cells as IList<WorldspaceService.ExteriorCell> ?? cells.ToList();
        var (flagged, inTopCell) = WorldspaceService.FullLodSources(worldspace);
        var sources = cellList.Where(c => flagged.Contains(c.FormKey)).OrderBy(c => c.Grid.X).ThenBy(c => c.Grid.Y).Select(c => c.FormKey).ToList();
        if (inTopCell && topCell is { } topKey) sources.Add(topKey);

        var writer = NewWriter(full: false);
        CellTscnWriter.Stats stats = default;
        int count = 0;
        var unnamedSky = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var gridOf = new Dictionary<FormKey, Vector2I>();
        foreach (var c in cellList) gridOf.TryAdd(c.FormKey, c.Grid);
        var topDuplicates = (inTopCell && topCell is { } top ? Deduper?.BucketDuplicates(_env, top, record: false) : null) ?? new HashSet<string>();
        foreach (var source in sources)
        {
            var sourceCell = CellService.ReadPlacedCell(source.ToString(), _env);
            var all = sourceCell.Error == null ? sourceCell.References.ToList() : new List<PlacedRef>();
            if (gridOf.TryGetValue(source, out var grid)) Deduper?.LeaveOut(new Hlod.HlodOwner(false, grid.X, grid.Y).ToString(), all, record: false);
            var layer = all.Where(r => IsFullLod(r) && !removed.Matched(r.FormKey) && !topDuplicates.Contains(r.FormKey)).ToList();
            count += layer.Count;
            foreach (var r in layer)
                if (WorldRefRule.UnnamedSky(r) is { } sky) unnamedSky[sky] = unnamedSky.GetValueOrDefault(sky) + 1;
            if (layer.Count > 0) stats.Accumulate(writer.EmitReferences(layer, _shared, _meshesDirRes));
        }
        NoteMissing(writer, stats);
        if (unnamedSky.Count > 0)
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: sky models drawn but never solid: " +
                               string.Join(", ", unnamedSky.Select(kv => $"{kv.Key} x{kv.Value}")) + ".");
        if (count == 0)
        {
            _fullLodCompiled = false;
            if (File.Exists(outAbs)) File.Delete(outAbs);
            onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: no Is Full LOD references in {sources.Count} flagged cell(s).");
            return null;
        }
        var fullStem = Path.Combine(_wsDirAbs, "fulllod");
        ProcessTemp.SweepDeadInOnce(_wsDirAbs, CompiledCellFormat.TempSceneSuffix, unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(fullStem, CompiledCellFormat.TempSceneSuffix);
        File.WriteAllText(tmp, writer.BuildScene("FullLod"));
        ProcessTemp.MoveWithRetry(tmp, outAbs);
        _fullLodCompiled = true;
        onProgress?.Invoke($"  {Hlod.FullLodLayer.SceneFile}: {count} Is Full LOD reference(s) from {sources.Count} cell(s), placed {stats.Placed}, " +
                           $"missing {stats.Missing}, sky cards left out {stats.SkyCards}, in {sw.Elapsed.TotalSeconds:F1} s.");
        return Hlod.FullLodLayer.SceneFile;
    }

    public static bool IsFullLod(PlacedRef r) => Hlod.FullLodLayer.Includes(r.Flags, r.BaseType, r.ModelPath);

    public void LeaveOutFullLod(List<PlacedRef> refs) => _fullLodLeftOut += refs.RemoveAll(IsFullLod);

    public void ReportMissingLod(Action<string>? onProgress)
    {
        if (!_foliageReported && _foliage.Warning != null)
            onProgress?.Invoke($"  WARNING: {_foliage.Warning}; cells compiled now keep the clutter fade on all foliage. Rebuild the HLOD first.");
        _foliageReported = true;
        if (_lodMissingReported || _lodCoverage.Missing == 0) return;
        _lodMissingReported = true;
        onProgress?.Invoke($"  WARNING: LOD model {_lodCoverage.FirstMissing} is not converted; references that only have " +
                           "unconverted LOD models fade like clutter (see the LOD summary at the end of the run).");
    }

    public static string LodCounts(CellTscnWriter.Stats s) =>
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

    private float[]? CanonicalCellHeights(int gx, int gy, Action<string>? onProgress)
    {
        if (_canonicalUnavailable) return null;
        WorldHeightfield world;
        try { world = _heights.Value; }
        catch (Exception ex)
        {
            _canonicalUnavailable = true;
            ReportOrWarn(onProgress, $"  shared LAND heights unavailable ({ex.Message}); cells keep their own edges.");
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

    public static JToken? MissingMeshesFor(CellManifestRow c, IReadOnlyDictionary<Vector2I, JObject> previousCells, bool sameCell) =>
        ManifestCellPolicy.MissingMeshes(c.MissingMeshes, c.Scene, previousCells.GetValueOrDefault(c.Grid), sameCell);

    public static void WriteManifest(string wsDirAbs, string manifestFile, string tempJsonSuffix, WorldspaceService.WorldspaceInfo info,
        IEnumerable<CellManifestRow> cells, IEnumerable<PersistentManifestRow> persistent, WorldspaceCellCompiler.StandInStampRun? standIns)
    {
        var outPath = Path.Combine(wsDirAbs, manifestFile);
        var (previousCells, previousBuckets, previous) = WorldspaceManifestStore.PreviousStamps(outPath);
        var cellsArr = new JArray();
        foreach (var c in cells)
        {
            previousCells.TryGetValue(c.Grid, out var old);
            var input = new ManifestCellWrite.CellInput(c.Grid.X, c.Grid.Y, c.FormKey, c.EditorId, c.Scene, c.HasLand, c.RefCount,
                c.MissingMeshes, c.PreservePrevious, c.SourceReadFailed);
            var stamp = standIns != null && standIns.Cells.Contains(c.Grid) ? standIns.ToCellStamp(c.Grid) : null;
            cellsArr.Add(ManifestCellWrite.Publish(old as JObject, input, old as JObject, stamp, c.InvalidateStamp));
        }

        var persArr = new JArray();
        foreach (var p in persistent)
        {
            var entry = new JObject
            {
                ["bucket"] = new JArray(p.Bucket.X, p.Bucket.Y),
                ["scene"] = p.Scene,
            };
            var stamp = standIns != null && standIns.Buckets.Contains(p.Bucket) ? standIns.ToStamp() : null;
            CellCompileStamp.Apply(entry, p.Scene.Length > 0, stamp, previousBuckets.GetValueOrDefault(p.Bucket));
            persArr.Add(entry);
        }

        WorldspaceManifestStore.WriteManifestDocument(
            new WorldspaceManifestStore.ManifestDocument(wsDirAbs, manifestFile, tempJsonSuffix, info, cellsArr, persArr, standIns, previous),
            WorldspaceDirName);
    }

    public static void UpdateIndex(string worldspacesRootAbs, string wsDirName, WorldspaceService.WorldspaceInfo info) =>
        WorldspaceIndexMaintenance.Update(worldspacesRootAbs, wsDirName, info.FormKey.ToString(), info.EditorId, info.Name);

    public static string WorldspaceDirName(WorldspaceService.WorldspaceInfo info) => WorldspaceDirName(info.EditorId, info.FormKey.ToString());

    public static string WorldspaceDirName(string? editorId, string formKey) =>
        CellListingAndPaths.SanitizeNodeName(string.IsNullOrWhiteSpace(editorId) ? formKey : editorId!);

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

    public string CompileStamp(string pocketStamp, RemovedRefSet removed) => CompileStamp(pocketStamp, removed, _pluginsFingerprint);

    public string CompileStamp(string pocketStamp, RemovedRefSet removed, string? plugins) =>
        CellCompileStamp.WithPlugins(_stampWithoutPlugins ??= CellCompileStamp.For(CellTscnWriter.CompilerVersion,
            Deduper == null ? null : DuplicatePlacements.RuleVersion, pocketStamp, StandInMinRadiusMetres, SkipPlacedWater,
            CellCompileStamp.RemovedRefs(removed.Keys)), plugins);

    public (Dictionary<Vector2I, JObject> Cells, Dictionary<Vector2I, JObject> Buckets, JObject? Manifest) OnDisk() => _onDisk.Value;

    public string? StaleReason(bool bucket, Vector2I key, string pocketStamp, RemovedRefSet removed, string? cellPlugins = null)
    {
        var (cells, buckets, _) = OnDisk();
        var plugins = bucket ? _pluginsFingerprint : cellPlugins;
        return CellCompileStamp.StaleReason((bucket ? buckets : cells).TryGetValue(key, out var entry) ? entry[CellCompileStamp.Field] : null,
            CompileStamp(pocketStamp, removed, plugins), plugins == null);
    }

    public string? FullLodStaleReason(string pocketStamp, RemovedRefSet removed) =>
        CellCompileStamp.StaleReason(OnDisk().Manifest?[CellCompileStamp.FullLodField], CompileStamp(pocketStamp, removed), _pluginsFingerprint == null);

    private static void ReportOrWarn(Action<string>? onProgress, string message)
    {
        if (onProgress is not null) onProgress(message);
        else GD.PushWarning(message);
    }

    public static bool Current(string? staleReason, string scene, Action<string>? onProgress)
    {
        if (staleReason == null) return true;
        onProgress?.Invoke($"  {scene}: on disk but stale ({staleReason}), rebuilding.");
        return false;
    }

    public static JObject FreshStandIn(int standInVersion, double minRadiusMetres, string? hlodSourceHash, string? terrainMaterials, string? compileStamp, string? pluginsFingerprint) =>
        CellCompileStamp.Fresh(standInVersion, minRadiusMetres, CellTscnWriter.CompilerVersion, hlodSourceHash, terrainMaterials, compileStamp, pluginsFingerprint);
}
