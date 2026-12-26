using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerHairBakeRequest
{
    [JsonPropertyName("positions")]
    public float[] Positions { get; init; } = [];

    [JsonPropertyName("texels")]
    public float[] Texels { get; init; } = [];

    [JsonPropertyName("rgba_base64")]
    public string RgbaBase64 { get; init; } = "";

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("normals")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Normals { get; init; }

    [JsonPropertyName("tangents")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Tangents { get; init; }

    [JsonPropertyName("tangent_sign")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? TangentSign { get; init; }

    [JsonPropertyName("uvs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Uvs { get; init; }

    [JsonPropertyName("c0")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? C0 { get; init; }

    [JsonPropertyName("vertex_alpha")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? VertexAlpha { get; init; }

    [JsonPropertyName("indices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Indices { get; init; }

    [JsonPropertyName("skin_positions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? SkinPositions { get; init; }

    [JsonPropertyName("skin_indices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? SkinIndices { get; init; }

    [JsonPropertyName("coverage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Coverage { get; init; }

    [JsonPropertyName("guide_spacing")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GuideSpacing { get; init; }

    [JsonPropertyName("alpha_cut")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AlphaCut { get; init; }

    [JsonPropertyName("min_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MinLength { get; init; }

    [JsonPropertyName("lift")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Lift { get; init; }

    [JsonPropertyName("root_width")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RootWidth { get; init; }

    [JsonPropertyName("tip_width")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TipWidth { get; init; }

    [JsonPropertyName("snap_max")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SnapMax { get; init; }

    [JsonPropertyName("snap_fade")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SnapFade { get; init; }

    [JsonPropertyName("snap_lift")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SnapLift { get; init; }

    [JsonPropertyName("bind_cell")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BindCell { get; init; }

    [JsonPropertyName("bind_reach")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BindReach { get; init; }

    [JsonPropertyName("guide_root_radius")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GuideRootRadius { get; init; }

    [JsonPropertyName("guide_tip_radius")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GuideTipRadius { get; init; }

    [JsonPropertyName("budget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Budget { get; init; }

    [JsonPropertyName("guide_points")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? GuidePoints { get; init; }

    [JsonPropertyName("strand_points")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StrandPoints { get; init; }

    [JsonPropertyName("max_guides")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxGuides { get; init; }

    [JsonPropertyName("seed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Seed { get; init; }

    [JsonPropertyName("stiff_segments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StiffSegments { get; init; }

    [JsonPropertyName("stiff_strength")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StiffStrength { get; init; }

    [JsonPropertyName("soft_strength")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SoftStrength { get; init; }
}

public sealed class GardenBakerHairBakeResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("outcome")]
    public string Outcome { get; init; } = "";

    [JsonPropertyName("cards")]
    public int Cards { get; init; }

    [JsonPropertyName("kept")]
    public int Kept { get; init; }

    [JsonPropertyName("too_big")]
    public int TooBig { get; init; }

    [JsonPropertyName("no_hair")]
    public int NoHair { get; init; }

    [JsonPropertyName("short")]
    public int Short { get; init; }

    [JsonPropertyName("guides")]
    public int Guides { get; init; }

    [JsonPropertyName("snapped")]
    public int Snapped { get; init; }

    [JsonPropertyName("drawn")]
    public int Drawn { get; init; }

    [JsonPropertyName("natural")]
    public int Natural { get; init; }

    [JsonPropertyName("mean_color")]
    public float[]? MeanColor { get; init; }

    [JsonPropertyName("guide_roots")]
    public JsonElement? GuideRoots { get; init; }

    [JsonPropertyName("strand_rest_base64")]
    public string? StrandRestBase64 { get; init; }

    [JsonPropertyName("guide_rest_base64")]
    public string? GuideRestBase64 { get; init; }

    [JsonPropertyName("guide_frames_base64")]
    public string? GuideFramesBase64 { get; init; }

    [JsonPropertyName("stiffness_base64")]
    public string? StiffnessBase64 { get; init; }

    [JsonPropertyName("roots_base64")]
    public string? RootsBase64 { get; init; }

    [JsonPropertyName("point_attributes_base64")]
    public string? PointAttributesBase64 { get; init; }

    [JsonPropertyName("strand_triangle_base64")]
    public string? StrandTriangleBase64 { get; init; }

    [JsonPropertyName("strand_bary_base64")]
    public string? StrandBaryBase64 { get; init; }

    [JsonPropertyName("guide_triangle_base64")]
    public string? GuideTriangleBase64 { get; init; }

    [JsonPropertyName("guide_bary_base64")]
    public string? GuideBaryBase64 { get; init; }

    public string EffectiveError =>
        !string.IsNullOrEmpty(Error) ? Error
        : !string.IsNullOrEmpty(FirstError) ? FirstError
        : ErrorMessage;
}

public sealed class GardenBakerFaceLayerSpec
{
    [JsonPropertyName("mask_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaskPath { get; init; }

    [JsonPropertyName("mask_dds_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaskDdsBase64 { get; init; }

    [JsonPropertyName("mask_rgba8_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaskRgba8Base64 { get; init; }

    [JsonPropertyName("mask_width")]
    public int MaskWidth { get; init; }

    [JsonPropertyName("mask_height")]
    public int MaskHeight { get; init; }

    [JsonPropertyName("mask_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaskName { get; init; }

    [JsonPropertyName("r")]
    public float R { get; init; } = 1.0f;

    [JsonPropertyName("g")]
    public float G { get; init; } = 1.0f;

    [JsonPropertyName("b")]
    public float B { get; init; } = 1.0f;

    [JsonPropertyName("opacity")]
    public float Opacity { get; init; }

    [JsonPropertyName("blend_op")]
    public uint BlendOp { get; init; }

    [JsonPropertyName("use_texture_color")]
    public bool UseTextureColor { get; init; }

    [JsonPropertyName("alpha_mask")]
    public bool AlphaMask { get; init; }
}

public sealed class GardenBakerSkinTintItem
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "skin";

    [JsonPropertyName("source_dds_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceDdsBase64 { get; init; }

    [JsonPropertyName("source_rgba8_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceRgba8Base64 { get; init; }

    [JsonPropertyName("source_width")]
    public int SourceWidth { get; init; }

    [JsonPropertyName("source_height")]
    public int SourceHeight { get; init; }

    [JsonPropertyName("tint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Tint { get; init; }

    [JsonPropertyName("multiply")]
    public bool Multiply { get; init; }

    [JsonPropertyName("palette_dds_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PaletteDdsBase64 { get; init; }

    [JsonPropertyName("palette_rgba8_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PaletteRgba8Base64 { get; init; }

    [JsonPropertyName("palette_width")]
    public int PaletteWidth { get; init; }

    [JsonPropertyName("palette_height")]
    public int PaletteHeight { get; init; }

    [JsonPropertyName("palette_row")]
    public double PaletteRow { get; init; }

    [JsonPropertyName("layers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GardenBakerFaceLayerSpec>? Layers { get; init; }

    [JsonPropertyName("virtual_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VirtualPath { get; init; }

    [JsonPropertyName("srgb")]
    public bool Srgb { get; init; } = true;

    [JsonPropertyName("return_rgba8")]
    public bool ReturnRgba8 { get; init; }

    [JsonPropertyName("format")]
    public int Format { get; init; } = -1;

    [JsonPropertyName("streaming_min")]
    public uint StreamingMin { get; init; }

    [JsonPropertyName("streaming_max")]
    public uint StreamingMax { get; init; }

    [JsonPropertyName("zstd_level")]
    public int ZstdLevel { get; init; } = 3;

    [JsonPropertyName("rdo_lambda")]
    public float RdoLambda { get; init; }
}

public sealed class GardenBakerSkinTintBatchRequest
{
    [JsonPropertyName("items")]
    public IReadOnlyList<GardenBakerSkinTintItem> Items { get; init; } = [];

    [JsonPropertyName("output_gpak_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OutputGpakPath { get; init; }

    [JsonPropertyName("mount_prefix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MountPrefix { get; init; }

    [JsonPropertyName("is_delta")]
    public bool IsDelta { get; init; }

    [JsonPropertyName("zstd_level")]
    public int ZstdLevel { get; init; } = 3;
}

public sealed class GardenBakerSkinTintItemResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("godot_format")]
    public int GodotFormat { get; init; } = -1;

    [JsonPropertyName("mip_count")]
    public int MipCount { get; init; }

    [JsonPropertyName("rgba8_base64")]
    public string? Rgba8Base64 { get; init; }

    [JsonPropertyName("stex_base64")]
    public string? StexBase64 { get; init; }
}

public sealed class GardenBakerSkinTintBatchResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("written_chunks")]
    public string[] WrittenChunks { get; init; } = [];

    [JsonPropertyName("entry_count")]
    public long EntryCount { get; init; }

    [JsonPropertyName("results")]
    public GardenBakerSkinTintItemResult[] Results { get; init; } = [];

    public string EffectiveError =>
        !string.IsNullOrEmpty(Error) ? Error
        : !string.IsNullOrEmpty(FirstError) ? FirstError
        : ErrorMessage;
}
