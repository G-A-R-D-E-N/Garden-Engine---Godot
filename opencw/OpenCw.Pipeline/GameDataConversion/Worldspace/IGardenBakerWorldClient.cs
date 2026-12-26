using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class WorldBakerExports
{
    public const string TerrainLodBake = "garden_baker_terrain_lod_bake_v1";
    public const string WorldspaceBake = "garden_baker_worldspace_bake_v1";
    public const string WorldspaceBatch = "garden_baker_worldspace_batch_v1";
    public const string HlodBake = "garden_baker_hlod_bake_v1";
    public const string ImpostorBake = "garden_baker_impostor_bake_v1";
    public const string ProxyBake = "garden_baker_proxy_bake_v1";
    public const string DetailMaskBake = "garden_baker_detail_mask_bake_v1";
    public const string CubemapSunBake = "garden_baker_cubemap_sun_bake_v1";
    public const string SceneryGeometry = "garden_baker_scenery_geometry_v1";
    public const string WaterFftCpu = "garden_baker_water_fft_cpu_v1";

    public static readonly string[] AllWorldBuilderExports =
    [
        TerrainLodBake,
        WorldspaceBake,
        WorldspaceBatch,
        HlodBake,
        ImpostorBake,
        ProxyBake,
        DetailMaskBake,
        CubemapSunBake,
        SceneryGeometry,
        WaterFftCpu,
    ];

    public const string OpTerrainLod = "terrain_lod";
    public const string OpHlodLayers = "layers";
    public const string OpHlodLayersBatch = "layers_batch";
    public const string OpHlodMegaChunks = "mega_chunks";
    public const string OpHlodMips = "mips";
    public const string OpHlodAoSelf = "ao_self";
    public const string OpHlodAtlasRebake = "atlas_rebake";
    public const string OpHlodSelectNodes = "select_nodes";
    public const string OpFftNormalToHeight = "normal_to_height";
    public const string OpFftHexFft2 = "hex_fft2";
    public const string OpFftWaterWaveGpuOnly = "water_wave";
    public const string OpMediaCubemapLayer = "cubemap_layer";
    public const string OpMediaCubemapAtlasLayer = "cubemap_atlas_layer";
    public const string OpMediaSunCookie = "sun_cookie";
    public const string OpSceneryDecimate = "decimate";
    public const string OpScenerySurfaceError = "surface_error";
    public const string OpSceneryLostError = "lost_error";
    public const string OpSceneryRooflineError = "roofline_error";
    public const string OpSceneryRasterMask = "raster_mask";
}

public sealed record WorldBakerJsonResponse
{
    public bool Ok { get; init; }
    public string RawJson { get; init; } = "";
    public string Error { get; init; } = "";

    public static WorldBakerJsonResponse Success(string rawJson = "{}") => new()
    {
        Ok = true,
        RawJson = rawJson,
    };

    public static WorldBakerJsonResponse Failure(string error, string rawJson = "") => new()
    {
        Ok = false,
        Error = error,
        RawJson = rawJson,
    };
}

public sealed class WorldBakerExtResourceSpec
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "";

    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";
}

public sealed class RawBlockArrayConverter : JsonConverter<string[]>
{
    private sealed record Block([property: JsonPropertyName("raw_block")] string RawBlock);

    public override string[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        (JsonSerializer.Deserialize<Block[]>(ref reader, options) ?? []).Select(block => block.RawBlock).ToArray();

    public override void Write(Utf8JsonWriter writer, string[] value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value.Select(text => new Block(text)), options);
}

public sealed class WorldBakerBatchCellSpec
{
    [JsonPropertyName("stem")]
    public string Stem { get; init; } = "";

    [JsonPropertyName("root_name")]
    public string RootName { get; init; } = "Cell";

    [JsonPropertyName("root_raw_lines")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RootRawLines { get; init; }

    [JsonPropertyName("ext_resources")]
    public WorldBakerExtResourceSpec[] ExtResources { get; init; } = [];

    [JsonPropertyName("sub_resources")]
    [JsonConverter(typeof(RawBlockArrayConverter))]
    public string[] SubResources { get; init; } = [];

    [JsonPropertyName("extra_sections")]
    public string[] ExtraSections { get; init; } = [];

    [JsonPropertyName("failure_marker_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureMarkerPath { get; init; }

    [JsonPropertyName("failure_marker_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureMarkerText { get; init; }
}

public sealed class WorldBakerBatchRequest
{
    [JsonPropertyName("out_dir")]
    public string OutDir { get; init; } = "";

    [JsonPropertyName("overwrite")]
    public bool Overwrite { get; init; } = true;

    [JsonPropertyName("threads")]
    public int Threads { get; init; }

    [JsonPropertyName("cells")]
    public WorldBakerBatchCellSpec[] Cells { get; init; } = [];
}

public sealed record WorldBakerBatchError(string Stem, string Error);

public sealed record WorldBakerBatchResponse
{
    public bool Ok { get; init; }
    public int Compiled { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
    public int ThreadsUsed { get; init; }
    public long ElapsedMs { get; init; }
    public string[] CompiledStems { get; init; } = [];
    public WorldBakerBatchError[] Errors { get; init; } = [];
    public string Error { get; init; } = "";
}

public sealed record WaterFftCpuResponse
{
    public bool Ok { get; init; }
    public string Op { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public double Scale { get; init; }
    public double ReferenceOffset { get; init; }
    public double SlopeResidual { get; init; }
    public int OutputFormat { get; init; }
    public string BytesBase64 { get; init; } = "";
    public double[] Re { get; init; } = [];
    public double[] Im { get; init; } = [];
    public string Error { get; init; } = "";
}

public sealed record SceneryGeometryResponse
{
    public bool Ok { get; init; }
    public string Op { get; init; } = "";
    public int Version { get; init; }
    public double? ErrorValue { get; init; }
    public bool IsInfinite { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    public string MaskBase64 { get; init; } = "";
    public string RawJson { get; init; } = "";
    public string Error { get; init; } = "";
}

public interface IGardenBakerWorldClient
{
    WorldBakerJsonResponse BakeTerrainLod(string requestJson);
    WorldBakerJsonResponse BakeWorldspace(string requestJson);
    WorldBakerBatchResponse WriteWorldspaceBatch(WorldBakerBatchRequest request);
    WorldBakerJsonResponse BakeHlod(string requestJson);
    WorldBakerJsonResponse BakeImpostor(string requestJson);
    WorldBakerJsonResponse BakeProxy(string requestJson);
    WorldBakerJsonResponse BakeDetailMask(string requestJson);
    WorldBakerJsonResponse BakeCubemapSun(string requestJson);
    SceneryGeometryResponse RunSceneryGeometry(string requestJson);
    WaterFftCpuResponse RunWaterFftCpu(string requestJson);
}
