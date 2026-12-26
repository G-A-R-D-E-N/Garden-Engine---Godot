using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class TerrainCellArrays
{
    [JsonPropertyName("vertices")] public required float[][] Vertices { get; init; }
    [JsonPropertyName("normals")] public required float[][] Normals { get; init; }
    [JsonPropertyName("uvs")] public required float[][] Uvs { get; init; }
    [JsonPropertyName("colors")] public float[][]? Colors { get; init; }
    [JsonPropertyName("indices")] public required int[] Indices { get; init; }
    [JsonPropertyName("faces")] public required float[] Faces { get; init; }
    [JsonPropertyName("splat_a")] public required byte[][] SplatA { get; init; }
    [JsonPropertyName("splat_b")] public required byte[][] SplatB { get; init; }
}

public static class TerrainCellBake
{
    public const int Ring = TerrainLodConstants.PatchVerts + 2;
    public const int ColorBytes = TerrainLodConstants.PatchVerts * TerrainLodConstants.PatchVerts * 3;
    public const int SplatBytes = CellDetailFile.SplatSize * CellDetailFile.SplatSize * 4;

    public static TerrainCellArrays Run(IGardenBakerWorldClient client, float[] canonical, byte[]? colors, float[][][,] splat)
    {
        var request = new Dictionary<string, object>
        {
            ["op"] = "terrain_cell",
            ["scale"] = WorldScale.Fo4ToGodot,
            ["canonical"] = canonical,
            ["splat_weights"] = splat.Select(Flatten).ToArray(),
        };
        if (colors != null) request["colors"] = Convert.ToBase64String(colors);
        var response = client.BakeTerrainLod(JsonSerializer.Serialize(request));
        if (!response.Ok) throw new InvalidDataException($"terrain_cell bake failed: {response.Error}");
        var cell = JsonSerializer.Deserialize<TerrainCellArrays>(response.RawJson)
            ?? throw new InvalidDataException("terrain_cell bake returned nothing");
        bool quadrants = cell.Vertices.Length == 4 && cell.Normals.Length == 4 && cell.Uvs.Length == 4
            && (colors == null || cell.Colors is { Length: 4 })
            && cell.SplatA.Length == 4 && cell.SplatB.Length == 4
            && cell.SplatA.All(s => s.Length == SplatBytes) && cell.SplatB.All(s => s.Length == SplatBytes);
        if (!quadrants || cell.Indices.Length == 0 || cell.Faces.Length != TerrainLodConstants.PatchQuads * TerrainLodConstants.PatchQuads * 6 * 3)
            throw new InvalidDataException("terrain_cell bake returned wrong-sized arrays");
        return cell;
    }

    private static float[] Flatten(float[][,] layers)
    {
        const int grid = LandLayers.AlphaGrid * LandLayers.AlphaGrid;
        var flat = new float[layers.Length * grid];
        for (int s = 0; s < layers.Length; s++)
            Buffer.BlockCopy(layers[s], 0, flat, s * grid * sizeof(float), grid * sizeof(float));
        return flat;
    }
}
