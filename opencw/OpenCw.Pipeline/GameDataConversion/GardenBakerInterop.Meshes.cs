using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerMeshesWriterOptions
{
    [JsonPropertyName("output_gpak_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutputGpakPath { get; init; }
    [JsonPropertyName("max_chunk_bytes")] public long MaxChunkBytes { get; init; }
    [JsonPropertyName("mount_prefix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MountPrefix { get; init; }
    [JsonPropertyName("is_delta")] public bool IsDelta { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
}

public sealed class GardenBakerMeshesBatchEnvelope<TItem>
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("backend")] public string Backend { get; init; } = "";
    [JsonPropertyName("mode")] public string Mode { get; init; } = "";
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("written_chunks")] public string[] WrittenChunks { get; init; } = [];
    [JsonPropertyName("entry_count")] public long EntryCount { get; init; }
    [JsonPropertyName("unique_blob_count")] public long UniqueBlobCount { get; init; }
    [JsonPropertyName("dedup_bytes_saved")] public long DedupBytesSaved { get; init; }
    [JsonPropertyName("total_uncompressed_bytes")] public long TotalUncompressedBytes { get; init; }
    [JsonPropertyName("total_compressed_bytes")] public long TotalCompressedBytes { get; init; }
    [JsonPropertyName("results")] public TItem[] Results { get; init; } = [];
    public string EffectiveError => !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;
}

public sealed class GardenBakerDdsSpec
{
    [JsonPropertyName("dds_bytes_base64")] public required string DdsBytesBase64 { get; init; }
    [JsonPropertyName("virtual_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? VirtualPath { get; init; }
    [JsonPropertyName("srgb")] public bool Srgb { get; init; }
    [JsonPropertyName("max_dim")] public int MaxDim { get; init; }
    [JsonPropertyName("streaming_min")] public uint StreamingMin { get; init; }
    [JsonPropertyName("streaming_max")] public uint StreamingMax { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
    [JsonPropertyName("need_thumbnail")] public bool NeedThumbnail { get; init; } = true;
}

public sealed class GardenBakerDdsBatchRequest
{
    [JsonPropertyName("specs")] public required IReadOnlyList<GardenBakerDdsSpec> Specs { get; init; }
    [JsonPropertyName("output_gpak_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutputGpakPath { get; init; }
    [JsonPropertyName("max_chunk_bytes")] public long MaxChunkBytes { get; init; }
    [JsonPropertyName("mount_prefix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MountPrefix { get; init; }
    [JsonPropertyName("is_delta")] public bool IsDelta { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
    [JsonPropertyName("vram_budget_mb")] public int VramBudgetMb { get; init; } = 512;
}

public sealed class GardenBakerDdsItemResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("godot_format")] public int GodotFormat { get; init; }
    [JsonPropertyName("rebuilt_linear_mips")] public bool RebuiltLinearMips { get; init; }
    [JsonPropertyName("thumb_width")] public int ThumbWidth { get; init; }
    [JsonPropertyName("thumb_height")] public int ThumbHeight { get; init; }
    [JsonPropertyName("thumb_rgba8_base64")] public string ThumbRgba8Base64 { get; init; } = "";
    [JsonPropertyName("stex_bytes_base64")] public string StexBytesBase64 { get; init; } = "";
}

public sealed class GardenBakerGiAlbedoHintDto
{
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("rgba8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Rgba8Base64 { get; init; }
    [JsonPropertyName("opacity_range")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? OpacityRange { get; init; }
    [JsonPropertyName("alpha_scissor")] public float AlphaScissor { get; init; } = 0.5f;
    [JsonPropertyName("opacity_mode")] public int OpacityMode { get; init; }
    [JsonPropertyName("tint_linear")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? TintLinear { get; init; }
    [JsonPropertyName("base_weight")] public float BaseWeight { get; init; } = 1f;
    [JsonPropertyName("base_metalness")] public float BaseMetalness { get; init; }
    [JsonPropertyName("uv_offset")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? UvOffset { get; init; }
    [JsonPropertyName("uv_scale")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? UvScale { get; init; }
    [JsonPropertyName("use_vertex_color")] public bool UseVertexColor { get; init; }
    [JsonPropertyName("vertex_color_is_srgb")] public bool VertexColorIsSrgb { get; init; }
    [JsonPropertyName("use_vertex_alpha")] public bool UseVertexAlpha { get; init; }
}

public sealed class GardenBakerGiEmissionHintDto
{
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("rgba8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Rgba8Base64 { get; init; }
    [JsonPropertyName("uv_scale")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? UvScale { get; init; }
    [JsonPropertyName("uv_offset")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? UvOffset { get; init; }
    [JsonPropertyName("tint_linear")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? TintLinear { get; init; }
    [JsonPropertyName("range_low")] public float RangeLow { get; init; }
    [JsonPropertyName("range_high")] public float RangeHigh { get; init; } = 1000f;
}

public sealed class GardenBakerNifPieceDto
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("material_index")] public int MaterialIndex { get; init; } = -1;
    [JsonPropertyName("tris")] public int[] Tris { get; init; } = [];
    [JsonPropertyName("casts_shadow")] public bool CastsShadow { get; init; } = true;
    [JsonPropertyName("double_sided_material")] public bool DoubleSidedMaterial { get; init; }
    [JsonPropertyName("atlas_vertex")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int[]? AtlasVertex { get; init; }
    [JsonPropertyName("atlas_uv")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? AtlasUv { get; init; }
    [JsonPropertyName("gi_albedo_hint")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public GardenBakerGiAlbedoHintDto? GiAlbedoHint { get; init; }
}

public sealed class GardenBakerNifPartDto
{
    [JsonPropertyName("part_index")] public int PartIndex { get; init; } = -1;
    [JsonPropertyName("hidden")] public bool Hidden { get; init; }
    [JsonPropertyName("material_index")] public int MaterialIndex { get; init; } = -1;
    [JsonPropertyName("is_effect")] public bool IsEffect { get; init; }
    [JsonPropertyName("alpha_mode")] public int AlphaMode { get; init; }
    [JsonPropertyName("two_sided")] public bool TwoSided { get; init; }
    [JsonPropertyName("decal")] public bool Decal { get; init; }
    [JsonPropertyName("casts_shadow")] public bool CastsShadow { get; init; } = true;
    [JsonPropertyName("double_sided_material")] public bool DoubleSidedMaterial { get; init; }
    [JsonPropertyName("is_glass_texture")] public bool IsGlassTexture { get; init; }
    [JsonPropertyName("surface_name")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SurfaceName { get; init; }
    [JsonPropertyName("gi_albedo_hint")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public GardenBakerGiAlbedoHintDto? GiAlbedoHint { get; init; }
    [JsonPropertyName("gi_emission_hint")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public GardenBakerGiEmissionHintDto? GiEmissionHint { get; init; }
    [JsonPropertyName("glow_texture_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? GlowTexturePath { get; init; }
    [JsonPropertyName("emission_color")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? EmissionColor { get; init; }
    [JsonPropertyName("emission_scale")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float? EmissionScale { get; init; }
    [JsonPropertyName("env_map_enabled")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? EnvMapEnabled { get; init; }
    [JsonPropertyName("env_map_scale")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float? EnvMapScale { get; init; }
    [JsonPropertyName("cube_texture_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CubeTexturePath { get; init; }
    [JsonPropertyName("pieces")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<GardenBakerNifPieceDto>? Pieces { get; init; }
}

public sealed class GardenBakerNifSpec
{
    [JsonPropertyName("nif_bytes_base64")] public required string NifBytesBase64 { get; init; }
    [JsonPropertyName("virtual_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? VirtualPath { get; init; }
    [JsonPropertyName("root_name")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RootName { get; init; }
    [JsonPropertyName("uid")] public long Uid { get; init; } = -1;
    [JsonPropertyName("compress_resource")] public bool CompressResource { get; init; }
    [JsonPropertyName("units_per_metre")] public float UnitsPerMetre { get; init; } = 69.99125f;
    [JsonPropertyName("apply_skin_rest_pose")] public bool ApplySkinRestPose { get; init; } = true;
    [JsonPropertyName("bake_vertex_occlusion")] public bool BakeVertexOcclusion { get; init; } = true;
    [JsonPropertyName("detect_sky_cover")] public bool DetectSkyCover { get; init; } = true;
    [JsonPropertyName("read_collision")] public bool ReadCollision { get; init; } = true;
    [JsonPropertyName("unwrap_texel_size")] public float UnwrapTexelSize { get; init; }
    [JsonPropertyName("mesh_lods")] public bool MeshLods { get; init; }
    [JsonPropertyName("pick_rule")] public int PickRule { get; init; }
    [JsonPropertyName("pick_only_collision_layer")] public int PickOnlyCollisionLayer { get; init; } = 512;
    [JsonPropertyName("collides_with_nothing_layers")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int[]? CollidesWithNothingLayers { get; init; }
    [JsonPropertyName("non_collidable_layer")] public int NonCollidableLayer { get; init; } = -1;
    [JsonPropertyName("parts")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<GardenBakerNifPartDto>? Parts { get; init; }
    [JsonPropertyName("materials")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<Dictionary<string, object?>>? Materials { get; init; }
}

public sealed class GardenBakerNifBatchRequest
{
    [JsonPropertyName("radicle_lib_path")] public required string RadicleLibPath { get; init; }
    [JsonPropertyName("specs")] public required IReadOnlyList<GardenBakerNifSpec> Specs { get; init; }
    [JsonPropertyName("output_gpak_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutputGpakPath { get; init; }
    [JsonPropertyName("max_chunk_bytes")] public long MaxChunkBytes { get; init; }
    [JsonPropertyName("mount_prefix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MountPrefix { get; init; }
    [JsonPropertyName("is_delta")] public bool IsDelta { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
    [JsonPropertyName("cluster_tree_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ClusterTreePath { get; init; }
    [JsonPropertyName("cluster_tree_names_root")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ClusterTreeNamesRoot { get; init; }
}

public sealed class GardenBakerNifItemResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("fallback")] public bool Fallback { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("virtual_path")] public string VirtualPath { get; init; } = "";
    [JsonPropertyName("bytes_written")] public long BytesWritten { get; init; }
    [JsonPropertyName("is_marker")] public bool IsMarker { get; init; }
    [JsonPropertyName("is_collision_only")] public bool IsCollisionOnly { get; init; }
    [JsonPropertyName("has_collision")] public bool HasCollision { get; init; }
    [JsonPropertyName("collision_source")] public string CollisionSource { get; init; } = "";
    [JsonPropertyName("collision_skipped_shapes")] public long CollisionSkippedShapes { get; init; }
    [JsonPropertyName("collision_undecodable_systems")] public long CollisionUndecodableSystems { get; init; }
    [JsonPropertyName("shape_count")] public int ShapeCount { get; init; }
    [JsonPropertyName("vertex_count")] public int VertexCount { get; init; }
    [JsonPropertyName("occlusion_vertices")] public int OcclusionVertices { get; init; }
    [JsonPropertyName("skinned_shapes")] public int SkinnedShapes { get; init; }
    [JsonPropertyName("skin_vertices_moved")] public int SkinVerticesMoved { get; init; }
    [JsonPropertyName("skin_complete")] public bool SkinComplete { get; init; }
    [JsonPropertyName("cluster_trees")] public int ClusterTrees { get; init; }
    [JsonPropertyName("cluster_tree_error")] public string ClusterTreeError { get; init; } = "";
    [JsonPropertyName("scn_bytes_base64")] public string ScnBytesBase64 { get; init; } = "";
}

public sealed class GardenBakerOpenPbrSlotSpec
{
    [JsonPropertyName("dds_bytes_base64")] public required string DdsBytesBase64 { get; init; }
    [JsonPropertyName("smooth_spec_rel_path")] public required string SmoothSpecRelPath { get; init; }
    [JsonPropertyName("smoothness")] public float Smoothness { get; init; } = 1f;
    [JsonPropertyName("spec_tint_rgb8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SpecTintRgb8Base64 { get; init; }
    [JsonPropertyName("spec_tint_width")] public int SpecTintWidth { get; init; }
    [JsonPropertyName("spec_tint_height")] public int SpecTintHeight { get; init; }
    [JsonPropertyName("spec_tint_peak")] public float SpecTintPeak { get; init; } = 1f;
    [JsonPropertyName("max_dim")] public int MaxDim { get; init; }
    [JsonPropertyName("rdo_lambda")] public float RdoLambda { get; init; }
    [JsonPropertyName("streaming_min")] public uint StreamingMin { get; init; }
    [JsonPropertyName("streaming_max")] public uint StreamingMax { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
}

public sealed class GardenBakerOpenPbrHazeSpec
{
    [JsonPropertyName("dds_bytes_base64")] public required string DdsBytesBase64 { get; init; }
    [JsonPropertyName("smooth_spec_rel_path")] public required string SmoothSpecRelPath { get; init; }
    [JsonPropertyName("non_sheeting_boxes")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<float[]>? NonSheetingBoxes { get; init; }
    [JsonPropertyName("max_dim")] public int MaxDim { get; init; }
    [JsonPropertyName("rdo_lambda")] public float RdoLambda { get; init; }
    [JsonPropertyName("streaming_min")] public uint StreamingMin { get; init; }
    [JsonPropertyName("streaming_max")] public uint StreamingMax { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
}

public sealed class GardenBakerOpenPbrHeightSpec
{
    [JsonPropertyName("dds_bytes_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DdsBytesBase64 { get; init; }
    [JsonPropertyName("normal_rgba8_base64")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? NormalRgba8Base64 { get; init; }
    [JsonPropertyName("normal_width")] public int NormalWidth { get; init; }
    [JsonPropertyName("normal_height")] public int NormalHeight { get; init; }
    [JsonPropertyName("virtual_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? VirtualPath { get; init; }
    [JsonPropertyName("sidecar_virtual_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SidecarVirtualPath { get; init; }
    [JsonPropertyName("max_side")] public int MaxSide { get; init; } = 1024;
    [JsonPropertyName("min_side")] public int MinSide { get; init; } = 16;
    [JsonPropertyName("low_cut_fraction")] public double LowCutFraction { get; init; } = 1.0 / 64.0;
    [JsonPropertyName("min_relief_texels")] public double MinReliefTexels { get; init; } = 0.25;
    [JsonPropertyName("clip_tail")] public double ClipTail { get; init; } = 0.01;
    [JsonPropertyName("max_slope_residual")] public double MaxSlopeResidual { get; init; } = 0.6;
    [JsonPropertyName("green_down")] public bool GreenDown { get; init; } = true;
    [JsonPropertyName("single_pass_bc4")] public bool SinglePassBc4 { get; init; } = true;
    [JsonPropertyName("rdo_lambda")] public double RdoLambda { get; init; }
    [JsonPropertyName("dds_max_dim")] public int DdsMaxDim { get; init; }
    [JsonPropertyName("streaming_min")] public uint StreamingMin { get; init; }
    [JsonPropertyName("streaming_max")] public uint StreamingMax { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
    [JsonPropertyName("settings")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Settings { get; init; }
    [JsonPropertyName("output_format")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? OutputFormat { get; init; }
}

public sealed class GardenBakerOpenPbrBatchRequest<TSpec>
{
    [JsonPropertyName("mode")] public required string Mode { get; init; }
    [JsonPropertyName("specs")] public required IReadOnlyList<TSpec> Specs { get; init; }
    [JsonPropertyName("output_gpak_path")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? OutputGpakPath { get; init; }
    [JsonPropertyName("max_chunk_bytes")] public long MaxChunkBytes { get; init; }
    [JsonPropertyName("mount_prefix")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MountPrefix { get; init; }
    [JsonPropertyName("is_delta")] public bool IsDelta { get; init; }
    [JsonPropertyName("zstd_level")] public int ZstdLevel { get; init; } = 3;
    [JsonPropertyName("vram_budget_mb")] public int VramBudgetMb { get; init; } = 512;
}

public sealed class GardenBakerOpenPbrSlotResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("src_width")] public int SrcWidth { get; init; }
    [JsonPropertyName("src_height")] public int SrcHeight { get; init; }
    [JsonPropertyName("cache_key")] public string CacheKey { get; init; } = "";
    [JsonPropertyName("packing")] public int Packing { get; init; }
    [JsonPropertyName("tinted")] public bool Tinted { get; init; }
    [JsonPropertyName("tint_mismatch")] public bool TintMismatch { get; init; }
    [JsonPropertyName("rough_rel")] public string RoughRel { get; init; } = "";
    [JsonPropertyName("rough_virtual_path")] public string RoughVirtualPath { get; init; } = "";
    [JsonPropertyName("rough_godot_format")] public int RoughGodotFormat { get; init; }
    [JsonPropertyName("spec_rel")] public string SpecRel { get; init; } = "";
    [JsonPropertyName("spec_virtual_path")] public string SpecVirtualPath { get; init; } = "";
    [JsonPropertyName("spec_godot_format")] public int SpecGodotFormat { get; init; }
    [JsonPropertyName("textures_written")] public int TexturesWritten { get; init; }
    [JsonPropertyName("is_uniform_roughness")] public bool IsUniformRoughness { get; init; }
    [JsonPropertyName("uniform_roughness")] public double UniformRoughness { get; init; }
    [JsonPropertyName("is_uniform_weight")] public bool IsUniformWeight { get; init; }
    [JsonPropertyName("uniform_weight")] public double UniformWeight { get; init; }
    [JsonPropertyName("rough_stex_bytes_base64")] public string RoughStexBytesBase64 { get; init; } = "";
    [JsonPropertyName("spec_stex_bytes_base64")] public string SpecStexBytesBase64 { get; init; } = "";
}

public sealed class GardenBakerOpenPbrHazeResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("uniform")] public bool Uniform { get; init; }
    [JsonPropertyName("uniform_value")] public double UniformValue { get; init; }
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("src_width")] public int SrcWidth { get; init; }
    [JsonPropertyName("src_height")] public int SrcHeight { get; init; }
    [JsonPropertyName("rel")] public string Rel { get; init; } = "";
    [JsonPropertyName("virtual_path")] public string VirtualPath { get; init; } = "";
    [JsonPropertyName("godot_format")] public int GodotFormat { get; init; }
    [JsonPropertyName("written")] public bool Written { get; init; }
    [JsonPropertyName("reused")] public bool Reused { get; init; }
    [JsonPropertyName("stex_bytes_base64")] public string StexBytesBase64 { get; init; } = "";
}

public sealed class GardenBakerOpenPbrHeightResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("status")] public string Status { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("width")] public int Width { get; init; }
    [JsonPropertyName("height")] public int Height { get; init; }
    [JsonPropertyName("mip_count")] public int MipCount { get; init; }
    [JsonPropertyName("godot_format")] public int GodotFormat { get; init; }
    [JsonPropertyName("scale")] public double Scale { get; init; }
    [JsonPropertyName("reference_offset")] public double ReferenceOffset { get; init; }
    [JsonPropertyName("height_reference")] public double HeightReference { get; init; }
    [JsonPropertyName("residual")] public double Residual { get; init; }
    [JsonPropertyName("relief_texels")] public double ReliefTexels { get; init; }
    [JsonPropertyName("sidecar_json")] public string SidecarJson { get; init; } = "";
    [JsonPropertyName("stex_bytes_base64")] public string StexBytesBase64 { get; init; } = "";
}

public static class GardenBakerMeshesInterop
{
    public const string OpenPbrSlotsMode = "slots";
    public const string OpenPbrHazeRetroMode = "haze_retro";
    public const string OpenPbrHeightsMode = "heights";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static GardenBakerProbeResult ProbeMeshesAvailability(string? projectPath = null) =>
        ProbeMeshesAvailability(projectPath, envOverride: null, baseDir: null, includeParentSearch: true);

    public static GardenBakerProbeResult ProbeMeshesAvailability(
        string? projectPath,
        string? envOverride,
        string? baseDir,
        bool includeParentSearch)
    {
        string? resolved = GardenBakerInterop.ResolveLibraryPath(
            envOverride: envOverride,
            baseDir: baseDir,
            projectPath: projectPath,
            includeParentSearch: includeParentSearch);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return new GardenBakerProbeResult(
                false,
                null,
                0,
                $"{GardenBakerInterop.LibraryFileName} was not found (checked {GardenBakerInterop.EnvVar}, AppContext.BaseDirectory, and <project>/engine/)");
        }
        return GardenBakerNativeMeshes.ProbeMeshesAbi(resolved);
    }

    public static bool IsMeshesAvailable(string? projectPath = null) =>
        ProbeMeshesAvailability(projectPath).Available;

    public static (int ExitCode, GardenBakerMeshesBatchEnvelope<GardenBakerDdsItemResult> Result) BakeDdsBatchV1(
        GardenBakerDdsBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.DdsBakeBatchExport,
            SerializeJson(request));
        return (outcome.ExitCode, ParseEnvelope<GardenBakerDdsItemResult>(outcome));
    }

    public static (int ExitCode, GardenBakerMeshesBatchEnvelope<GardenBakerNifItemResult> Result) ConvertNifBatchV1(
        GardenBakerNifBatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.NifConvertBatchExport,
            SerializeJson(request));
        return (outcome.ExitCode, ParseEnvelope<GardenBakerNifItemResult>(outcome));
    }

    public static (int ExitCode, GardenBakerMeshesBatchEnvelope<TResult> Result) PackOpenPbrV1<TSpec, TResult>(
        GardenBakerOpenPbrBatchRequest<TSpec> request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = GardenBakerNativeMeshes.InvokeJsonBatch(
            GardenBakerNativeMeshes.OpenPbrPackExport,
            SerializeJson(request));
        return (outcome.ExitCode, ParseEnvelope<TResult>(outcome));
    }

    public static string SerializeJson<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static GardenBakerMeshesBatchEnvelope<TItem> ParseBatchResult<TItem>(string? json, int exitCode)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new GardenBakerMeshesBatchEnvelope<TItem>
            {
                Ok = exitCode == 0,
                FirstError = exitCode == 0 ? "" : $"garden_baker exited with code {exitCode}",
            };
        }
        return JsonSerializer.Deserialize<GardenBakerMeshesBatchEnvelope<TItem>>(json, JsonOptions)
            ?? new GardenBakerMeshesBatchEnvelope<TItem>
            {
                Ok = false,
                FirstError = $"Failed to deserialize garden_baker {typeof(TItem).Name} batch JSON response.",
            };
    }

    private static GardenBakerMeshesBatchEnvelope<TItem> ParseEnvelope<TItem>(
        GardenBakerNativeMeshes.NativeJsonBatchOutcome outcome) =>
        outcome.Available
            ? ParseBatchResult<TItem>(outcome.Json, outcome.ExitCode)
            : new GardenBakerMeshesBatchEnvelope<TItem> { Ok = false, FirstError = outcome.Error ?? "Wave 2 export unavailable" };
}
