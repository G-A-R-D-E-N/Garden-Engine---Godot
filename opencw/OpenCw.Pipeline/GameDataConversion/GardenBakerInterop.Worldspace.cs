using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class GardenBakerWorldspaceInterop
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed class GenericWireResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }

        [JsonPropertyName("first_error")]
        public string FirstError { get; init; } = "";

        [JsonPropertyName("error_message")]
        public string ErrorMessage { get; init; } = "";

        [JsonPropertyName("error")]
        public string Error { get; init; } = "";

        public string EffectiveError =>
            !string.IsNullOrEmpty(FirstError) ? FirstError
            : !string.IsNullOrEmpty(ErrorMessage) ? ErrorMessage
            : Error;
    }

    private sealed class BatchWireError
    {
        [JsonPropertyName("stem")]
        public string Stem { get; init; } = "";

        [JsonPropertyName("error")]
        public string Error { get; init; } = "";
    }

    private sealed class BatchWireResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }

        [JsonPropertyName("compiled")]
        public int Compiled { get; init; }

        [JsonPropertyName("skipped")]
        public int Skipped { get; init; }

        [JsonPropertyName("failed")]
        public int Failed { get; init; }

        [JsonPropertyName("threads_used")]
        public int ThreadsUsed { get; init; }

        [JsonPropertyName("elapsed_ms")]
        public long ElapsedMs { get; init; }

        [JsonPropertyName("compiled_stems")]
        public string[] CompiledStems { get; init; } = [];

        [JsonPropertyName("errors")]
        public BatchWireError[] Errors { get; init; } = [];

        [JsonPropertyName("first_error")]
        public string FirstError { get; init; } = "";

        [JsonPropertyName("error_message")]
        public string ErrorMessage { get; init; } = "";

        [JsonPropertyName("error")]
        public string Error { get; init; } = "";

        public string EffectiveError =>
            !string.IsNullOrEmpty(FirstError) ? FirstError
            : !string.IsNullOrEmpty(ErrorMessage) ? ErrorMessage
            : !string.IsNullOrEmpty(Error) ? Error
            : Errors.Length > 0 ? Errors[0].Error
            : "";
    }

    private sealed class WaterFftWireResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }

        [JsonPropertyName("op")]
        public string Op { get; init; } = "";

        [JsonPropertyName("width")]
        public int Width { get; init; }

        [JsonPropertyName("height")]
        public int Height { get; init; }

        [JsonPropertyName("scale")]
        public double Scale { get; init; }

        [JsonPropertyName("reference_offset")]
        public double ReferenceOffset { get; init; }

        [JsonPropertyName("slope_residual")]
        public double SlopeResidual { get; init; }

        [JsonPropertyName("output_format")]
        public int OutputFormat { get; init; }

        [JsonPropertyName("bytes")]
        public string Bytes { get; init; } = "";

        [JsonPropertyName("re")]
        public double[] Re { get; init; } = [];

        [JsonPropertyName("im")]
        public double[] Im { get; init; } = [];

        [JsonPropertyName("error")]
        public string Error { get; init; } = "";

        [JsonPropertyName("error_message")]
        public string ErrorMessage { get; init; } = "";
    }

    private sealed class SceneryWireResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; init; }

        [JsonPropertyName("op")]
        public string Op { get; init; } = "";

        [JsonPropertyName("version")]
        public int Version { get; init; }

        [JsonPropertyName("error_value")]
        public double? ErrorValue { get; init; }

        [JsonPropertyName("is_infinite")]
        public bool IsInfinite { get; init; }

        [JsonPropertyName("columns")]
        public int Columns { get; init; }

        [JsonPropertyName("rows")]
        public int Rows { get; init; }

        [JsonPropertyName("mask")]
        public string Mask { get; init; } = "";

        [JsonPropertyName("error")]
        public string Error { get; init; } = "";

        [JsonPropertyName("error_message")]
        public string ErrorMessage { get; init; } = "";
    }

    public static GardenBakerProbeResult ProbeWorldspaceAvailability(string? projectPath = null)
    {
        string? resolved = GardenBakerInterop.ResolveLibraryPath(projectPath: projectPath);
        if (string.IsNullOrWhiteSpace(resolved))
            return new GardenBakerProbeResult(false, null, 0, $"{GardenBakerInterop.LibraryFileName} was not found");
        return GardenBakerNativeWorldspace.ProbeWorldspaceExports(resolved);
    }

    public static bool IsWorldspaceAvailable(string? projectPath = null) =>
        ProbeWorldspaceAvailability(projectPath).Available;

    public static IGardenBakerWorldClient CreateClient(string libraryPath) =>
        new GardenBakerWorldspaceClient(libraryPath);

    private static (bool Invoked, int ExitCode, string? Json) Invoke(string libraryPath, string exportName, string requestJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestJson);
        GardenBakerInterop.SetLibraryPath(libraryPath);
        GardenBakerNative.EnsureResolver();
        bool invoked = GardenBakerNativeWorldspace.TryInvoke(libraryPath, exportName, requestJson, out var result);
        return (invoked, result.ExitCode, result.Json);
    }

    private sealed class GardenBakerWorldspaceClient(string libraryPath) : IGardenBakerWorldClient
    {
        public WorldBakerJsonResponse BakeTerrainLod(string requestJson) => CallJson(WorldBakerExports.TerrainLodBake, requestJson);
        public WorldBakerJsonResponse BakeWorldspace(string requestJson) => CallJson(WorldBakerExports.WorldspaceBake, requestJson);
        public WorldBakerJsonResponse BakeHlod(string requestJson) => CallJson(WorldBakerExports.HlodBake, requestJson);
        public WorldBakerJsonResponse BakeImpostor(string requestJson) => CallJson(WorldBakerExports.ImpostorBake, requestJson);
        public WorldBakerJsonResponse BakeProxy(string requestJson) => CallJson(WorldBakerExports.ProxyBake, requestJson);
        public WorldBakerJsonResponse BakeDetailMask(string requestJson) => CallJson(WorldBakerExports.DetailMaskBake, requestJson);
        public WorldBakerJsonResponse BakeCubemapSun(string requestJson) => CallJson(WorldBakerExports.CubemapSunBake, requestJson);

        public WorldBakerBatchResponse WriteWorldspaceBatch(WorldBakerBatchRequest request)
        {
            string json = JsonSerializer.Serialize(request);
            var (invoked, rc, raw) = Invoke(libraryPath, WorldBakerExports.WorldspaceBatch, json);
            if (!invoked)
                return new WorldBakerBatchResponse { Ok = false, Error = $"Missing export {WorldBakerExports.WorldspaceBatch}." };
            var parsed = Deserialize<BatchWireResult>(raw);
            if (parsed == null)
                return new WorldBakerBatchResponse { Ok = false, Error = $"Invalid batch response (exit {rc})." };
            return new WorldBakerBatchResponse
            {
                Ok = parsed.Ok && rc == 0,
                Compiled = parsed.Compiled,
                Skipped = parsed.Skipped,
                Failed = parsed.Failed,
                ThreadsUsed = parsed.ThreadsUsed,
                ElapsedMs = parsed.ElapsedMs,
                CompiledStems = parsed.CompiledStems,
                Errors = parsed.Errors.Select(e => new WorldBakerBatchError(e.Stem, e.Error)).ToArray(),
                Error = parsed.EffectiveError,
            };
        }

        public SceneryGeometryResponse RunSceneryGeometry(string requestJson)
        {
            var (invoked, rc, raw) = Invoke(libraryPath, WorldBakerExports.SceneryGeometry, requestJson);
            if (!invoked)
                return new SceneryGeometryResponse { Ok = false, Error = $"Missing export {WorldBakerExports.SceneryGeometry}." };
            var parsed = Deserialize<SceneryWireResult>(raw);
            if (parsed == null)
                return new SceneryGeometryResponse { Ok = false, RawJson = raw ?? "", Error = $"Invalid scenery response (exit {rc})." };
            return new SceneryGeometryResponse
            {
                Ok = parsed.Ok && rc == 0,
                Op = parsed.Op,
                Version = parsed.Version,
                ErrorValue = parsed.ErrorValue,
                IsInfinite = parsed.IsInfinite,
                Columns = parsed.Columns,
                Rows = parsed.Rows,
                MaskBase64 = parsed.Mask,
                RawJson = raw ?? "",
                Error = !string.IsNullOrEmpty(parsed.Error) ? parsed.Error : parsed.ErrorMessage,
            };
        }

        public WaterFftCpuResponse RunWaterFftCpu(string requestJson)
        {
            var (invoked, rc, raw) = Invoke(libraryPath, WorldBakerExports.WaterFftCpu, requestJson);
            if (!invoked)
                return new WaterFftCpuResponse { Ok = false, Error = $"Missing export {WorldBakerExports.WaterFftCpu}." };
            var parsed = Deserialize<WaterFftWireResult>(raw);
            if (parsed == null)
                return new WaterFftCpuResponse { Ok = false, Error = $"Invalid FFT response (exit {rc})." };
            return new WaterFftCpuResponse
            {
                Ok = parsed.Ok && rc == 0,
                Op = parsed.Op,
                Width = parsed.Width,
                Height = parsed.Height,
                Scale = parsed.Scale,
                ReferenceOffset = parsed.ReferenceOffset,
                SlopeResidual = parsed.SlopeResidual,
                OutputFormat = parsed.OutputFormat,
                BytesBase64 = parsed.Bytes,
                Re = parsed.Re,
                Im = parsed.Im,
                Error = !string.IsNullOrEmpty(parsed.Error) ? parsed.Error : parsed.ErrorMessage,
            };
        }

        private WorldBakerJsonResponse CallJson(string exportName, string requestJson)
        {
            var (invoked, rc, raw) = Invoke(libraryPath, exportName, requestJson);
            if (!invoked)
                return WorldBakerJsonResponse.Failure($"Missing export {exportName}.");
            var parsed = Deserialize<GenericWireResult>(raw);
            if (parsed == null)
                return WorldBakerJsonResponse.Failure($"Invalid response from {exportName} (exit {rc}).", raw ?? "");
            return parsed.Ok && rc == 0
                ? WorldBakerJsonResponse.Success(raw ?? "{}")
                : WorldBakerJsonResponse.Failure(parsed.EffectiveError, raw ?? "");
        }
    }

    private static T? Deserialize<T>(string? raw) where T : class
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try { return JsonSerializer.Deserialize<T>(raw, JsonOptions); }
        catch (JsonException) { return null; }
    }
}
