using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerHexLatticeSpec
{
    [JsonPropertyName("normal_dds_bytes_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NormalDdsBytesBase64 { get; init; }
    [JsonPropertyName("albedo_dds_bytes_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AlbedoDdsBytesBase64 { get; init; }
    [JsonPropertyName("normal_rgba8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NormalRgba8Base64 { get; init; }
    [JsonPropertyName("normal_width")] public int NormalWidth { get; init; }
    [JsonPropertyName("normal_height")] public int NormalHeight { get; init; }
    [JsonPropertyName("albedo_rgba8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AlbedoRgba8Base64 { get; init; }
    [JsonPropertyName("albedo_width")] public int AlbedoWidth { get; init; }
    [JsonPropertyName("albedo_height")] public int AlbedoHeight { get; init; }
    [JsonPropertyName("max_side")] public int MaxSide { get; init; } = 256;
    [JsonPropertyName("min_lattice_correlation")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? MinLatticeCorrelation { get; init; }
    [JsonPropertyName("max_stochastic_correlation")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? MaxStochasticCorrelation { get; init; }
    [JsonPropertyName("far_radius_tiles")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? FarRadiusTiles { get; init; }
    [JsonPropertyName("max_offsets")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MaxOffsets { get; init; }
    [JsonPropertyName("slab_grids")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? SlabGrids { get; init; }
}

public sealed class GardenBakerHexLatticeBatchRequest
{
    [JsonPropertyName("specs")] public required IReadOnlyList<GardenBakerHexLatticeSpec> Specs { get; init; }
}

public sealed class GardenBakerHexLatticeResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("a")] public int A { get; init; }
    [JsonPropertyName("b")] public int B { get; init; }
    [JsonPropertyName("d")] public int D { get; init; }
    [JsonPropertyName("min_correlation")] public double MinCorrelation { get; init; }
    [JsonPropertyName("far_correlation")] public double FarCorrelation { get; init; }
    [JsonPropertyName("flat")] public bool Flat { get; init; }
    [JsonPropertyName("height_exact")] public bool HeightExact { get; init; }
    [JsonPropertyName("grid_kind")] public int GridKind { get; init; }
    [JsonPropertyName("grid_bond")] public int GridBond { get; init; }
    [JsonPropertyName("grid_u")] public int GridU { get; init; }
    [JsonPropertyName("grid_v")] public int GridV { get; init; }
    [JsonPropertyName("grid_score")] public double GridScore { get; init; }
}

public sealed class GardenBakerSceneNodeDto
{
    [JsonPropertyName("type")] public required string Type { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("parent")] public int Parent { get; init; } = -1;
    [JsonPropertyName("transform")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double[]? Transform { get; init; }
    [JsonPropertyName("visible")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Visible { get; init; }
    [JsonPropertyName("mesh")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Mesh { get; init; }
    [JsonPropertyName("cast_shadow")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CastShadow { get; init; }
    [JsonPropertyName("layers")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? Layers { get; init; }
    [JsonPropertyName("groups")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Groups { get; init; }
}

public sealed class GardenBakerSceneSpec
{
    [JsonPropertyName("virtual_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? VirtualPath { get; init; }
    [JsonPropertyName("uid")] public long Uid { get; init; } = -1;
    [JsonPropertyName("compress_resource")] public bool CompressResource { get; init; }
    [JsonPropertyName("materials")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<Dictionary<string, object?>>? Materials { get; init; }
    [JsonPropertyName("meshes")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<Dictionary<string, object?>>? Meshes { get; init; }
    [JsonPropertyName("shapes")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<Dictionary<string, object?>>? Shapes { get; init; }
    [JsonPropertyName("nodes")] public required IReadOnlyList<GardenBakerSceneNodeDto> Nodes { get; init; }
}

public sealed class GardenBakerSceneBatchRequest
{
    [JsonPropertyName("specs")] public required IReadOnlyList<GardenBakerSceneSpec> Specs { get; init; }
    [JsonPropertyName("output_gpak_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutputGpakPath { get; init; }
    [JsonPropertyName("max_chunk_bytes")] public long MaxChunkBytes { get; init; }
    [JsonPropertyName("mount_prefix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MountPrefix { get; init; }
    [JsonPropertyName("is_delta")] public bool IsDelta { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
}

public sealed class GardenBakerSceneItemResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("fallback")] public bool Fallback { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("virtual_path")] public string VirtualPath { get; init; } = "";
    [JsonPropertyName("bytes_written")] public long BytesWritten { get; init; }
    [JsonPropertyName("scn_bytes_base64")] public string ScnBytesBase64 { get; init; } = "";
}

public sealed class GardenBakerVertexOcclusionShapeDto
{
    [JsonPropertyName("positions")] public required float[] Positions { get; init; }
    [JsonPropertyName("normals")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? Normals { get; init; }
    [JsonPropertyName("indices")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int[]? Indices { get; init; }
    [JsonPropertyName("is_occluder")] public bool IsOccluder { get; init; } = true;
    [JsonPropertyName("flags")] public int Flags { get; init; }
    [JsonPropertyName("triangle_flags")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TriangleFlagsBase64 { get; init; }
    [JsonPropertyName("triangle_opacity")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TriangleOpacityBase64 { get; init; }
}

public sealed class GardenBakerVertexOcclusionSpec
{
    [JsonPropertyName("positions")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? Positions { get; init; }
    [JsonPropertyName("normals")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? Normals { get; init; }
    [JsonPropertyName("indices")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int[]? Indices { get; init; }
    [JsonPropertyName("shapes")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<GardenBakerVertexOcclusionShapeDto>? Shapes { get; init; }
    [JsonPropertyName("bbox_min")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? BboxMin { get; init; }
    [JsonPropertyName("bbox_max")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? BboxMax { get; init; }
    [JsonPropertyName("occluder_corners")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? OccluderCorners { get; init; }
    [JsonPropertyName("occluder_flags")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OccluderFlagsBase64 { get; init; }
    [JsonPropertyName("occluder_opacity")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OccluderOpacityBase64 { get; init; }
    [JsonPropertyName("output_rgba8")] public bool OutputRgba8 { get; init; }
    [JsonPropertyName("parallel")] public bool Parallel { get; init; }
}

public sealed class GardenBakerVertexOcclusionBatchRequest
{
    [JsonPropertyName("specs")] public required IReadOnlyList<GardenBakerVertexOcclusionSpec> Specs { get; init; }
}

public sealed class GardenBakerVertexOcclusionBatchResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("backend")] public string Backend { get; init; } = "";
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("results")] public JsonElement[] Results { get; init; } = [];
    public string EffectiveError => !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;
}

public sealed class GardenBakerNifBatchCapabilities
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("backend")] public string Backend { get; init; } = "";
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("nif_batch_geometry_passes_supported")] public bool NifBatchGeometryPassesSupported { get; init; }
    [JsonPropertyName("mesh_lods_supported")] public bool MeshLodsSupported { get; init; }
    [JsonPropertyName("cluster_trees_supported")] public bool ClusterTreesSupported { get; init; }
    [JsonPropertyName("lightmap_unwrap_supported")] public bool LightmapUnwrapSupported { get; init; }
    [JsonPropertyName("meshoptimizer_linked")] public bool MeshoptimizerLinked { get; init; }
    [JsonPropertyName("xatlas_linked")] public bool XatlasLinked { get; init; }
    [JsonPropertyName("hex_lattice_supported")] public bool HexLatticeSupported { get; init; }
    [JsonPropertyName("mesh_scenes_batch_supported")] public bool MeshScenesBatchSupported { get; init; }
    [JsonPropertyName("vertex_occlusion_batch_supported")] public bool VertexOcclusionBatchSupported { get; init; }
    [JsonPropertyName("scenery_geometry_linked")] public bool SceneryGeometryLinked { get; init; }
    [JsonPropertyName("material_utils_linked")] public bool MaterialUtilsLinked { get; init; }
    [JsonPropertyName("material_utils_reason")] public string MaterialUtilsReason { get; init; } = "";
    public string EffectiveError => !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;
}

public static class GardenBakerMeshesGapsInterop
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static (int ExitCode, GardenBakerMeshesBatchEnvelope<GardenBakerHexLatticeResult> Result) DetectHexLatticeBatchV1(
        GardenBakerHexLatticeBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.DetectHexLatticeBatchExport,
            GardenBakerMeshesInterop.SerializeJson(request));
        return (outcome.ExitCode, ParseEnvelope<GardenBakerHexLatticeResult>(outcome));
    }

    public static (int ExitCode, GardenBakerMeshesBatchEnvelope<GardenBakerSceneItemResult> Result) BakeMeshScenesBatchV1(
        GardenBakerSceneBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.BakeMeshScenesBatchExport,
            GardenBakerMeshesInterop.SerializeJson(request));
        return (outcome.ExitCode, ParseEnvelope<GardenBakerSceneItemResult>(outcome));
    }

    public static (int ExitCode, GardenBakerVertexOcclusionBatchResult Result) BakeVertexOcclusionBatchV1(
        GardenBakerVertexOcclusionBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.BakeVertexOcclusionBatchExport,
            GardenBakerMeshesInterop.SerializeJson(request));
        return (outcome.ExitCode, ParseRawResult<GardenBakerVertexOcclusionBatchResult>(
            outcome,
            msg => new GardenBakerVertexOcclusionBatchResult { Ok = false, FirstError = msg }));
    }

    public static (int ExitCode, GardenBakerNifBatchCapabilities Result) QueryNifBatchCapabilitiesV1()
    {
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.NifBatchCapabilitiesExport,
            "{}");
        return (outcome.ExitCode, ParseRawResult<GardenBakerNifBatchCapabilities>(
            outcome,
            msg => new GardenBakerNifBatchCapabilities { Ok = false, FirstError = msg }));
    }

    public static GardenBakerVertexOcclusionBatchResult ParseOcclusionResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerVertexOcclusionBatchResult { Ok = exitCode == 0 && msg.Length == 0, FirstError = msg });

    public static GardenBakerNifBatchCapabilities ParseCapabilitiesResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerNifBatchCapabilities { Ok = exitCode == 0 && msg.Length == 0, FirstError = msg });

    private static GardenBakerMeshesBatchEnvelope<TItem> ParseEnvelope<TItem>(
        GardenBakerNativeMeshes.NativeJsonBatchOutcome outcome) =>
        outcome.Available
            ? GardenBakerMeshesInterop.ParseBatchResult<TItem>(outcome.Json, outcome.ExitCode)
            : new GardenBakerMeshesBatchEnvelope<TItem> { Ok = false, FirstError = outcome.Error ?? "Wave 2 export unavailable" };

    private static T ParseRawResult<T>(
        GardenBakerNativeMeshes.NativeJsonBatchOutcome outcome,
        Func<string, T> fallback) where T : class =>
        outcome.Available
            ? DeserializeOrError(outcome.Json, outcome.ExitCode, fallback)
            : fallback(outcome.Error ?? "Wave 2 export unavailable");

    private static T DeserializeOrError<T>(string? json, int exitCode, Func<string, T> fallback) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback(exitCode == 0 ? "" : $"garden_baker exited with code {exitCode}");
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? fallback($"Failed to deserialize garden_baker {typeof(T).Name} JSON response.");
    }
}
