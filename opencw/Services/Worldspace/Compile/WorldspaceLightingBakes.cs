using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth.Services;

internal sealed class WorldspaceLightingBakes
{
    private readonly string _wsDirRes;
    private readonly string _wsDirAbs;
    private readonly SharedAssets _shared;
    private readonly ReferenceTriangles _triangles;
    private readonly GroundOcclusionBaker _groundOcclusion;
    private readonly ExteriorPockets _pockets;
    private readonly Dictionary<Vector2I, byte[]> _groundAoBakes = new();
    private readonly HashSet<Vector2I> _writtenGroundAo = new();
    private bool _groundAoPending;
    private bool _recoverGroundAo;
    private string GroundAoPendingPath => Path.Combine(_wsDirAbs, ".groundao_pages_pending");
    public bool IsShard { get; set; }
    private readonly Func<Vector2I, int, List<List<PlacedRef>>> _sources;
    private const int GroundSourceRadius = 2;

    public bool PocketProbes { get; set; } = true;
    public AirPocketFinder? PocketSettings { get; set; }
    public string? PocketSlices { get => _pockets.SliceDir; set => _pockets.SliceDir = value; }

    public string GroundOcclusionReport =>
        $"Ground occlusion: {_groundOcclusion.Cells} cell(s) baked in {_groundOcclusion.Ticks / (double)System.Diagnostics.Stopwatch.Frequency:0.0} s; " +
        $"{CardCoverage.Unmeasured} card mesh surface(s) without a readable cutout kept the fixed card opacity. " +
        $"Reference meshes: {_triangles.RadicleMeshLoads} from Radicle NIF, {_triangles.SceneMeshLoads} from scenes.";

    public string PocketReport => _pockets.Report;

    public ReferenceTriangles Triangles => _triangles;

    public WorldspaceLightingBakes(string meshesDirRes, string wsDirRes, string wsDirAbs, SharedAssets shared,
        Func<PlacedRef, bool> hiddenPlaced, Func<Vector2I, int, List<List<PlacedRef>>> sources)
    {
        _wsDirRes = wsDirRes;
        _wsDirAbs = wsDirAbs;
        _recoverGroundAo = File.Exists(GroundAoPendingPath);
        _shared = shared;
        _sources = sources;
        _triangles = new ReferenceTriangles(meshesDirRes) { HiddenPlaced = hiddenPlaced, PreferRadicleNif = true };
        _groundOcclusion = new GroundOcclusionBaker(_triangles);
        _pockets = new ExteriorPockets(_triangles);
    }

    public bool GroundAoBaked(Vector2I grid) => IsShard ? _writtenGroundAo.Contains(grid) : _groundAoBakes.ContainsKey(grid);

    public string? RefreshGroundOcclusionPages(IReadOnlyDictionary<Vector2I, CellCompileResult>? shardResults, bool shardResultsComplete = true)
    {
        int failed = 0;
        if (shardResults != null && File.Exists(Path.Combine(_wsDirAbs, TerrainLodConstants.DirName, TerrainLodStore.IndexFile)))
            using (PhaseTimer.Start("shard bake import"))
                failed = ImportShardBakes(shardResults);
        if (_groundAoBakes.Count == 0 && !File.Exists(GroundAoPendingPath))
        {
            if (failed > 0) throw new InvalidDataException($"{failed} worker ground AO texture(s) could not be read.");
            return null;
        }
        var fresh = _recoverGroundAo || _groundAoBakes.Count == 0 ? null : _groundAoBakes;
        _recoverGroundAo = true;
        var lodDir = Path.Combine(_wsDirAbs, TerrainLodConstants.DirName);
        if (TerrainLodStore.TryReadIndex(lodDir, out _) != null && (fresh == null || !CanReadStoredGroundAo(lodDir)))
        {
            using (PhaseTimer.Start("ground AO readable check"))
                EnsureDiskGroundAoReadable();
            fresh = null;
        }
        string? report;
        using (PhaseTimer.Start("ground AO pages"))
            report = GroundOcclusionPages.Refresh(_wsDirRes, _wsDirAbs, fresh);
        if (failed > 0) throw new InvalidDataException($"{failed} worker ground AO texture(s) could not be read.");
        if (report != null && shardResultsComplete)
        {
            File.Delete(GroundAoPendingPath);
            _groundAoPending = false;
            _recoverGroundAo = false;
        }
        return report;
    }

    private static bool CanReadStoredGroundAo(string lodDir)
    {
        try { TerrainGroundAo.ReadAll(lodDir, out _); return true; }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException) { return false; }
    }

    private void EnsureDiskGroundAoReadable()
    {
        var terrain = Path.Combine(_wsDirAbs, "terrain");
        if (!Directory.Exists(terrain)) return;
        foreach (var path in Directory.EnumerateFiles(terrain, "groundao_*.res"))
        {
            var parts = Path.GetFileNameWithoutExtension(path).Split('_');
            if (parts.Length != 3 || !int.TryParse(parts[1], out _) || !int.TryParse(parts[2], out _)) continue;
            if (GroundOcclusionPages.Texels($"{_wsDirRes}/terrain/{Path.GetFileName(path)}", out bool oldSize) == null && !oldSize)
                throw new InvalidDataException($"Unreadable ground AO texture: {path}");
        }
    }

    private int ImportShardBakes(IReadOnlyDictionary<Vector2I, CellCompileResult> results)
    {
        int failed = 0;
        foreach (var (grid, result) in results)
        {
            if (!result.GroundAoBaked) continue;
            var path = $"{_wsDirRes}/{GroundAoPath(grid)}";
            try
            {
                _groundAoBakes[grid] = GroundOcclusionPages.Texels(path, out _)
                    ?? throw new InvalidDataException($"Unreadable ground AO from worker: {path}");
            }
            catch (Exception ex) when (ex is not CellCompileAbortedException)
            {
                failed++;
                try { WorldspaceCellCompiler.WriteFailureMarker(_wsDirAbs, grid.X, grid.Y, ex.Message); }
                catch (Exception marker) when (marker is IOException or UnauthorizedAccessException)
                {
                    result.RetryMarkerFailed = true;
                    GardenLog.Error($"Could not mark {path} for retry: {marker.Message}");
                }
            }
        }
        return failed;
    }

    private static string GroundAoPath(Vector2I grid) => $"terrain/groundao_{grid.X}_{grid.Y}.res";

    public IReadOnlyList<FixtureShellRow> ShellsFor(string sceneRel) =>
        _shared.FixtureShells.For($"worldspaces/{Path.GetFileName(Path.TrimEndingDirectorySeparator(_wsDirAbs))}/{sceneRel}");

    public static void ReportShells(CellTscnWriter writer, string scene, Action<string>? onProgress)
    {
        if (writer.Shells.Count > 0) onProgress?.Invoke($"  {scene}: {writer.Fixture}.");
    }

    public int EmitPocketProbesAndCloseLights(CellTscnWriter writer, Vector2I grid, float[,]? heightsForPockets, float ox, float oy,
        int refCount, int lightCount, Action<string>? onProgress)
    {
        int pockets = 0;
        if (PocketProbes && refCount > 0)
        {
            var neighbours = _sources(grid, 1);
            float cellSize = (float)WorldGrid.CellSizeGodot;
            var specs = _pockets.PlanNative(neighbours, heightsForPockets, cellSize, ox, oy, PocketSettings)
                ?? _pockets.Plan(neighbours, heightsForPockets, cellSize, ox, oy, PocketSettings);
            pockets = RoomProbePlanner.AppendSpecs(writer.NodeLines, specs, RoomProbePlanner.PocketGroupName, "PocketProbe");
            foreach (var line in _pockets.RoofReport) onProgress?.Invoke($"    {line}");
            _pockets.RoofReport.Clear();
            foreach (var p in _pockets.Last)
                onProgress?.Invoke(FormattableString.Invariant($"    pocket ({p.Center.X:F1}, {p.Center.Y:F1}, {p.Center.Z:F1}) size ({p.Size.X:F1}, {p.Size.Y:F1}, {p.Size.Z:F1}) yaw {p.YawDeg:F0} air {p.AirVolumeM3:F0} m3 closure {p.Closure:F2} walls {p.WallFaces} blend {p.BlendDistance:F2} open {p.Open}"));
        }
        CellLightWriter.CloseCell(writer.NodeLines, writer.EnsureExt, lightCount);
        return pockets;
    }

    public static void CloseLights(CellTscnWriter writer, int lightCount) =>
        CellLightWriter.CloseCell(writer.NodeLines, writer.EnsureExt, lightCount);

    public long GroundAoTicks { get; private set; }

    public string BakeGroundOcclusion(Vector2I grid, Func<long, long, float> heights)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { return BakeGroundOcclusionCore(grid, heights); }
        finally { GroundAoTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started; }
    }

    private string BakeGroundOcclusionCore(Vector2I grid, Func<long, long, float> heights)
    {
        float quad = (float)(TerrainLodConstants.SampleSpacingFo4 * WorldScale.Fo4ToGodot);
        var texels = _groundOcclusion.Bake(heights, grid.X, grid.Y, quad, _sources(grid, GroundSourceRadius));
        using var image = Image.CreateFromData(GroundOcclusion.Resolution, GroundOcclusion.Resolution, false, Image.Format.L8, texels);
        using var tex = ImageTexture.CreateFromImage(image);
        var rel = GroundAoPath(grid);
        Directory.CreateDirectory(Path.Combine(_wsDirAbs, "terrain"));
        if (!_groundAoPending)
        {
            using var pending = File.Open(GroundAoPendingPath, FileMode.OpenOrCreate, System.IO.FileAccess.Write, FileShare.ReadWrite);
            _groundAoPending = true;
        }
        TerrainService.SaveAtomic(tex, $"{_wsDirRes}/{rel}", Path.Combine(_wsDirAbs, rel));
        GroundOcclusionPages.WriteStamp(_wsDirAbs, grid.X, grid.Y);
        if (IsShard) _writtenGroundAo.Add(grid);
        else _groundAoBakes[grid] = texels;
        return $"{_wsDirRes}/{rel}";
    }

    public void BakeParentLandOcclusion(Vector2I grid, WorldHeightfield world)
    {
        if (world.HasCell(grid.X, grid.Y)) BakeGroundOcclusion(grid, HeightsOf(world, grid));
    }

    public static Func<long, long, float> HeightsOf(WorldHeightfield world, Vector2I grid)
    {
        const int q = TerrainLodConstants.PatchQuads;
        long i0 = (long)grid.X * q, j0 = (long)grid.Y * q;
        float s = WorldScale.Fo4ToGodot;
        return (i, j) => (world.TrySample(i, j, out float h) ? h : world.Sample(Math.Clamp(i, i0, i0 + q), Math.Clamp(j, j0, j0 + q))) * s;
    }

    public string PocketStamp()
    {
        var s = PocketSettings;
        string pockets = CellCompileStamp.Pockets(PocketProbes, s?.CellSize ?? AirPocketFinder.DefaultCellSize,
            s?.OpeningSize ?? AirPocketFinder.DefaultOpeningSize, s?.VerticalOpeningSize ?? AirPocketFinder.DefaultVerticalOpeningSize,
            s?.MinClosure ?? AirPocketFinder.DefaultMinClosure, s?.BlendOverride);
        return $"{pockets}, {GroundOcclusionPages.CurrentStamp}";
    }
}
