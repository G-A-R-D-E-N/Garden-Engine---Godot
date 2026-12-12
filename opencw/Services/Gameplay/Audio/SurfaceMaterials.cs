using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Terrain;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

public static class SurfaceMaterials
{
    private const double GroundToleranceFo4 = 48.0;
    private const string WaterMaterialEditorId = "Water";

    private sealed record CellSurface(float[] Heights, FormKey?[] Materials);

    private static readonly SessionRecordCache<(FormKey World, int X, int Y), CellSurface> Cells = new("surface cell");
    private static readonly SessionRecordCache<FormKey, Dictionary<(int X, int Y), FormKey>> Grids = new("surface grid");
    private static readonly SessionRecordCache<string, FormKey?> Named = new("surface material", StringComparer.Ordinal);

    public static FormKey? At(Vector3 world, FormKey? worldspace, bool inWater)
    {
        if (!GameLoader.HasLoadOrder) return null;
        if (inWater && WaterMaterial() is { } water) return water;
        if (worldspace is not { } ws) return null;
        double fo4X = world.X / WorldScale.Fo4ToGodot, fo4Y = -world.Z / WorldScale.Fo4ToGodot, fo4Z = world.Y / WorldScale.Fo4ToGodot;
        var spot = SurfaceGrid.Locate(fo4X, fo4Y);
        if (Grids.Get(ws, records => GridOf(records, ws)) is not { } grid || !grid.TryGetValue((spot.GridX, spot.GridY), out var cellKey)) return null;
        if (Cells.Get((ws, spot.GridX, spot.GridY), records => ReadCell(records, cellKey)) is not { } cell) return null;
        return SurfaceGrid.OnGround(fo4Z, SurfaceGrid.HeightAt(cell.Heights, spot), GroundToleranceFo4) ? cell.Materials[SurfaceGrid.Nearest(spot)] : null;
    }

    public static void Warm(FormKey worldspace) => Grids.Get(worldspace, records => GridOf(records, worldspace));

    public static string? AtKey(Vector3 world, string? worldspace, bool inWater) =>
        At(world, KeyOf(worldspace), inWater)?.ToString();

    public static void WarmKey(string? worldspace)
    {
        if (KeyOf(worldspace) is { } key) Warm(key);
    }

    private static FormKey? KeyOf(string? key) =>
        key is not null && GameLoader.TryParseKey(key, out var parsed) ? parsed : null;

    private static FormKey? WaterMaterial() => Named.Get(WaterMaterialEditorId, records =>
        records.FindEditorId(WaterMaterialEditorId, "MATT") is { } matt ? records.Environment.Info(matt).FormKey : (FormKey?)null);

    private static Dictionary<(int X, int Y), FormKey> GridOf(RecordSource records, FormKey world) =>
        WorldspaceService.ExteriorGrid(records.Environment, world, WorldspaceService.TopCellKey(records.Environment, world));

    private static CellSurface? ReadCell(RecordSource records, FormKey cell)
    {
        var env = records.Environment;
        if (env.CellLandscape(cell) is not { } land) return null;
        var data = TerrainService.ReadLand(env, land, true);
        if (data.Elevation is not { } heights || heights.Length != SurfaceGrid.Vertices * SurfaceGrid.Vertices) return null;
        var weights = LandLayers.CellWeights(TerrainService.DecodeLayers(data));
        var byTexture = new Dictionary<string, FormKey?>(StringComparer.Ordinal);
        var materials = new FormKey?[heights.Length];
        for (int row = 0; row < SurfaceGrid.Vertices; row++)
            for (int col = 0; col < SurfaceGrid.Vertices; col++)
            {
                string? best = null;
                float top = 0f;
                foreach (var (texture, alpha) in weights)
                    if (alpha[row, col] > top) { top = alpha[row, col]; best = texture; }
                if (best is null) continue;
                if (!byTexture.TryGetValue(best, out var matt)) byTexture[best] = matt = MaterialOf(records, best);
                materials[row * SurfaceGrid.Vertices + col] = matt;
            }
        return new CellSurface(heights, materials);
    }

    private static FormKey? MaterialOf(RecordSource records, string textureKey) =>
        GameLoader.TryParseKey(textureKey, out var ltexKey) && records.Winner(ltexKey) is { } ltex
            ? records.LinkKey(ltex, "LTEX\\MaterialType")
            : null;
}
