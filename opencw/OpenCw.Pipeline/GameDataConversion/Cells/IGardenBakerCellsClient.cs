using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion.Cells;

public readonly record struct CellBakerCallResult(int ExitCode, bool Ok, string RawJson, string Error);

public interface IGardenBakerCellsClient
{
    CellBakerCallResult CompileCellBatch(string requestJson);
    CellBakerCallResult EmitNavmeshTscn(string requestJson);
    CellBakerCallResult EmitExteriorStaticTscn(string requestJson);
    CellBakerCallResult ReadExteriorCellRefs(string requestJson);
    CellBakerCallResult SampleAmbientOcclusion(string requestJson);
    CellBakerCallResult RasterFarShadow(string requestJson);
}

public sealed class CellExtResourceSpec
{
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("path")] public string Path { get; init; } = "";
    [JsonPropertyName("id")] public string Id { get; init; } = "";
}

public sealed class CellSubResourceSpec
{
    [JsonPropertyName("type")] public string Type { get; init; } = "";
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("raw_block"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RawBlock { get; init; }
}

public sealed class CellBatchItemSpec
{
    [JsonPropertyName("stem")] public string Stem { get; init; } = "";
    [JsonPropertyName("root_name")] public string RootName { get; init; } = "Cell";
    [JsonPropertyName("root_type")] public string RootType { get; init; } = "Node3D";
    [JsonPropertyName("root_raw_lines"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RootRawLines { get; init; }
    [JsonPropertyName("ext_resources"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CellExtResourceSpec[]? ExtResources { get; init; }
    [JsonPropertyName("sub_resources"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CellSubResourceSpec[]? SubResources { get; init; }
    [JsonPropertyName("extra_sections"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? ExtraSections { get; init; }
}

public sealed class CellBatchCompileRequest
{
    [JsonPropertyName("cells")] public CellBatchItemSpec[] Cells { get; init; } = [];
}

public sealed class CellBatchCompiledItem
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("stem")] public string Stem { get; init; } = "";
    [JsonPropertyName("tscn")] public string Tscn { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
}

public sealed class CellBatchCompileResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("cell_count")] public int CellCount { get; init; }
    [JsonPropertyName("failed_count")] public int FailedCount { get; init; }
    [JsonPropertyName("cells")] public CellBatchCompiledItem[] Cells { get; init; } = [];
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    public string EffectiveError => CellBakerJson.PickError(FirstError, ErrorMessage, Error);
}

public sealed class NavmeshTscnResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("tscn")] public string Tscn { get; init; } = "";
    [JsonPropertyName("regions")] public int Regions { get; init; }
    [JsonPropertyName("door_regions")] public int DoorRegions { get; init; }
    [JsonPropertyName("links")] public int Links { get; init; }
    [JsonPropertyName("skipped_triangles")] public int SkippedTriangles { get; init; }
    [JsonPropertyName("skipped_links")] public int SkippedLinks { get; init; }
    [JsonPropertyName("skipped_links_by_mesh")] public int[] SkippedLinksByMesh { get; init; } = [];
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    public string EffectiveError => CellBakerJson.PickError(FirstError, ErrorMessage, Error);
}

public sealed class ExteriorStaticTscnResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("tscn")] public string Tscn { get; init; } = "";
    [JsonPropertyName("placed_count")] public long PlacedCount { get; init; }
    [JsonPropertyName("ext_resource_count")] public long ExtResourceCount { get; init; }
    [JsonPropertyName("skipped")] public Dictionary<string, int> Skipped { get; init; } = [];
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    public string EffectiveError => CellBakerJson.PickError(FirstError, ErrorMessage, Error);
}

public sealed class ExteriorCellRefItem
{
    [JsonPropertyName("key")] public string Key { get; init; } = "";
    [JsonPropertyName("base_key")] public string BaseKey { get; init; } = "";
    [JsonPropertyName("record_type")] public string RecordType { get; init; } = "";
    [JsonPropertyName("model_path")] public string ModelPath { get; init; } = "";
    [JsonPropertyName("position")] public float[] Position { get; init; } = [];
    [JsonPropertyName("rotation")] public float[] Rotation { get; init; } = [];
    [JsonPropertyName("scale")] public float Scale { get; init; } = 1f;
    [JsonPropertyName("persistent")] public bool Persistent { get; init; }
    [JsonPropertyName("initially_disabled")] public bool InitiallyDisabled { get; init; }
}

public sealed class ExteriorCellRefsResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("found")] public bool Found { get; init; }
    [JsonPropertyName("cell_key")] public string CellKey { get; init; } = "";
    [JsonPropertyName("refs")] public ExteriorCellRefItem[] Refs { get; init; } = [];
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    public string EffectiveError => CellBakerJson.PickError(FirstError, ErrorMessage, Error);
}

public sealed class AmbientOcclusionResult
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("values")] public double[] Values { get; init; } = [];
    [JsonPropertyName("flags")] public string Flags { get; init; } = "";
    [JsonPropertyName("counts")] public int[] Counts { get; init; } = [];
    [JsonPropertyName("first_error")] public string FirstError { get; init; } = "";
    [JsonPropertyName("error_message")] public string ErrorMessage { get; init; } = "";
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    public string EffectiveError => CellBakerJson.PickError(FirstError, ErrorMessage, Error);
}

public static class CellBakerJson
{
    public static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };
    public static readonly JsonSerializerOptions WriteOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string Serialize<T>(T payload) => JsonSerializer.Serialize(payload, WriteOptions);
    public static CellBatchCompileResult ParseCellBatch(CellBakerCallResult call) => Parse(call, msg => new CellBatchCompileResult { Ok = false, FirstError = msg });
    public static NavmeshTscnResult ParseNavmesh(CellBakerCallResult call) => Parse(call, msg => new NavmeshTscnResult { Ok = false, FirstError = msg });
    public static ExteriorStaticTscnResult ParseExteriorStatic(CellBakerCallResult call) => Parse(call, msg => new ExteriorStaticTscnResult { Ok = false, FirstError = msg });
    public static ExteriorCellRefsResult ParseExteriorRefs(CellBakerCallResult call) => Parse(call, msg => new ExteriorCellRefsResult { Ok = false, FirstError = msg });
    public static AmbientOcclusionResult ParseAmbientOcclusion(CellBakerCallResult call) => Parse(call, msg => new AmbientOcclusionResult { Ok = false, FirstError = msg });

    internal static string PickError(string firstError, string errorMessage, string error) =>
        !string.IsNullOrEmpty(firstError) ? firstError : !string.IsNullOrEmpty(errorMessage) ? errorMessage : error;

    private static T Parse<T>(CellBakerCallResult call, Func<string, T> fallback) where T : class
    {
        if (string.IsNullOrWhiteSpace(call.RawJson))
            return fallback(!string.IsNullOrEmpty(call.Error) ? call.Error : $"garden_baker returned empty JSON (exit {call.ExitCode})");
        try { return JsonSerializer.Deserialize<T>(call.RawJson, ReadOptions) ?? fallback($"Failed to deserialize {typeof(T).Name} JSON response."); }
        catch (JsonException ex) { return fallback($"Invalid {typeof(T).Name} JSON response: {ex.Message}"); }
    }
}
