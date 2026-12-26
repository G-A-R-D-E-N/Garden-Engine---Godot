using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCommonwealth.Services.Hlod;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed class HlodBakerRequest
{
    [JsonPropertyName("op")]
    public string Op { get; init; } = WorldBakerExports.OpHlodLayersBatch;

    [JsonPropertyName("worldspace_form_key")]
    public string WorldspaceFormKey { get; init; } = "";

    [JsonPropertyName("meshes_dir")]
    public string MeshesDir { get; init; } = "";

    [JsonPropertyName("out_dir")]
    public string OutDir { get; init; } = "";

    [JsonPropertyName("build_options")]
    public string BuildOptions { get; init; } = "";

    [JsonPropertyName("texture_size")]
    public int TextureSize { get; init; } = HlodConstants.TextureLayerSize;

    [JsonPropertyName("full_texture_size")]
    public int FullTextureSize { get; init; } = HlodConstants.FullTextureLayerSize;

    [JsonPropertyName("tau")]
    public double Tau { get; init; } = HlodConstants.DefaultTau;

    [JsonPropertyName("tau_cull")]
    public double TauCull { get; init; } = HlodConstants.DefaultTauCull;

    [JsonPropertyName("bake_ao")]
    public bool BakeAo { get; init; } = true;

    [JsonPropertyName("proxy")]
    public bool Proxy { get; init; }

    [JsonPropertyName("shells")]
    public bool Shells { get; init; } = true;

    [JsonPropertyName("visible_when_distant_only")]
    public bool VisibleWhenDistantOnly { get; init; }

    [JsonPropertyName("payload_json")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PayloadJson { get; init; }
}

public sealed class ImpostorBakePayload
{
    [JsonPropertyName("model_path")]
    public string ModelPath { get; init; } = "";

    [JsonPropertyName("size")]
    public int Size { get; init; } = HlodConstants.TextureLayerSize;

    [JsonPropertyName("octahedral")]
    public bool Octahedral { get; init; }

    [JsonPropertyName("source")]
    public Dictionary<string, object?> Source { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("views")]
    public Dictionary<string, object?>[] Views { get; init; } = [];

    [JsonPropertyName("settings")]
    public Dictionary<string, object?> Settings { get; init; } = new(StringComparer.Ordinal);
}

public sealed class ProxyBakePayload
{
    [JsonPropertyName("model_path")]
    public string ModelPath { get; init; } = "";

    [JsonPropertyName("source")]
    public Dictionary<string, object?> Source { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("mesh")]
    public Dictionary<string, object?> Mesh { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("settings")]
    public Dictionary<string, object?> Settings { get; init; } = new(StringComparer.Ordinal);
}

public sealed class DetailMaskBakePayload
{
    [JsonPropertyName("grid_x")]
    public int GridX { get; init; }

    [JsonPropertyName("grid_y")]
    public int GridY { get; init; }

    [JsonPropertyName("size")]
    public int Size { get; init; } = 129;

    [JsonPropertyName("footprints")]
    public Dictionary<string, object?>[] Footprints { get; init; } = [];

    [JsonPropertyName("heights")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Heights { get; init; }
}

public sealed class CubemapSunBakePayload
{
    [JsonPropertyName("op")]
    public string Op { get; init; } = WorldBakerExports.OpMediaCubemapLayer;

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("chain")]
    public bool Chain { get; init; }

    [JsonPropertyName("params")]
    public Dictionary<string, object?> Params { get; init; } = new(StringComparer.Ordinal);
}

public sealed class SceneryGeometryPayload
{
    [JsonPropertyName("op")]
    public string Op { get; init; } = WorldBakerExports.OpSceneryDecimate;

    [JsonPropertyName("mesh")]
    public Dictionary<string, object?> Mesh { get; init; } = new(StringComparer.Ordinal);

    [JsonPropertyName("settings")]
    public Dictionary<string, object?> Settings { get; init; } = new(StringComparer.Ordinal);
}

public sealed record HlodBakeOutcome(bool Ok, string StoreDir, string MissingModelsPath, string ResponseJson, string Error);

public static class WorldspaceHlodBuilder
{
    public const string MissingModelsFile = HlodSpecPrep.MissingModelsFile;

    public static HlodBakerRequest BuildHlodRequest(
        FormKey worldspaceKey,
        string meshesDir,
        string wsDirAbs,
        HlodBuildOptionsSpec optionsSpec)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meshesDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(wsDirAbs);
        ArgumentNullException.ThrowIfNull(optionsSpec);
        return new HlodBakerRequest
        {
            Op = WorldBakerExports.OpHlodLayersBatch,
            WorldspaceFormKey = worldspaceKey.ToString(),
            MeshesDir = Path.TrimEndingDirectorySeparator(meshesDir),
            OutDir = Path.Combine(wsDirAbs, HlodStore.DirName),
            BuildOptions = HlodSpecPrep.FormatBuildOptions(optionsSpec),
            TextureSize = optionsSpec.TextureSize,
            FullTextureSize = optionsSpec.FullTextureSize,
            BakeAo = optionsSpec.BakeAo,
            Proxy = optionsSpec.Proxy,
            Shells = optionsSpec.Shells,
        };
    }

    public static HlodBakeOutcome BakeHlod(
        IGardenBakerWorldClient client,
        HlodBakerRequest request,
        IEnumerable<string>? missingModels = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        EnsureHlodDir(request.OutDir);
        string missingPath = WriteMissingModels(request.OutDir, missingModels ?? []);
        var response = client.BakeHlod(JsonSerializer.Serialize(request));
        return new HlodBakeOutcome(response.Ok, request.OutDir, missingPath, response.RawJson, response.Error);
    }

    public static WorldBakerJsonResponse BakeImpostor(IGardenBakerWorldClient client, ImpostorBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        return client.BakeImpostor(JsonSerializer.Serialize(payload));
    }

    public static WorldBakerJsonResponse BakeProxy(IGardenBakerWorldClient client, ProxyBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        return client.BakeProxy(JsonSerializer.Serialize(payload));
    }

    public static WorldBakerJsonResponse BakeDetailMask(IGardenBakerWorldClient client, DetailMaskBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        return client.BakeDetailMask(JsonSerializer.Serialize(payload));
    }

    public static WorldBakerJsonResponse BakeCubemapLayer(IGardenBakerWorldClient client, CubemapSunBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        var normalized = NormalizeMediaOp(payload, WorldBakerExports.OpMediaCubemapLayer);
        return client.BakeCubemapSun(JsonSerializer.Serialize(normalized));
    }

    public static WorldBakerJsonResponse BakeCubemapAtlasLayer(IGardenBakerWorldClient client, CubemapSunBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        var normalized = NormalizeMediaOp(payload, WorldBakerExports.OpMediaCubemapAtlasLayer);
        return client.BakeCubemapSun(JsonSerializer.Serialize(normalized));
    }

    public static WorldBakerJsonResponse BakeSunCookie(IGardenBakerWorldClient client, CubemapSunBakePayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        var normalized = NormalizeMediaOp(payload, WorldBakerExports.OpMediaSunCookie);
        return client.BakeCubemapSun(JsonSerializer.Serialize(normalized));
    }

    public static SceneryGeometryResponse RunSceneryGeometry(IGardenBakerWorldClient client, SceneryGeometryPayload payload)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(payload);
        return client.RunSceneryGeometry(JsonSerializer.Serialize(payload));
    }

    public static string EnsureHlodDir(string storeDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeDir);
        Directory.CreateDirectory(storeDir);
        string gdignore = Path.Combine(storeDir, ".gdignore");
        if (!File.Exists(gdignore))
            File.WriteAllText(gdignore, "");
        return storeDir;
    }

    public static string WriteMissingModels(string storeDir, IEnumerable<string> missingModels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeDir);
        ArgumentNullException.ThrowIfNull(missingModels);
        EnsureHlodDir(storeDir);
        string path = Path.Combine(storeDir, MissingModelsFile);
        string text = HlodSpecPrep.FormatMissingModels(missingModels);
        ProcessTemp.WriteThenMove(path, tmp => File.WriteAllText(tmp, text));
        return path;
    }

    private static CubemapSunBakePayload NormalizeMediaOp(CubemapSunBakePayload payload, string expectedOp) =>
        string.Equals(payload.Op, expectedOp, StringComparison.Ordinal)
            ? payload
            : new CubemapSunBakePayload
            {
                Op = expectedOp,
                Width = payload.Width,
                Height = payload.Height,
                Chain = payload.Chain,
                Params = payload.Params,
            };
}
