using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerScalpCapRequest
{
    [JsonPropertyName("skin_positions")]
    public float[] SkinPositions { get; init; } = [];

    [JsonPropertyName("skin_indices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? SkinIndices { get; init; }

    [JsonPropertyName("strand_rest")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? StrandRest { get; init; }

    [JsonPropertyName("strand_point_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StrandPointCount { get; init; }

    [JsonPropertyName("strand_roots")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? StrandRoots { get; init; }

    [JsonPropertyName("max_strands")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxStrands { get; init; }

    [JsonPropertyName("max_threads")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxThreads { get; init; }

    [JsonPropertyName("reach")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Reach { get; init; }

    [JsonPropertyName("root_reach")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RootReach { get; init; }

    [JsonPropertyName("up")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Up { get; init; }

    [JsonPropertyName("lift")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Lift { get; init; }

    [JsonPropertyName("radius")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Radius { get; init; }

    [JsonPropertyName("step")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Step { get; init; }

    [JsonPropertyName("fade_mm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FadeMm { get; init; }

    [JsonPropertyName("hold_mm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HoldMm { get; init; }

    [JsonPropertyName("bind_cell")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BindCell { get; init; }

    [JsonPropertyName("bind_reach")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BindReach { get; init; }
}

public sealed class GardenBakerScalpCapResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("vertex_count")]
    public long VertexCount { get; init; }

    [JsonPropertyName("points_projected")]
    public long PointsProjected { get; init; }

    [JsonPropertyName("beyond_reach")]
    public long BeyondReach { get; init; }

    [JsonPropertyName("off_scalp")]
    public long OffScalp { get; init; }

    [JsonPropertyName("roots_off_skin")]
    public long RootsOffSkin { get; init; }

    [JsonPropertyName("unbound_count")]
    public long UnboundCount { get; init; }

    [JsonPropertyName("positions_base64")]
    public string? PositionsBase64 { get; init; }

    [JsonPropertyName("normals_base64")]
    public string? NormalsBase64 { get; init; }

    [JsonPropertyName("uvs_base64")]
    public string? UvsBase64 { get; init; }

    [JsonPropertyName("density_base64")]
    public string? DensityBase64 { get; init; }

    [JsonPropertyName("skin_triangle_base64")]
    public string? SkinTriangleBase64 { get; init; }

    [JsonPropertyName("skin_bary_base64")]
    public string? SkinBaryBase64 { get; init; }
}

public sealed class GardenBakerHairSkinProjectRequest
{
    [JsonPropertyName("positions")]
    public float[] Positions { get; init; } = [];

    [JsonPropertyName("indices")]
    public int[] Indices { get; init; } = [];

    [JsonPropertyName("queries")]
    public float[] Queries { get; init; } = [];

    [JsonPropertyName("reach")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Reach { get; init; }

    [JsonPropertyName("cell_size")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CellSize { get; init; }

    [JsonPropertyName("max_threads")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxThreads { get; init; }
}

public sealed class GardenBakerHairSkinProjectResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("hit_count")]
    public long HitCount { get; init; }

    [JsonPropertyName("tri_indices_base64")]
    public string? TriIndicesBase64 { get; init; }

    [JsonPropertyName("nearest_positions_base64")]
    public string? NearestPositionsBase64 { get; init; }

    [JsonPropertyName("distances_base64")]
    public string? DistancesBase64 { get; init; }

    [JsonPropertyName("barycentrics_base64")]
    public string? BarycentricsBase64 { get; init; }
}

public sealed class GardenBakerSkinScatterRequest
{
    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("rgba8_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Rgba8Base64 { get; init; }

    [JsonPropertyName("srgb_rgba")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? SrgbRgba { get; init; }

    [JsonPropertyName("factor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Factor { get; init; }

    [JsonPropertyName("max_threads")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxThreads { get; init; }

    [JsonPropertyName("seam_weld")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SeamWeld { get; init; }

    [JsonPropertyName("source_texels_per_mm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SourceTexelsPerMm { get; init; }

    [JsonPropertyName("uvs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Uvs { get; init; }

    [JsonPropertyName("positions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Positions { get; init; }

    [JsonPropertyName("tris")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Tris { get; init; }

    [JsonPropertyName("coverage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Coverage { get; init; }

    [JsonPropertyName("rim_distance")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double[]? RimDistance { get; init; }

    [JsonPropertyName("settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? Settings { get; init; }

    [JsonPropertyName("weld_settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? WeldSettings { get; init; }
}

public sealed class GardenBakerSkinScatterResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("factor")]
    public int Factor { get; init; }

    [JsonPropertyName("islands")]
    public int Islands { get; init; }

    [JsonPropertyName("density_per_mm")]
    public double DensityPerMm { get; init; }

    [JsonPropertyName("radius_range_mm")]
    public double RadiusRangeMm { get; init; }

    [JsonPropertyName("skin_share")]
    public double SkinShare { get; init; }

    [JsonPropertyName("weld_applied")]
    public bool WeldApplied { get; init; }

    [JsonPropertyName("weld_pairs")]
    public long WeldPairs { get; init; }

    [JsonPropertyName("weld_side_edges")]
    public long WeldSideEdges { get; init; }

    [JsonPropertyName("weld_constraints")]
    public long WeldConstraints { get; init; }

    [JsonPropertyName("weld_band_texels")]
    public long WeldBandTexels { get; init; }

    [JsonPropertyName("weld_error_before")]
    public double WeldErrorBefore { get; init; }

    [JsonPropertyName("weld_error_after")]
    public double WeldErrorAfter { get; init; }

    [JsonPropertyName("color_weight_base64")]
    public string? ColorWeightBase64 { get; init; }

    [JsonPropertyName("radius_scale_radius_base64")]
    public string? RadiusScaleRadiusBase64 { get; init; }
}

public sealed class GardenBakerSkinWeldRequest
{
    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("uvs")]
    public double[] Uvs { get; init; } = [];

    [JsonPropertyName("positions")]
    public double[] Positions { get; init; } = [];

    [JsonPropertyName("tris")]
    public int[] Tris { get; init; } = [];

    [JsonPropertyName("linear_rgb")]
    public double[] LinearRgb { get; init; } = [];

    [JsonPropertyName("weight")]
    public double[] Weight { get; init; } = [];

    [JsonPropertyName("sigma")]
    public double[] Sigma { get; init; } = [];

    [JsonPropertyName("factor")]
    public int Factor { get; init; } = 1;

    [JsonPropertyName("max_threads")]
    public int MaxThreads { get; init; }

    [JsonPropertyName("texels_per_mm")]
    public double TexelsPerMm { get; init; } = 0.55;

    [JsonPropertyName("weld_settings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? WeldSettings { get; init; }
}

public sealed class GardenBakerSkinWeldResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("weld_applied")]
    public bool WeldApplied { get; init; }

    [JsonPropertyName("weld_pairs")]
    public long WeldPairs { get; init; }

    [JsonPropertyName("weld_side_edges")]
    public long WeldSideEdges { get; init; }

    [JsonPropertyName("weld_constraints")]
    public long WeldConstraints { get; init; }

    [JsonPropertyName("weld_band_texels")]
    public long WeldBandTexels { get; init; }

    [JsonPropertyName("weld_error_before")]
    public double WeldErrorBefore { get; init; }

    [JsonPropertyName("weld_error_after")]
    public double WeldErrorAfter { get; init; }

    [JsonPropertyName("linear_rgb_base64")]
    public string? LinearRgbBase64 { get; init; }

    [JsonPropertyName("weight_base64")]
    public string? WeightBase64 { get; init; }

    [JsonPropertyName("sigma_base64")]
    public string? SigmaBase64 { get; init; }
}
