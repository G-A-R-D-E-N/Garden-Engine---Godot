using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class GardenBakerBoneSpec
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("parent")]
    public int Parent { get; init; } = -1;

    [JsonPropertyName("rest_transform")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? RestTransform { get; init; }

    [JsonPropertyName("rest_pos")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? RestPos { get; init; }

    [JsonPropertyName("rest_rot")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? RestRot { get; init; }

    [JsonPropertyName("rest_scale")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? RestScale { get; init; }
}

public sealed class GardenBakerNpcPartSpec
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("nif_bytes_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NifBytesBase64 { get; init; }

    [JsonPropertyName("material_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaterialPath { get; init; }

    [JsonPropertyName("bgsm_override")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BgsmOverride { get; init; }

    [JsonPropertyName("is_head_part")]
    public bool IsHeadPart { get; init; }

    [JsonPropertyName("body_weight")]
    public float BodyWeight { get; init; }

    [JsonPropertyName("positions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Positions { get; init; }

    [JsonPropertyName("normals")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Normals { get; init; }

    [JsonPropertyName("tangents")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Tangents { get; init; }

    [JsonPropertyName("uvs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Uvs { get; init; }

    [JsonPropertyName("colors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Colors { get; init; }

    [JsonPropertyName("indices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Indices { get; init; }

    [JsonPropertyName("bone_indices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? BoneIndices { get; init; }

    [JsonPropertyName("bone_weights")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? BoneWeights { get; init; }

    [JsonPropertyName("skin_bone_names")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SkinBoneNames { get; init; }

    [JsonPropertyName("skin_inverse_binds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[][]? SkinInverseBinds { get; init; }

    [JsonPropertyName("shapes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GardenBakerNpcShapeSpec>? Shapes { get; set; }

    [JsonIgnore]
    public string SourceEntry { get; init; } = "";
}

public sealed class GardenBakerNpcShapeSpec
{
    [JsonPropertyName("hidden")]
    public bool Hidden { get; init; }

    [JsonPropertyName("dismember_cap")]
    public bool DismemberCap { get; init; }

    [JsonPropertyName("material")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? Material { get; init; }

    [JsonPropertyName("node_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? NodeMetadata { get; init; }
}

public sealed class GardenBakerNpcRigSpec
{
    [JsonPropertyName("npc_key")]
    public string NpcKey { get; init; } = "";

    [JsonPropertyName("output_path")]
    public string OutputPath { get; init; } = "";

    [JsonPropertyName("skeleton_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SkeletonPath { get; init; }

    [JsonPropertyName("race")]
    public string Race { get; init; } = "";

    [JsonPropertyName("female")]
    public bool Female { get; init; }

    [JsonPropertyName("scale")]
    public float Scale { get; init; } = 1.0f;

    [JsonPropertyName("overwrite")]
    public bool Overwrite { get; init; } = true;

    [JsonPropertyName("node_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? NodeMetadata { get; init; }

    [JsonPropertyName("skeleton_bones")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GardenBakerBoneSpec>? SkeletonBones { get; init; }

    [JsonPropertyName("parts")]
    public IReadOnlyList<GardenBakerNpcPartSpec> Parts { get; init; } = [];
}

public sealed class GardenBakerNpcRigBatchRequest
{
    [JsonPropertyName("radicle_lib_path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RadicleLibPath { get; init; }

    [JsonPropertyName("max_threads")]
    public int MaxThreads { get; init; }

    [JsonPropertyName("specs")]
    public IReadOnlyList<GardenBakerNpcRigSpec> Specs { get; init; } = [];
}

public sealed class GardenBakerNpcRigBatchResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("baked")]
    public int Baked { get; init; }

    [JsonPropertyName("skipped")]
    public int Skipped { get; init; }

    [JsonPropertyName("unbakeable")]
    public int Unbakeable { get; init; }

    [JsonPropertyName("shape_split_warnings")]
    public int ShapeSplitWarnings { get; init; }

    [JsonPropertyName("threads_used")]
    public int ThreadsUsed { get; init; }

    [JsonPropertyName("elapsed_ms")]
    public long ElapsedMs { get; init; }

    [JsonPropertyName("baked_keys")]
    public string[] BakedKeys { get; init; } = [];

    [JsonPropertyName("errors")]
    public string[] Errors { get; init; } = [];

    public string EffectiveError =>
        !string.IsNullOrEmpty(Error) ? Error
        : !string.IsNullOrEmpty(FirstError) ? FirstError
        : !string.IsNullOrEmpty(ErrorMessage) ? ErrorMessage
        : Errors.Length > 0 ? Errors[0]
        : "";

    public bool FailedAsAWhole(int exitCode, int queued) =>
        Errors.Length == 0
            ? exitCode != 0 || !Ok || EffectiveError.Length > 0
            : (exitCode != 0 || !Ok) && (long)Baked + Skipped + Unbakeable < queued;
}

public static class GardenBakerRigsHairInterop
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static GardenBakerProbeResult ProbeAvailability(string? projectPath = null) =>
        ProbeAvailability(projectPath, envOverride: null, baseDir: null, includeParentSearch: true);

    public static GardenBakerProbeResult ProbeAvailability(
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
        return GardenBakerRigsHairNative.ProbeWave3(resolved);
    }

    public static bool IsAvailable(string? projectPath = null) =>
        ProbeAvailability(projectPath).Available;

    public static string SerializeJson<T>(T request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return JsonSerializer.Serialize(request, JsonOptions);
    }

    public static string SerializeHairBakeRequest(GardenBakerHairBakeRequest request) => SerializeJson(request);

    public static string SerializeSkinTintBatchRequest(GardenBakerSkinTintBatchRequest request) => SerializeJson(request);

    public static string SerializeNpcRigBatchRequest(GardenBakerNpcRigBatchRequest request) => SerializeJson(request);

    public static (int ExitCode, GardenBakerHairBakeResult Result) BakeHairStrands(GardenBakerHairBakeRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeHairBakeV1, ParseHairBakeResult);

    public static (int ExitCode, GardenBakerSkinTintBatchResult Result) ExecuteSkinTintBatch(GardenBakerSkinTintBatchRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeSkinTintBatchV1, ParseSkinTintBatchResult);

    public static (int ExitCode, GardenBakerNpcRigBatchResult Result) BakeNpcRigsBatch(GardenBakerNpcRigBatchRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeNpcRigBatchV1, ParseNpcRigBatchResult);

    public static (int ExitCode, GardenBakerScalpCapResult Result) BuildHairScalpCap(GardenBakerScalpCapRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeHairScalpCapV1, ParseScalpCapResult);

    public static (int ExitCode, GardenBakerHairSkinProjectResult Result) ProjectHairSkin(GardenBakerHairSkinProjectRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeHairSkinProjectV1, ParseHairSkinProjectResult);

    public static (int ExitCode, GardenBakerSkinScatterResult Result) BakeSkinScatter(GardenBakerSkinScatterRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeSkinScatterV1, ParseSkinScatterResult);

    public static (int ExitCode, GardenBakerSkinWeldResult Result) WeldSkinScatter(GardenBakerSkinWeldRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeSkinWeldV1, ParseSkinWeldResult);

    public static (int ExitCode, GardenBakerClothBakeResult Result) BakeClothChains(GardenBakerClothBakeRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeClothBakeV1, ParseClothBakeResult);

    public static (int ExitCode, GardenBakerInjectRigTintsResult Result) InjectRigTintsTscn(GardenBakerInjectRigTintsRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokeInjectRigTintsV1, ParseInjectRigTintsResult);

    public static (int ExitCode, GardenBakerPackRigGpakResult Result) PackRigGpak(GardenBakerPackRigGpakRequest request) =>
        InvokeAndParse(request, GardenBakerRigsHairNative.InvokePackRigGpakV1, ParsePackRigGpakResult);

    public static GardenBakerHairBakeResult ParseHairBakeResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerHairBakeResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerSkinTintBatchResult ParseSkinTintBatchResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerSkinTintBatchResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerNpcRigBatchResult ParseNpcRigBatchResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerNpcRigBatchResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerScalpCapResult ParseScalpCapResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerScalpCapResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerHairSkinProjectResult ParseHairSkinProjectResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerHairSkinProjectResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerSkinScatterResult ParseSkinScatterResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerSkinScatterResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerSkinWeldResult ParseSkinWeldResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerSkinWeldResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerClothBakeResult ParseClothBakeResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerClothBakeResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerInjectRigTintsResult ParseInjectRigTintsResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerInjectRigTintsResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    public static GardenBakerPackRigGpakResult ParsePackRigGpakResult(string? json, int exitCode) =>
        DeserializeOrError(json, exitCode, msg => new GardenBakerPackRigGpakResult { Ok = exitCode == 0 && msg.Length == 0, Error = msg });

    private delegate int NativeInvoker(string requestJson, out string? responseJson);

    private static (int ExitCode, TResult Result) InvokeAndParse<TReq, TResult>(
        TReq request,
        NativeInvoker invoker,
        Func<string?, int, TResult> parser)
    {
        string json = SerializeJson(request);
        int rc = invoker(json, out string? response);
        return (rc, parser(response, rc));
    }

    private static T DeserializeOrError<T>(string? json, int exitCode, Func<string, T> fallback) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback(exitCode == 0
                ? $"garden_baker returned an empty {typeof(T).Name} JSON response."
                : $"garden_baker exited with code {exitCode}");
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? fallback($"Failed to deserialize garden_baker {typeof(T).Name} JSON response.");
    }
}
