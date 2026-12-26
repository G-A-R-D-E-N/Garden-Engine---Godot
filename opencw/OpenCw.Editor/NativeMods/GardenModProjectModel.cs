using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Editor.NativeMods;

public enum GardenModTemplate
{
    BlankMod,
    GameplayCSharpMod,
    GodotSceneAssetMod,
    OpenPbrMaterialPack,
    DataPatcherMod,
    QuestAndScriptMod,
}

public static class GardenModTemplateExtensions
{
    public static string DisplayName(this GardenModTemplate template)
    {
        if (template == GardenModTemplate.BlankMod) return "Blank Mod";
        if (template == GardenModTemplate.GameplayCSharpMod) return "Gameplay C# Mod";
        if (template == GardenModTemplate.GodotSceneAssetMod) return "Godot Scene & Asset Mod";
        if (template == GardenModTemplate.OpenPbrMaterialPack) return "OpenPBR Material Pack";
        if (template == GardenModTemplate.DataPatcherMod) return "Data Patcher Mod";
        if (template == GardenModTemplate.QuestAndScriptMod) return "Quest & Script Mod";
        return template.ToString();
    }

    public static string Description(this GardenModTemplate template)
    {
        if (template == GardenModTemplate.BlankMod) return "A clean starting point with gardenmod.json, standard folders, and a README.";
        if (template == GardenModTemplate.GameplayCSharpMod) return "Adds a ready-to-build .NET C# project and starter entry class for custom gameplay systems.";
        if (template == GardenModTemplate.GodotSceneAssetMod) return "Includes a starter Godot 3D scene (.tscn) ready for live editing in the viewport.";
        if (template == GardenModTemplate.OpenPbrMaterialPack) return "Sets up a PBR material resource (.tres) and shader folder for look-dev and surface packs.";
        if (template == GardenModTemplate.DataPatcherMod) return "Creates a JSON patch directory for non-destructive record tweaks and balance overrides.";
        if (template == GardenModTemplate.QuestAndScriptMod) return "Pre-wires a Papyrus script folder and quest notes JSON for narrative and scripting mods.";
        return "Native Garden mod template.";
    }
}

public sealed class GardenModManifestDto
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "gardenmod.json";

    private static readonly Regex SemVerLikeRegex = new(
        @"^\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ModIdRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "0.1.0";

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("minEngineVersion")]
    public string? MinEngineVersion { get; set; }

    [JsonPropertyName("dependencies")]
    public List<string> Dependencies { get; set; } = [];

    [JsonPropertyName("entryAssembly")]
    public string? EntryAssembly { get; set; }

    [JsonPropertyName("papyrusScripts")]
    public List<string> PapyrusScripts { get; set; } = [];

    [JsonPropertyName("dataPatchDirs")]
    public List<string> DataPatchDirs { get; set; } = [];

    [JsonPropertyName("replacesF4sePlugins")]
    public List<string> ReplacesF4sePlugins { get; set; } = [];

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (SchemaVersion != CurrentSchemaVersion)
        {
            errors.Add($"Unsupported schemaVersion {SchemaVersion}; expected {CurrentSchemaVersion}.");
        }

        string trimmedId = Id?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedId))
        {
            errors.Add("Required field 'id' is missing or empty.");
        }
        else if (!IsValidModId(trimmedId))
        {
            errors.Add($"Field 'id' value '{trimmedId}' may only contain letters, digits, dots, underscores, and hyphens.");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Required field 'name' is missing or empty.");
        }

        if (string.IsNullOrWhiteSpace(Version))
        {
            errors.Add("Required field 'version' is missing or empty.");
        }
        else if (!IsValidSemVerLike(Version))
        {
            errors.Add($"Field 'version' value '{Version}' is not a valid semver-like version.");
        }

        if (!string.IsNullOrWhiteSpace(MinEngineVersion) && !IsValidSemVerLike(MinEngineVersion))
        {
            errors.Add($"Field 'minEngineVersion' value '{MinEngineVersion}' is not a valid semver-like version.");
        }

        if (Dependencies is not null)
        {
            foreach (var dep in Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep))
                {
                    errors.Add("Field 'dependencies' contains a blank entry.");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(trimmedId) &&
                    dep.Trim().Equals(trimmedId, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Mod '{trimmedId}' cannot depend on itself.");
                }
            }
        }

        return errors;
    }

    public static bool IsValidSemVerLike(string? version) =>
        !string.IsNullOrWhiteSpace(version) && SemVerLikeRegex.IsMatch(version.Trim());

    public static bool IsValidModId(string? id) =>
        !string.IsNullOrWhiteSpace(id) &&
        !id.Contains("..", StringComparison.Ordinal) &&
        ModIdRegex.IsMatch(id.Trim());

    public string ToJson()
    {
        var normalized = new GardenModManifestDto
        {
            SchemaVersion = SchemaVersion,
            Id = Id?.Trim() ?? string.Empty,
            Name = Name?.Trim() ?? string.Empty,
            Version = Version?.Trim() ?? string.Empty,
            Author = Author?.Trim() ?? string.Empty,
            MinEngineVersion = string.IsNullOrWhiteSpace(MinEngineVersion) ? null : MinEngineVersion.Trim(),
            Dependencies = NormalizeList(Dependencies),
            EntryAssembly = string.IsNullOrWhiteSpace(EntryAssembly) ? null : EntryAssembly.Trim(),
            PapyrusScripts = NormalizeList(PapyrusScripts),
            DataPatchDirs = NormalizeList(DataPatchDirs),
            ReplacesF4sePlugins = NormalizeList(ReplacesF4sePlugins),
        };

        return JsonSerializer.Serialize(normalized, JsonOptions);
    }

    public static GardenModManifestDto FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var dto = JsonSerializer.Deserialize<GardenModManifestDto>(json, JsonOptions)
                  ?? throw new InvalidDataException("gardenmod.json deserialized to null.");

        dto.Id = dto.Id?.Trim() ?? string.Empty;
        dto.Name = dto.Name?.Trim() ?? string.Empty;
        dto.Version = dto.Version?.Trim() ?? string.Empty;
        dto.Author = dto.Author?.Trim() ?? string.Empty;
        dto.MinEngineVersion = string.IsNullOrWhiteSpace(dto.MinEngineVersion) ? null : dto.MinEngineVersion.Trim();
        dto.EntryAssembly = string.IsNullOrWhiteSpace(dto.EntryAssembly) ? null : dto.EntryAssembly.Trim();
        dto.Dependencies = NormalizeList(dto.Dependencies);
        dto.PapyrusScripts = NormalizeList(dto.PapyrusScripts);
        dto.DataPatchDirs = NormalizeList(dto.DataPatchDirs);
        dto.ReplacesF4sePlugins = NormalizeList(dto.ReplacesF4sePlugins);

        return dto;
    }

    public static bool TryFromJson(string json, out GardenModManifestDto? manifest, out string? error)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            manifest = null;
            error = "Manifest JSON is empty.";
            return false;
        }

        try
        {
            manifest = FromJson(json);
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

    private static List<string> NormalizeList(List<string>? items)
    {
        if (items is null || items.Count == 0)
            return [];

        var result = new List<string>(items.Count);
        foreach (var item in items)
        {
            if (item is not null)
                result.Add(item.Trim());
        }

        return result;
    }
}

public sealed record GardenModSummary(
    string ModId,
    string Name,
    string Version,
    string Author,
    string RootDirectory,
    string ManifestPath,
    bool IsValid,
    int FileCount,
    IReadOnlyList<string> ValidationErrors);

public sealed class GardenModProjectModel
{
    private static readonly HashSet<string> TrackedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tscn", ".scn",
        ".tres", ".res",
        ".gdshader", ".shader",
        ".cs", ".csproj",
        ".json",
        ".psc", ".pex",
        ".esp", ".esl", ".esm",
        ".md", ".txt",
    };

    private static readonly HashSet<string> IgnoredDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".godot", "bin", "obj",
    };

    public string RootDirectory { get; }
    public string ManifestPath { get; }
    public GardenModManifestDto Manifest { get; set; }
    public IReadOnlyList<NativeModAssetEntry> Files { get; private set; }

    public GardenModProjectModel(
        string rootDirectory,
        GardenModManifestDto manifest,
        IReadOnlyList<NativeModAssetEntry>? files = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(manifest);

        RootDirectory = Path.GetFullPath(rootDirectory);
        ManifestPath = Path.Combine(RootDirectory, GardenModManifestDto.DefaultFileName);
        Manifest = manifest;
        Files = files ?? ScanFiles(RootDirectory);
    }

    public static GardenModProjectModel CreateFromTemplate(
        string parentDir,
        string modId,
        string modName,
        string author,
        GardenModTemplate template)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDir);

        string safeId = (modId ?? string.Empty).Trim();
        if (!GardenModManifestDto.IsValidModId(safeId))
        {
            throw new ArgumentException(
                $"Invalid mod ID '{modId}'. Use letters, digits, dots, underscores, or hyphens with no path separators.",
                nameof(modId));
        }

        string safeName = string.IsNullOrWhiteSpace(modName) ? safeId : modName.Trim();
        string safeAuthor = string.IsNullOrWhiteSpace(author) ? "Unknown" : author.Trim();

        string parentFull = Path.GetFullPath(parentDir);
        string modRoot = Path.GetFullPath(Path.Combine(parentFull, safeId));
        EnsurePathWithinRoot(parentFull, modRoot);

        Directory.CreateDirectory(modRoot);
        Directory.CreateDirectory(Path.Combine(modRoot, "scenes"));
        Directory.CreateDirectory(Path.Combine(modRoot, "materials"));
        Directory.CreateDirectory(Path.Combine(modRoot, "patches"));
        Directory.CreateDirectory(Path.Combine(modRoot, "Scripts"));

        string assemblyBaseName = ToIdentifier(safeId);

        var manifest = new GardenModManifestDto
        {
            SchemaVersion = GardenModManifestDto.CurrentSchemaVersion,
            Id = safeId,
            Name = safeName,
            Version = "0.1.0",
            Author = safeAuthor,
            MinEngineVersion = "0.9.0",
            Dependencies = [],
            EntryAssembly = template == GardenModTemplate.GameplayCSharpMod ? $"{assemblyBaseName}.dll" : null,
            PapyrusScripts = template == GardenModTemplate.QuestAndScriptMod
                ? ["Scripts/StarterQuestScript.psc"]
                : [],
            DataPatchDirs = template is GardenModTemplate.DataPatcherMod or GardenModTemplate.QuestAndScriptMod
                ? ["patches"]
                : [],
            ReplacesF4sePlugins = [],
        };

        var errors = manifest.Validate();
        if (errors.Count > 0)
            throw new InvalidOperationException($"Cannot scaffold invalid mod manifest: {string.Join(" ", errors)}");

        WriteTemplateFiles(modRoot, safeId, safeName, assemblyBaseName, template);

        var project = new GardenModProjectModel(modRoot, manifest, files: []);
        project.SaveManifest();
        project.RefreshFiles();
        return project;
    }

    public static GardenModProjectModel LoadFromDirectory(string modRootDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRootDir);

        string fullRoot = Path.GetFullPath(modRootDir);
        if (!Directory.Exists(fullRoot))
            throw new DirectoryNotFoundException($"Garden mod directory not found: '{fullRoot}'.");

        string manifestPath = Path.Combine(fullRoot, GardenModManifestDto.DefaultFileName);
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Manifest '{GardenModManifestDto.DefaultFileName}' not found in '{fullRoot}'.", manifestPath);

        string json = File.ReadAllText(manifestPath);
        var manifest = GardenModManifestDto.FromJson(json);
        var files = ScanFiles(fullRoot);
        return new GardenModProjectModel(fullRoot, manifest, files);
    }

    public void SaveManifest()
    {
        Directory.CreateDirectory(RootDirectory);

        string json = Manifest.ToJson();
        string tempPath = Path.Combine(
            RootDirectory,
            $".{GardenModManifestDto.DefaultFileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ManifestPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    public void RefreshFiles()
    {
        Files = ScanFiles(RootDirectory);
    }

    public static IReadOnlyList<GardenModSummary> DiscoverMods(string modsRootDir)
    {
        if (string.IsNullOrWhiteSpace(modsRootDir))
            return [];

        string fullRoot = Path.GetFullPath(modsRootDir);
        if (!Directory.Exists(fullRoot))
            return [];

        var results = new List<GardenModSummary>();
        foreach (string dir in Directory.EnumerateDirectories(fullRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string manifestPath = Path.Combine(dir, GardenModManifestDto.DefaultFileName);
            if (!File.Exists(manifestPath))
                continue;

            int fileCount = ScanFiles(dir).Count;
            string folderName = Path.GetFileName(dir);

            try
            {
                string json = File.ReadAllText(manifestPath);
                if (GardenModManifestDto.TryFromJson(json, out var dto, out var parseError) && dto is not null)
                {
                    var errors = dto.Validate();
                    results.Add(new GardenModSummary(
                        ModId: string.IsNullOrWhiteSpace(dto.Id) ? folderName : dto.Id,
                        Name: string.IsNullOrWhiteSpace(dto.Name) ? folderName : dto.Name,
                        Version: dto.Version,
                        Author: dto.Author,
                        RootDirectory: Path.GetFullPath(dir),
                        ManifestPath: Path.GetFullPath(manifestPath),
                        IsValid: errors.Count == 0,
                        FileCount: fileCount,
                        ValidationErrors: errors));
                }
                else
                {
                    results.Add(new GardenModSummary(
                        ModId: folderName,
                        Name: folderName,
                        Version: string.Empty,
                        Author: string.Empty,
                        RootDirectory: Path.GetFullPath(dir),
                        ManifestPath: Path.GetFullPath(manifestPath),
                        IsValid: false,
                        FileCount: fileCount,
                        ValidationErrors: [parseError ?? "Invalid manifest JSON."]));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(new GardenModSummary(
                    ModId: folderName,
                    Name: folderName,
                    Version: string.Empty,
                    Author: string.Empty,
                    RootDirectory: Path.GetFullPath(dir),
                    ManifestPath: Path.GetFullPath(manifestPath),
                    IsValid: false,
                    FileCount: fileCount,
                    ValidationErrors: [ex.Message]));
            }
        }

        return results;
    }

    public static IReadOnlyList<NativeModAssetEntry> ScanFiles(string modRootDir)
    {
        if (string.IsNullOrWhiteSpace(modRootDir) || !Directory.Exists(modRootDir))
            return [];

        string fullRoot = Path.GetFullPath(modRootDir);
        var entries = new List<NativeModAssetEntry>();
        ScanDirectoryRecursive(fullRoot, fullRoot, entries);
        return entries.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanDirectoryRecursive(string root, string currentDir, List<NativeModAssetEntry> results)
    {
        foreach (string file in Directory.EnumerateFiles(currentDir))
        {
            string ext = Path.GetExtension(file);
            string fileName = Path.GetFileName(file);
            bool isManifest = fileName.Equals(GardenModManifestDto.DefaultFileName, StringComparison.OrdinalIgnoreCase);

            if (!isManifest && !TrackedExtensions.Contains(ext))
                continue;

            var info = new FileInfo(file);
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            results.Add(new NativeModAssetEntry(
                RelativePath: relative,
                FullPath: info.FullName,
                Kind: GodotLiveModBridgeModel.ClassifyAssetKind(file),
                SizeBytes: info.Length));
        }

        foreach (string subDir in Directory.EnumerateDirectories(currentDir))
        {
            string dirName = Path.GetFileName(subDir);
            if (IgnoredDirectoryNames.Contains(dirName))
                continue;

            ScanDirectoryRecursive(root, subDir, results);
        }
    }

    private static void WriteTemplateFiles(
        string modRoot,
        string modId,
        string modName,
        string assemblyBaseName,
        GardenModTemplate template)
    {
        string readme = $"""
            # {modName}

            Mod ID: `{modId}`
            Template: {template.DisplayName()}

            {template.Description()}

            ## Folders
            - `scenes/` — Godot 3D scenes (`.tscn`)
            - `materials/` — OpenPBR materials (`.tres`) and shaders (`.gdshader`)
            - `patches/` — JSON data patches
            - `Scripts/` — Papyrus scripts (`.psc`)
            """;
        File.WriteAllText(Path.Combine(modRoot, "README.md"), readme);

        if (template == GardenModTemplate.GameplayCSharpMod)
        {
            string csproj = $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <AssemblyName>{assemblyBaseName}</AssemblyName>
                  </PropertyGroup>
                </Project>
                """;
            string cs = $$"""
                namespace {{assemblyBaseName}};

                public sealed class ModEntry
                {
                    public string ModId => "{{modId}}";
                    public string DisplayName => "{{modName}}";

                    public void OnLoad()
                    {
                    }
                }
                """;
            File.WriteAllText(Path.Combine(modRoot, $"{assemblyBaseName}.csproj"), csproj);
            File.WriteAllText(Path.Combine(modRoot, "ModEntry.cs"), cs);
        }
        else if (template == GardenModTemplate.GodotSceneAssetMod)
        {
            string tscn = $"""
                [gd_scene format=3]

                [node name="{assemblyBaseName}Root" type="Node3D"]
                """;
            File.WriteAllText(Path.Combine(modRoot, "scenes", "MainProp.tscn"), tscn);
        }
        else if (template == GardenModTemplate.OpenPbrMaterialPack)
        {
            string tres = """
                [gd_resource type="StandardMaterial3D" format=3]

                [resource]
                albedo_color = Color(0.75, 0.78, 0.82, 1)
                roughness = 0.55
                metallic = 0.1
                """;
            File.WriteAllText(Path.Combine(modRoot, "materials", "DefaultSurface.tres"), tres);
        }
        else if (template == GardenModTemplate.DataPatcherMod)
        {
            string patch = $$"""
                {
                  "modId": "{{modId}}",
                  "patches": []
                }
                """;
            File.WriteAllText(Path.Combine(modRoot, "patches", "sample_patch.json"), patch);
        }
        else if (template == GardenModTemplate.QuestAndScriptMod)
        {
            string psc = $"""
                Scriptname StarterQuestScript extends Quest

                Event OnQuestInit()
                    ; Starter quest hook for {modName}
                EndEvent
                """;
            string questNotes = $$"""
                {
                  "modId": "{{modId}}",
                  "quests": []
                }
                """;
            File.WriteAllText(Path.Combine(modRoot, "Scripts", "StarterQuestScript.psc"), psc);
            File.WriteAllText(Path.Combine(modRoot, "patches", "quest_notes.json"), questNotes);
        }
    }

    internal static void EnsurePathWithinRoot(string rootFull, string candidateFull)
    {
        string normalizedRoot = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!candidateFull.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Path '{candidateFull}' escapes allowed parent directory '{rootFull}'.");
        }
    }

    private static string ToIdentifier(string modId)
    {
        var chars = new List<char>(modId.Length);
        bool capitalizeNext = true;
        foreach (char c in modId)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars.Add(capitalizeNext ? char.ToUpperInvariant(c) : c);
                capitalizeNext = false;
            }
            else
            {
                capitalizeNext = true;
            }
        }

        if (chars.Count == 0 || !char.IsLetter(chars[0]))
            chars.Insert(0, 'M');

        return new string(chars.ToArray());
    }
}
