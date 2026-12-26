using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerClothChainSpec
{
    [JsonPropertyName("positions")]
    public float[] Positions { get; init; } = [];

    [JsonPropertyName("velocities")]
    public float[] Velocities { get; init; } = [];

    [JsonPropertyName("animated_positions")]
    public float[] AnimatedPositions { get; init; } = [];

    [JsonPropertyName("parent_velocities")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? ParentVelocities { get; init; }

    [JsonPropertyName("rest_lengths")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? RestLengths { get; init; }

    [JsonPropertyName("max_swings")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? MaxSwings { get; init; }

    [JsonPropertyName("blend_weights")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? BlendWeights { get; init; }

    [JsonPropertyName("capsules_a")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? CapsulesA { get; init; }

    [JsonPropertyName("capsules_b")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? CapsulesB { get; init; }

    [JsonPropertyName("capsules_radius")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? CapsulesRadius { get; init; }

    [JsonPropertyName("capsules_friction")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? CapsulesFriction { get; init; }

    [JsonPropertyName("gravity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Gravity { get; init; }

    [JsonPropertyName("wind_velocity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? WindVelocity { get; init; }

    [JsonPropertyName("dt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Dt { get; init; }

    [JsonPropertyName("damping")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Damping { get; init; }

    [JsonPropertyName("steps")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Steps { get; init; }
}

public sealed class GardenBakerClothBakeRequest
{
    [JsonPropertyName("max_threads")]
    public int MaxThreads { get; init; }

    [JsonPropertyName("chains")]
    public IReadOnlyList<GardenBakerClothChainSpec> Chains { get; init; } = [];
}

public sealed class GardenBakerClothChainResult
{
    [JsonPropertyName("vertex_count")]
    public long VertexCount { get; init; }

    [JsonPropertyName("positions_base64")]
    public string? PositionsBase64 { get; init; }

    [JsonPropertyName("velocities_base64")]
    public string? VelocitiesBase64 { get; init; }
}

public sealed class GardenBakerClothBakeResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("chains")]
    public GardenBakerClothChainResult[] Chains { get; init; } = [];
}

public sealed class GardenBakerInjectRigTintsRequest
{
    [JsonPropertyName("tscn_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TscnText { get; init; }

    [JsonPropertyName("tscn_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TscnPath { get; init; }

    [JsonPropertyName("output_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OutputPath { get; init; }

    [JsonPropertyName("skin_tint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? SkinTint { get; init; }

    [JsonPropertyName("hair_tint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? HairTint { get; init; }
}

public sealed class GardenBakerInjectRigTintsResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("tscn_text")]
    public string? TscnText { get; init; }
}

public sealed class GardenBakerRigGpakEntry
{
    [JsonPropertyName("virtual_path")]
    public string VirtualPath { get; init; } = "";

    [JsonPropertyName("tscn_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TscnText { get; init; }

    [JsonPropertyName("source_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourcePath { get; init; }

    [JsonPropertyName("compress")]
    public bool Compress { get; init; } = true;

    [JsonPropertyName("skin_tint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? SkinTint { get; init; }

    [JsonPropertyName("hair_tint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? HairTint { get; init; }
}

public sealed class GardenBakerPackRigGpakRequest
{
    [JsonPropertyName("output_gpak_path")]
    public string OutputGpakPath { get; init; } = "";

    [JsonPropertyName("mount_prefix")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MountPrefix { get; init; }

    [JsonPropertyName("is_delta")]
    public bool IsDelta { get; init; }

    [JsonPropertyName("zstd_level")]
    public int ZstdLevel { get; init; } = 3;

    [JsonPropertyName("rig_stamp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RigStamp { get; init; }

    [JsonPropertyName("rig_stamp_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RigStampPath { get; init; }

    [JsonPropertyName("sidecar_stamp_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SidecarStampPath { get; init; }

    [JsonPropertyName("entries")]
    public IReadOnlyList<GardenBakerRigGpakEntry> Entries { get; init; } = [];
}

public sealed class GardenBakerPackRigGpakResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("written_chunks")]
    public string[] WrittenChunks { get; init; } = [];

    [JsonPropertyName("entry_count")]
    public long EntryCount { get; init; }

    [JsonPropertyName("has_rig_stamp")]
    public bool HasRigStamp { get; init; }
}
