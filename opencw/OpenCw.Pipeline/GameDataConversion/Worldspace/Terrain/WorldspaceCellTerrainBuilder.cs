using System.Globalization;
using System.Text;
using OpenCommonwealth.Services.Terrain;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record WorldspaceTerrainOptions
{
    public required Func<string, byte[]?> ReadAsset { get; init; }
    public Func<ReadOnlyMemory<byte>, byte[]?>? Compress { get; init; }
    public Func<byte[], string, (byte[]? Stex, string Error)> BakeTexture { get; init; } = BakedTextureFolder.BakeStex;
    public Func<FormKey, TerrainCellLand?>? ReadLand { get; init; }
}

public sealed record TerrainCellLand(IReadOnlyList<LandLayer>? Layers, byte[]? Colors)
{
    public static TerrainCellLand? Read(ITerrainRecordDoorway doorway, FormKey cell)
    {
        if (doorway.CellLandscape(cell) is not { } land) return null;
        return doorway.ReadLandLayers(land) is { } layers
            ? new(layers, doorway.ReadLandscape(land).Colors)
            : new(null, null);
    }
}

public sealed record WorldspaceTerrainContext
{
    public required IWorldspaceRecordDoorway Doorway { get; init; }
    public required WorldspaceTerrainOptions Options { get; init; }
    public required IReadOnlyList<WorldExteriorCell> Cells { get; init; }
    public required WorldHeightfield Heights { get; init; }
    public required string CacheRootAbs { get; init; }
    public required string DirName { get; init; }
    public bool Force { get; init; }
    public Action<string>? Log { get; init; }
}

public sealed record WorldspaceTerrainBuild(IReadOnlyList<WorldBakerBatchCellSpec> Specs, int Ground, int Failed, string Error);

public sealed class WorldspaceCellTerrainBuilder
{
    private const string ShaderPath = "res://shaders/fo4_terrain.gdshader";

    private readonly IGardenBakerWorldClient _client;
    private readonly WorldspaceTerrainContext _world;
    private readonly TerrainTextureStore _textures;
    private readonly Func<FormKey, TerrainCellLand?> _read;
    private readonly Dictionary<string, WorldExteriorCell> _byStem;
    private readonly Dictionary<(int, int), WorldExteriorCell> _byGrid;
    private readonly Dictionary<(int, int), TerrainCellLand?> _lands = new();
    private readonly string _terrainAbs;
    private readonly string _terrainRes;

    private WorldspaceCellTerrainBuilder(IGardenBakerWorldClient client, WorldspaceTerrainContext world)
    {
        _client = client;
        _world = world;
        _textures = new TerrainTextureStore(new LandscapeTextureCatalog(world.Doorway.ReadLandscapeTexture), world);
        _read = world.Options.ReadLand ?? (cell => TerrainCellLand.Read(world.Doorway, cell));
        _byStem = world.Cells.GroupBy(c => WorldspaceRecordSelector.CellStem(c.Grid)).ToDictionary(g => g.Key, g => g.Last());
        _byGrid = world.Cells.GroupBy(c => (c.Grid.X, c.Grid.Y)).ToDictionary(g => g.Key, g => g.Last());
        _terrainAbs = Path.Combine(WorldspacePackLayout.WorldspaceFolderPath(world.CacheRootAbs, world.DirName), "terrain");
        _terrainRes = $"{WorldspaceCellSpecBuilder.DefaultMeshesDirRes}/{WorldspacePackLayout.Folder}/{world.DirName}/terrain";
    }

    public static WorldspaceTerrainBuild Build(
        IGardenBakerWorldClient client,
        WorldspaceTerrainContext world,
        IReadOnlyList<WorldBakerBatchCellSpec> specs)
    {
        var builder = new WorldspaceCellTerrainBuilder(client, world);
        return builder.Run(specs);
    }

    private WorldspaceTerrainBuild Run(IReadOnlyList<WorldBakerBatchCellSpec> specs)
    {
        var log = _world.Log ?? Console.Error.WriteLine;
        var built = new WorldBakerBatchCellSpec[specs.Count];
        int ground = 0, failed = 0, heightless = 0;
        string first = "";
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            built[i] = spec;
            if (!_byStem.TryGetValue(spec.Stem, out var cell)) continue;
            string marker = WorldspaceCellRetry.FailureMarkerPath(
                WorldspacePackLayout.WorldspaceFolderPath(_world.CacheRootAbs, _world.DirName), cell.Grid.X, cell.Grid.Y);
            try
            {
                if (File.Exists(marker)) File.Delete(Path.ChangeExtension(marker, ".tscn"));
                var terrain = BuildCell(cell, ref heightless);
                built[i] = With(spec, terrain, marker, null);
                if (terrain != null) ground++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed++;
                string error = $"{spec.Stem}: ground could not be built: {ex.Message}";
                if (first.Length == 0) first = error;
                log("  " + error);
                built[i] = With(spec, null, marker, error);
            }
        }
        string skipped = heightless == 0 ? "" : $", {heightless} heightless LAND skipped";
        log($"  terrain: {ground} of {specs.Count} cells have ground{skipped}, {failed} failed, {_textures.Missing} landscape textures missing");
        return new WorldspaceTerrainBuild(built, ground, failed,
            failed == 0 ? "" : $"{failed} cells have no ground; first: {first}");
    }

    private TerrainCellLand? LandAt(int x, int y)
    {
        if (_lands.TryGetValue((x, y), out var known)) return known;
        var land = _byGrid.TryGetValue((x, y), out var cell) ? _read(cell.FormKey) : null;
        return _lands[(x, y)] = land;
    }

    private sealed record CellTerrain(WorldBakerExtResourceSpec[] Ext, string[] Materials, string Nodes);

    private CellTerrain? BuildCell(WorldExteriorCell cell, ref int heightless)
    {
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        if (_world.Heights.Unread.Contains((gx, gy))) throw new InvalidDataException("the LAND heights could not be read");
        if (LandAt(gx, gy) is not { } land) return null;
        if (!_world.Heights.HasCell(gx, gy) && land.Layers is null)
        {
            heightless++;
            return null;
        }
        if (!_world.Heights.HasCell(gx, gy) || land.Layers is not { } own) throw new InvalidDataException("the LAND record has no heights");

        var weights = LandLayers.CellWeights(own, (dx, dy) => LandAt(gx + dx, gy + dy)?.Layers);
        var quadrants = Enumerable.Range(0, 4).Select(q => LandLayers.Quadrant(weights, q)).ToArray();
        byte[]? colors = land.Colors is { Length: >= TerrainCellBake.ColorBytes } c ? c : null;
        var baked = TerrainCellBake.Run(_client, CanonicalHeights(_world.Heights, gx, gy), colors,
            quadrants.Select(q => q.Weights).ToArray());
        var layers = quadrants.Select(q => q.Slots.Select(_textures.Resolve).ToArray()).ToArray();
        Write(cell, baked, colors, layers);
        return Scene(cell, colors != null, layers);
    }

    public static float[] CanonicalHeights(WorldHeightfield world, int gx, int gy)
    {
        const int q = TerrainLodConstants.PatchQuads, r = TerrainCellBake.Ring;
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

    private void Write(WorldExteriorCell cell, TerrainCellArrays baked, byte[]? colors, string?[][] layers)
    {
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        var compress = _world.Options.Compress;
        var surfaces = Enumerable.Range(0, 4)
            .Select(q => new TerrainSurface(baked.Vertices[q], baked.Normals[q], baked.Uvs[q], colors == null ? null : baked.Colors![q], baked.Indices))
            .ToArray();
        TerrainResource.ArrayMesh(surfaces).Save(Path.Combine(_terrainAbs, $"land_{gx}_{gy}.res"), compress);
        TerrainResource.ConcavePolygon(baked.Faces).Save(Path.Combine(_terrainAbs, $"landcol_{gx}_{gy}.res"), compress);

        var detail = new CellDetailFile { VertexColours = colors?.AsSpan(0, TerrainCellBake.ColorBytes).ToArray() };
        for (int q = 0; q < 4; q++)
        {
            const int size = CellDetailFile.SplatSize;
            TerrainResource.ImageTexture(baked.SplatA[q], size, size).Save(Path.Combine(_terrainAbs, $"splat_{gx}_{gy}_q{q}a.res"), compress);
            TerrainResource.ImageTexture(baked.SplatB[q], size, size).Save(Path.Combine(_terrainAbs, $"splat_{gx}_{gy}_q{q}b.res"), compress);
            detail.Quadrants[q] = new CellDetailFile.Quadrant
            {
                Slots = layers[q].Select(path => new CellDetailFile.Slot { Texture = path ?? "" }).ToArray(),
                SplatA = baked.SplatA[q],
                SplatB = baked.SplatB[q],
            };
        }
        detail.Save(Path.Combine(_terrainAbs, CellDetailFile.FileName(gx, gy)));
    }

    private CellTerrain Scene(WorldExteriorCell cell, bool colored, string?[][] layers)
    {
        int gx = cell.Grid.X, gy = cell.Grid.Y;
        var ext = new List<WorldBakerExtResourceSpec>();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        string Ext(string type, string path)
        {
            if (ids.TryGetValue(path, out var existing)) return existing;
            string id = "terrain_" + (ext.Count + 1).ToString(CultureInfo.InvariantCulture);
            ext.Add(new WorldBakerExtResourceSpec { Type = type, Path = path, Id = id });
            return ids[path] = id;
        }

        string mesh = Ext("ArrayMesh", $"{_terrainRes}/land_{gx}_{gy}.res");
        string collision = Ext("ConcavePolygonShape3D", $"{_terrainRes}/landcol_{gx}_{gy}.res");
        string shader = Ext("Shader", ShaderPath);
        var materials = new string[4];
        var nodes = new StringBuilder("[node name=\"Terrain\" type=\"MeshInstance3D\" parent=\".\"]\n");
        nodes.Append($"mesh = ExtResource(\"{mesh}\")\n");
        for (int q = 0; q < 4; q++)
        {
            var material = new StringBuilder($"[sub_resource type=\"ShaderMaterial\" id=\"TerrainMat{q}\"]\n");
            material.Append($"shader = ExtResource(\"{shader}\")\n");
            material.Append($"shader_parameter/splat_a = ExtResource(\"{Ext("Texture2D", $"{_terrainRes}/splat_{gx}_{gy}_q{q}a.res")}\")\n");
            material.Append($"shader_parameter/splat_b = ExtResource(\"{Ext("Texture2D", $"{_terrainRes}/splat_{gx}_{gy}_q{q}b.res")}\")\n");
            for (int i = 0; i < layers[q].Length; i++)
                if (layers[q][i] is { } texture)
                    material.Append($"shader_parameter/layer{i} = ExtResource(\"{Ext("Texture2D", texture)}\")\nshader_parameter/has_layer{i} = true\n");
            material.Append($"shader_parameter/use_vertex_color = {(colored ? "true" : "false")}\n");
            material.Append("shader_parameter/uv_tile = 16.0\n");
            var slots = new string?[TerrainSurfaceClass.LayerSlots];
            layers[q].CopyTo(slots, 0);
            var angles = TerrainSurfaceClass.LayerAngles(slots).Select(a => a.ToString("0.###", CultureInfo.InvariantCulture));
            material.Append($"shader_parameter/layer_macro_angle = PackedFloat32Array({string.Join(", ", angles)})\n\n");
            materials[q] = material.ToString();
            nodes.Append($"surface_material_override/{q} = SubResource(\"TerrainMat{q}\")\n");
        }
        nodes.Append("\n[node name=\"TerrainCollision\" type=\"StaticBody3D\" parent=\".\"]\n\n");
        nodes.Append("[node name=\"Shape\" type=\"CollisionShape3D\" parent=\"TerrainCollision\"]\n");
        nodes.Append($"shape = ExtResource(\"{collision}\")\n\n");
        return new CellTerrain(ext.ToArray(), materials, nodes.ToString());
    }

    private static WorldBakerBatchCellSpec With(WorldBakerBatchCellSpec spec, CellTerrain? terrain, string marker, string? error) => new()
    {
        Stem = spec.Stem,
        RootName = spec.RootName,
        RootRawLines = spec.RootRawLines,
        ExtResources = terrain == null ? spec.ExtResources : [.. terrain.Ext, .. spec.ExtResources],
        SubResources = terrain == null ? spec.SubResources : [.. spec.SubResources, .. terrain.Materials],
        ExtraSections = terrain == null ? spec.ExtraSections : [.. spec.ExtraSections, terrain.Nodes],
        FailureMarkerPath = marker,
        FailureMarkerText = error,
    };
}
