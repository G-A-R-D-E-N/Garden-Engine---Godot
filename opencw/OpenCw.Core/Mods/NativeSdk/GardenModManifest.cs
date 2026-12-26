using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Core.Mods.NativeSdk;

public sealed record GardenModManifest(
    int SchemaVersion,
    string Id,
    string Name,
    string Version,
    string Author,
    string? MinEngineVersion,
    IReadOnlyList<string> Dependencies,
    string? EntryAssembly,
    IReadOnlyList<string> PapyrusScripts,
    IReadOnlyList<string> DataPatchDirs,
    IReadOnlyList<string> ReplacesF4sePlugins)
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "gardenmod.json";

    private static readonly Regex SemVerLikeRegex = new(
        @"^\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static GardenModManifest LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return LoadFromJson(File.ReadAllText(path));
    }

    public static bool TryLoadFromFile(string path, out GardenModManifest? manifest, out string? error)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            manifest = null;
            error = $"Manifest file not found: '{path}'.";
            return false;
        }

        try
        {
            manifest = LoadFromFile(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            manifest = null;
            error = ex.Message;
            return false;
        }
    }

    public static GardenModManifest LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Garden mod manifest JSON is empty.");
        var dto = JsonSerializer.Deserialize<ManifestDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("Garden mod manifest JSON deserialized to null.");

        var manifest = new GardenModManifest(
            SchemaVersion: dto.SchemaVersion,
            Id: dto.Id?.Trim() ?? string.Empty,
            Name: dto.Name?.Trim() ?? string.Empty,
            Version: dto.Version?.Trim() ?? string.Empty,
            Author: dto.Author?.Trim() ?? string.Empty,
            MinEngineVersion: string.IsNullOrWhiteSpace(dto.MinEngineVersion) ? null : dto.MinEngineVersion.Trim(),
            Dependencies: NormalizeList(dto.Dependencies),
            EntryAssembly: string.IsNullOrWhiteSpace(dto.EntryAssembly) ? null : dto.EntryAssembly.Trim(),
            PapyrusScripts: NormalizeList(dto.PapyrusScripts),
            DataPatchDirs: NormalizeList(dto.DataPatchDirs),
            ReplacesF4sePlugins: NormalizeList(dto.ReplacesF4sePlugins));

        var errors = Validate(manifest);
        if (errors.Count > 0)
            throw new InvalidDataException($"Invalid garden mod manifest: {string.Join(" ", errors)}");

        return manifest;
    }

    public static bool TryLoadFromJson(string json, out GardenModManifest? manifest, out string? error)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            manifest = null;
            error = "Manifest JSON is empty.";
            return false;
        }

        try
        {
            manifest = LoadFromJson(json);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            manifest = null;
            error = ex.Message;
            return false;
        }
    }

    public static IReadOnlyList<string> Validate(GardenModManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var errors = new List<string>();

        if (manifest.SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add(
                $"Unsupported schemaVersion {manifest.SchemaVersion}; expected {CurrentSchemaVersion}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Id))
            errors.Add("Required field 'id' is missing or empty.");

        if (string.IsNullOrWhiteSpace(manifest.Name))
            errors.Add("Required field 'name' is missing or empty.");

        if (string.IsNullOrWhiteSpace(manifest.Version))
        {
            errors.Add("Required field 'version' is missing or empty.");
        }
        else if (!IsValidSemVerLike(manifest.Version))
        {
            errors.Add($"Field 'version' value '{manifest.Version}' is not a valid semver-like version.");
        }

        if (!string.IsNullOrWhiteSpace(manifest.MinEngineVersion) &&
            !IsValidSemVerLike(manifest.MinEngineVersion))
        {
            errors.Add(
                $"Field 'minEngineVersion' value '{manifest.MinEngineVersion}' is not a valid semver-like version.");
        }

        if (manifest.Dependencies is not null)
        {
            foreach (var dep in manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep))
                {
                    errors.Add("Field 'dependencies' contains a blank entry.");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(manifest.Id) &&
                    dep.Trim().Equals(manifest.Id.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Mod '{manifest.Id}' cannot depend on itself.");
                }
            }
        }

        return errors;
    }

    public static bool IsValidSemVerLike(string? version) =>
        !string.IsNullOrWhiteSpace(version) && SemVerLikeRegex.IsMatch(version.Trim());

    private static IReadOnlyList<string> NormalizeList(List<string>? items)
    {
        if (items is null || items.Count == 0)
            return Array.Empty<string>();

        var result = new List<string>(items.Count);
        foreach (var item in items)
        {
            if (item is null) continue;
            result.Add(item.Trim());
        }

        return result;
    }

    private sealed class ManifestDto
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }

        [JsonPropertyName("author")]
        public string? Author { get; set; }

        [JsonPropertyName("minEngineVersion")]
        public string? MinEngineVersion { get; set; }

        [JsonPropertyName("dependencies")]
        public List<string>? Dependencies { get; set; }

        [JsonPropertyName("entryAssembly")]
        public string? EntryAssembly { get; set; }

        [JsonPropertyName("papyrusScripts")]
        public List<string>? PapyrusScripts { get; set; }

        [JsonPropertyName("dataPatchDirs")]
        public List<string>? DataPatchDirs { get; set; }

        [JsonPropertyName("replacesF4sePlugins")]
        public List<string>? ReplacesF4sePlugins { get; set; }
    }
}
