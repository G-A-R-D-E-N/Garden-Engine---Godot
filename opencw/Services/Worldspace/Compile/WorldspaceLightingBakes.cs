using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth.Services;

internal sealed class WorldspaceLightingBakes
{
    private readonly string _wsDirRes;
    private readonly string _wsDirAbs;
    private readonly SharedAssets _shared;
    private readonly GroundOcclusionBaker _groundOcclusion;
    private readonly ExteriorPockets _pockets;
    private readonly Dictionary<Vector2I, byte[]> _groundAoBakes = new();
    private readonly Func<Vector2I, int, List<List<PlacedRef>>> _sources;
    private const int GroundSourceRadius = 2;

    public bool PocketProbes { get; set; } = true;
    public AirPocketFinder? PocketSettings { get; set; }
    public string? PocketSlices { get => _pockets.SliceDir; set => _pockets.SliceDir = value; }

    public string GroundOcclusionReport =>
        $"Ground occlusion: {_groundOcclusion.Cells} cell(s) baked in {_groundOcclusion.Ticks / (double)System.Diagnostics.Stopwatch.Frequency:0.0} s; " +
        $"{CardCoverage.Unmeasured} card mesh surface(s) without a readable cutout kept the fixed card opacity.";

    public string PocketReport => _pockets.Report;

    public WorldspaceLightingBakes(string meshesDirRes, string wsDirRes, string wsDirAbs, SharedAssets shared,
        Func<PlacedRef, bool> hiddenPlaced, Func<Vector2I, int, List<List<PlacedRef>>> sources)
    {
        _wsDirRes = wsDirRes;
        _wsDirAbs = wsDirAbs;
        _shared = shared;
        _sources = sources;
        var triangles = new ReferenceTriangles(meshesDirRes) { HiddenPlaced = hiddenPlaced };
        _groundOcclusion = new GroundOcclusionBaker(triangles);
        _pockets = new ExteriorPockets(triangles);
    }

    public string? RefreshGroundOcclusionPages() =>
        _groundAoBakes.Count == 0 ? null : GroundOcclusionPages.Refresh(_wsDirRes, _wsDirAbs, _groundAoBakes);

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
            var specs = _pockets.Plan(_sources(grid, 1), heightsForPockets, (float)WorldGrid.CellSizeGodot, ox, oy, PocketSettings);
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

    public string BakeGroundOcclusion(Vector2I grid, Func<long, long, float> heights)
    {
        float quad = (float)(TerrainLodConstants.SampleSpacingFo4 * WorldScale.Fo4ToGodot);
        var texels = _groundOcclusion.Bake(heights, grid.X, grid.Y, quad, _sources(grid, GroundSourceRadius));
        _groundAoBakes[grid] = texels;
        using var image = Image.CreateFromData(GroundOcclusion.Resolution, GroundOcclusion.Resolution, false, Image.Format.L8, texels);
        using var tex = ImageTexture.CreateFromImage(image);
        var rel = $"terrain/groundao_{grid.X}_{grid.Y}.res";
        Directory.CreateDirectory(Path.Combine(_wsDirAbs, "terrain"));
        TerrainService.SaveAtomic(tex, $"{_wsDirRes}/{rel}", Path.Combine(_wsDirAbs, rel));
        GroundOcclusionPages.WriteStamp(_wsDirAbs, grid.X, grid.Y);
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
        return CellCompileStamp.Pockets(PocketProbes, s?.CellSize ?? AirPocketFinder.DefaultCellSize,
            s?.OpeningSize ?? AirPocketFinder.DefaultOpeningSize, s?.VerticalOpeningSize ?? AirPocketFinder.DefaultVerticalOpeningSize,
            s?.MinClosure ?? AirPocketFinder.DefaultMinClosure, s?.BlendOverride);
    }
}
