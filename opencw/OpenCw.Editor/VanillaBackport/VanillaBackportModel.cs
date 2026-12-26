using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenCommonwealth.Editor.NativeMods;
using OpenCommonwealth.Editor.Studio;

namespace OpenCommonwealth.Editor.VanillaBackport;

public enum VanillaGameTarget
{
    Fallout4Og110163,
    Fallout4NextGen110984,
}

public enum VanillaPackageStyle
{
    LooseDataFolder,
    Ba2ArchiveSplit,
}

public enum BackportCheckSeverity
{
    Pass,
    Warning,
    Blocker,
}

public sealed record BackportCheckItem(
    string Category,
    string Code,
    string Title,
    string Message,
    BackportCheckSeverity Severity,
    string FixHint);

public sealed record VanillaBackportSettings(
    string ModName,
    string? ActivePluginPath,
    string? ModRootDirectory,
    string OutputDirectory,
    VanillaGameTarget Target = VanillaGameTarget.Fallout4NextGen110984,
    VanillaPackageStyle PackageStyle = VanillaPackageStyle.LooseDataFolder,
    bool ConvertTresToBgsm = true,
    bool GenerateSeq = true,
    bool FlagGardenOnlyFeatures = true);

public sealed record VanillaBackportPlan(
    string ModName,
    VanillaGameTarget Target,
    VanillaPackageStyle PackageStyle,
    string? PluginFileName,
    string? ActivePluginPath,
    string? ModRootDirectory,
    string OutputZipPath,
    IReadOnlyList<BackportCheckItem> Checks,
    IReadOnlyList<BgsmBackportSpec> ConvertedMaterials,
    IReadOnlyList<string> StagedAssetRelativePaths,
    bool IsReady,
    int BlockerCount,
    int WarningCount);

public sealed record VanillaBackportResult(
    bool Ok,
    string Message,
    string? OutputZipPath,
    int ExportedFileCount);

/// <summary>
/// Builds and executes a vanilla Fallout 4 backport package (.zip) from a Garden mod workspace.
/// Pure C# with no Godot runtime dependency.
/// </summary>
public static class VanillaBackportModel
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static VanillaBackportPlan BuildPlan(VanillaBackportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var checks = new List<BackportCheckItem>();
        var convertedMaterials = new List<BgsmBackportSpec>();
        var stagedAssets = new List<string>();

        var modName = settings.ModName?.Trim() ?? string.Empty;
        var modSlug = OpenPbrToBgsmConverter.SanitizeSlug(modName);
        ValidateModName(modName, checks);

        string? pluginFileName = null;
        string? normalizedPluginPath = null;
        if (!string.IsNullOrWhiteSpace(settings.ActivePluginPath))
        {
            var rawPluginPath = settings.ActivePluginPath.Trim();
            pluginFileName = Path.GetFileName(rawPluginPath);
            if (ActivePluginSession.IsProtectedPlugin(pluginFileName))
            {
                checks.Add(new BackportCheckItem(
                    Category: "Plugin",
                    Code: "PLUGIN_PROTECTED",
                    Title: "Protected official master",
                    Message: $"'{pluginFileName}' is a protected official game or Creation Club master and cannot be packaged as a backport.",
                    Severity: BackportCheckSeverity.Blocker,
                    FixHint: "Select a custom .esp or .esl plugin you own."));
            }
            else if (!File.Exists(rawPluginPath))
            {
                checks.Add(new BackportCheckItem(
                    Category: "Plugin",
                    Code: "PLUGIN_MISSING",
                    Title: "Active plugin not found",
                    Message: $"The plugin path '{rawPluginPath}' does not exist on disk.",
                    Severity: BackportCheckSeverity.Blocker,
                    FixHint: "Save or locate your plugin file before exporting."));
            }
            else
            {
                normalizedPluginPath = Path.GetFullPath(rawPluginPath);
                checks.Add(new BackportCheckItem(
                    Category: "Plugin",
                    Code: "PLUGIN_OK",
                    Title: "Custom plugin verified",
                    Message: $"Plugin '{pluginFileName}' is ready to stage into Data/{pluginFileName}.",
                    Severity: BackportCheckSeverity.Pass,
                    FixHint: string.Empty));
            }
        }
        else
        {
            checks.Add(new BackportCheckItem(
                Category: "Plugin",
                Code: "PLUGIN_OMITTED",
                Title: "No active plugin selected",
                Message: "Package will include assets and reports without an .esp/.esl plugin.",
                Severity: BackportCheckSeverity.Warning,
                FixHint: "Attach a custom .esp/.esl if this mod adds records or quests."));
        }

        string? normalizedModRoot = null;
        if (!string.IsNullOrWhiteSpace(settings.ModRootDirectory))
        {
            var rawRoot = settings.ModRootDirectory.Trim();
            if (!Directory.Exists(rawRoot))
            {
                checks.Add(new BackportCheckItem(
                    Category: "Assets",
                    Code: "MOD_ROOT_MISSING",
                    Title: "Mod folder not found",
                    Message: $"Mod directory '{rawRoot}' does not exist.",
                    Severity: BackportCheckSeverity.Blocker,
                    FixHint: "Choose an existing mod directory or leave it blank."));
            }
            else
            {
                normalizedModRoot = Path.GetFullPath(rawRoot);
                ScanModDirectory(normalizedModRoot, modSlug, settings, checks, convertedMaterials, stagedAssets);
            }
        }

        var outputDir = string.IsNullOrWhiteSpace(settings.OutputDirectory)
            ? string.Empty
            : Path.GetFullPath(settings.OutputDirectory.Trim());
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            checks.Add(new BackportCheckItem(
                Category: "Output",
                Code: "OUTPUT_EMPTY",
                Title: "Output directory missing",
                Message: "No output directory was provided for the backport zip.",
                Severity: BackportCheckSeverity.Blocker,
                FixHint: "Select a writable output folder."));
        }

        var targetLabel = settings.Target == VanillaGameTarget.Fallout4Og110163
            ? "OG 1.10.163"
            : "Next-Gen 1.10.984";
        checks.Add(new BackportCheckItem(
            Category: "Target",
            Code: "TARGET_INFO",
            Title: $"Target runtime: {targetLabel}",
            Message: settings.PackageStyle == VanillaPackageStyle.Ba2ArchiveSplit
                ? "Archive split requested; loose staging report will include BA2 packing notes."
                : "Loose Data/ folder structure ready for MO2 or Vortex install.",
            Severity: settings.PackageStyle == VanillaPackageStyle.Ba2ArchiveSplit
                ? BackportCheckSeverity.Warning
                : BackportCheckSeverity.Pass,
            FixHint: settings.PackageStyle == VanillaPackageStyle.Ba2ArchiveSplit
                ? "Pack staged Data/ assets with Archive2 before publishing if you require BA2 archives."
                : string.Empty));

        var blockerCount = 0;
        var warningCount = 0;
        for (var i = 0; i < checks.Count; i++)
        {
            if (checks[i].Severity == BackportCheckSeverity.Blocker)
            {
                blockerCount++;
            }
            else if (checks[i].Severity == BackportCheckSeverity.Warning)
            {
                warningCount++;
            }
        }

        var zipFileName = string.IsNullOrWhiteSpace(modSlug) ? "garden_mod_vanilla.zip" : $"{modSlug}_vanilla.zip";
        var outputZipPath = string.IsNullOrWhiteSpace(outputDir) ? zipFileName : Path.Combine(outputDir, zipFileName);

        return new VanillaBackportPlan(
            ModName: modName,
            Target: settings.Target,
            PackageStyle: settings.PackageStyle,
            PluginFileName: pluginFileName,
            ActivePluginPath: normalizedPluginPath,
            ModRootDirectory: normalizedModRoot,
            OutputZipPath: outputZipPath,
            Checks: checks,
            ConvertedMaterials: convertedMaterials,
            StagedAssetRelativePaths: stagedAssets,
            IsReady: blockerCount == 0,
            BlockerCount: blockerCount,
            WarningCount: warningCount);
    }

    public static VanillaBackportResult ExecuteBackport(VanillaBackportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (!plan.IsReady)
        {
            return new VanillaBackportResult(
                Ok: false,
                Message: $"Backport plan has {plan.BlockerCount} blocker(s). Resolve them before exporting.",
                OutputZipPath: null,
                ExportedFileCount: 0);
        }

        if (string.IsNullOrWhiteSpace(plan.OutputZipPath))
        {
            return new VanillaBackportResult(false, "Output zip path is empty.", null, 0);
        }

        var fullZipPath = Path.GetFullPath(plan.OutputZipPath);
        var outputDir = Path.GetDirectoryName(fullZipPath);
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return new VanillaBackportResult(false, $"Cannot determine parent directory for '{fullZipPath}'.", null, 0);
        }

        Directory.CreateDirectory(outputDir);
        var tempZipPath = Path.Combine(outputDir, $".{Path.GetFileName(fullZipPath)}.{Guid.NewGuid():N}.tmp");
        var exportedCount = 0;
        var modSlug = OpenPbrToBgsmConverter.SanitizeSlug(plan.ModName);

        try
        {
            using (var fileStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var usedEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (!string.IsNullOrWhiteSpace(plan.ActivePluginPath) &&
                    !string.IsNullOrWhiteSpace(plan.PluginFileName))
                {
                    if (!File.Exists(plan.ActivePluginPath) || HasReparsePointInPath(plan.ActivePluginPath, null))
                    {
                        throw new FileNotFoundException(
                            $"Planned active plugin '{plan.ActivePluginPath}' is missing or unsafe.",
                            plan.ActivePluginPath);
                    }

                    var entryName = EnsureUniqueEntryName($"Data/{plan.PluginFileName}", usedEntries);
                    archive.CreateEntryFromFile(plan.ActivePluginPath, entryName, CompressionLevel.Optimal);
                    exportedCount++;
                }

                for (var i = 0; i < plan.ConvertedMaterials.Count; i++)
                {
                    var spec = plan.ConvertedMaterials[i];
                    var matSlug = OpenPbrToBgsmConverter.SanitizeSlug(spec.MaterialName);
                    var entryName = EnsureUniqueEntryName($"Data/Materials/{modSlug}/{matSlug}.bgsm.json", usedEntries);
                    WriteTextEntry(archive, entryName, OpenPbrToBgsmConverter.ToJsonPreview(spec));
                    exportedCount++;
                }

                if (plan.StagedAssetRelativePaths.Count > 0)
                {
                    if (string.IsNullOrWhiteSpace(plan.ModRootDirectory) || !Directory.Exists(plan.ModRootDirectory))
                    {
                        throw new DirectoryNotFoundException(
                            $"Planned mod directory '{plan.ModRootDirectory}' is no longer available.");
                    }

                    for (var i = 0; i < plan.StagedAssetRelativePaths.Count; i++)
                    {
                        var rel = plan.StagedAssetRelativePaths[i];
                        var fullSource = Path.GetFullPath(Path.Combine(plan.ModRootDirectory, rel.Replace('/', Path.DirectorySeparatorChar)));
                        if (!IsPathWithinDirectory(fullSource, plan.ModRootDirectory) || !File.Exists(fullSource))
                        {
                            throw new FileNotFoundException(
                                $"Planned staged asset '{rel}' is missing or outside the mod directory.",
                                fullSource);
                        }

                        var ext = Path.GetExtension(fullSource);
                        var targetEntry = EnsureUniqueEntryName(BuildDataEntryPath(rel, ext, modSlug), usedEntries);
                        archive.CreateEntryFromFile(fullSource, targetEntry, CompressionLevel.Optimal);
                        exportedCount++;
                    }
                }

                var reportJson = JsonSerializer.Serialize(new
                {
                    modName = plan.ModName,
                    target = plan.Target.ToString(),
                    packageStyle = plan.PackageStyle.ToString(),
                    pluginFileName = plan.PluginFileName,
                    blockerCount = plan.BlockerCount,
                    warningCount = plan.WarningCount,
                    convertedMaterialCount = plan.ConvertedMaterials.Count,
                    stagedAssetCount = plan.StagedAssetRelativePaths.Count,
                    checks = plan.Checks,
                    convertedMaterials = plan.ConvertedMaterials,
                    socketMappings = VanillaSocketMapper.AllMappings(),
                }, ReportJsonOptions);
                WriteTextEntry(archive, "vanilla_backport_report.json", reportJson);
                exportedCount++;

                WriteTextEntry(archive, "INSTALL_VANILLA_FO4.txt", BuildInstallGuide(plan, modSlug));
                exportedCount++;
            }

            if (File.Exists(fullZipPath))
            {
                File.Replace(tempZipPath, fullZipPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempZipPath, fullZipPath, overwrite: false);
            }

            return new VanillaBackportResult(
                Ok: true,
                Message: $"Exported {exportedCount} file(s) to '{fullZipPath}'.",
                OutputZipPath: fullZipPath,
                ExportedFileCount: exportedCount);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempZipPath);
            return new VanillaBackportResult(false, $"Backport export failed: {ex.Message}", null, 0);
        }
    }

    private static void ValidateModName(string modName, List<BackportCheckItem> checks)
    {
        if (string.IsNullOrWhiteSpace(modName))
        {
            checks.Add(new BackportCheckItem(
                Category: "Package",
                Code: "MOD_NAME_EMPTY",
                Title: "Mod name is empty",
                Message: "A valid mod name is required to name the output package and material folder.",
                Severity: BackportCheckSeverity.Blocker,
                FixHint: "Enter a simple mod name without slashes or '..'."));
            return;
        }

        if (Path.IsPathRooted(modName) ||
            modName.IndexOfAny(PathSeparators) >= 0 ||
            modName.Contains("..", StringComparison.Ordinal) ||
            modName.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            checks.Add(new BackportCheckItem(
                Category: "Package",
                Code: "MOD_NAME_INVALID",
                Title: "Invalid mod name",
                Message: $"Mod name '{modName}' contains path separators, traversal sequences, or invalid filename characters.",
                Severity: BackportCheckSeverity.Blocker,
                FixHint: "Use a plain name with letters, numbers, spaces, hyphens, or underscores."));
            return;
        }

        checks.Add(new BackportCheckItem(
            Category: "Package",
            Code: "MOD_NAME_OK",
            Title: "Mod name valid",
            Message: $"Output package will use '{modName}'.",
            Severity: BackportCheckSeverity.Pass,
            FixHint: string.Empty));
    }

    private static void ScanModDirectory(
        string modRoot,
        string modSlug,
        VanillaBackportSettings settings,
        List<BackportCheckItem> checks,
        List<BgsmBackportSpec> convertedMaterials,
        List<string> stagedAssets)
    {
        var manifestPath = Path.Combine(modRoot, GardenModManifestDto.DefaultFileName);
        if (settings.FlagGardenOnlyFeatures && File.Exists(manifestPath))
        {
            InspectGardenManifest(manifestPath, checks);
        }

        var meshCount = 0;
        var scriptCount = 0;
        var audioCount = 0;
        var vanillaAssetCount = 0;
        var seenScriptTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var filePath in Directory.EnumerateFiles(modRoot, "*", SearchOption.AllDirectories))
        {
            if (!IsPathWithinDirectory(filePath, modRoot))
            {
                checks.Add(new BackportCheckItem(
                    Category: "Security",
                    Code: "SYMLINK_SKIPPED",
                    Title: "Skipped symbolic link outside mod root",
                    Message: $"Skipped '{Path.GetFileName(filePath)}' because it is a symbolic link or reparse point.",
                    Severity: BackportCheckSeverity.Warning,
                    FixHint: "Replace symlinks with real files inside your mod directory."));
                continue;
            }

            var relPath = Path.GetRelativePath(modRoot, filePath).Replace('\\', '/');
            var ext = Path.GetExtension(filePath);

            if (IsPrecombineOrPrevisPath(relPath))
            {
                checks.Add(new BackportCheckItem(
                    Category: "Assets",
                    Code: "PREVIS_EXCLUDED",
                    Title: $"Excluded precombine/previs asset '{relPath}'",
                    Message: "Precombine and previs binaries are not staged automatically to avoid breaking vanilla cell visibility.",
                    Severity: BackportCheckSeverity.Warning,
                    FixHint: "Rebuild precombines specifically for your target vanilla load order if required."));
                continue;
            }

            if (string.Equals(ext, ".tres", StringComparison.OrdinalIgnoreCase) && settings.ConvertTresToBgsm)
            {
                var tresText = ReadUtf8NoBom(filePath);
                if (tresText.Contains("StandardMaterial3D", StringComparison.Ordinal))
                {
                    var fallbackName = Path.GetFileNameWithoutExtension(filePath);
                    var pbr = OpenPbrToBgsmConverter.ParseGodotTres(tresText, fallbackName);
                    var spec = OpenPbrToBgsmConverter.Convert(pbr, modSlug);
                    convertedMaterials.Add(spec);
                    if (spec.Warnings.Count > 0)
                    {
                        checks.Add(new BackportCheckItem(
                            Category: "Materials",
                            Code: "MAT_APPROX",
                            Title: $"Material '{spec.MaterialName}' needs vanilla conversion",
                            Message: string.Join(" ", spec.Warnings),
                            Severity: BackportCheckSeverity.Warning,
                            FixHint: "Review the generated .bgsm.json sidecar and convert textures to DDS."));
                    }
                }
            }
            else if (IsMeshExtension(ext))
            {
                meshCount++;
                if (settings.FlagGardenOnlyFeatures)
                {
                    checks.Add(new BackportCheckItem(
                        Category: "Meshes",
                        Code: "MESH_REQUIRES_NIF",
                        Title: $"Mesh '{relPath}' requires NIF export",
                        Message: "Vanilla Fallout 4 cannot load .tscn/.glb/.fbx/.obj meshes directly.",
                        Severity: BackportCheckSeverity.Warning,
                        FixHint: "Export through your Blender/NIF pipeline using the socket names in vanilla_backport_report.json."));
                }
            }
            else if (IsScriptExtension(ext))
            {
                var scriptTarget = BuildDataEntryPath(relPath, ext, modSlug);
                if (!seenScriptTargets.Add(scriptTarget))
                {
                    checks.Add(new BackportCheckItem(
                        Category: "Scripts",
                        Code: "SCRIPT_DUPLICATE",
                        Title: $"Duplicate Papyrus script target '{scriptTarget}'",
                        Message: $"'{relPath}' maps to the same Data/Scripts target as another script file.",
                        Severity: BackportCheckSeverity.Blocker,
                        FixHint: "Remove or rename the duplicate script so each Papyrus ScriptName has a unique path."));
                    continue;
                }
                scriptCount++;
                stagedAssets.Add(relPath);
            }
            else if (IsAudioExtension(ext))
            {
                audioCount++;
                stagedAssets.Add(relPath);
            }
            else if (IsVanillaNativeAssetExtension(ext))
            {
                vanillaAssetCount++;
                stagedAssets.Add(relPath);
            }
        }

        if (vanillaAssetCount > 0)
        {
            checks.Add(new BackportCheckItem(
                Category: "Assets",
                Code: "VANILLA_ASSETS_STAGED",
                Title: $"Staged {vanillaAssetCount} vanilla-ready asset(s)",
                Message: "Native Fallout 4 assets (.nif/.bgsm/.bgem/.dds/.hkx/.swf/.seq/.lip/.tri) are staged with Data-relative paths.",
                Severity: BackportCheckSeverity.Pass,
                FixHint: string.Empty));
        }

        if (convertedMaterials.Count > 0)
        {
            checks.Add(new BackportCheckItem(
                Category: "Materials",
                Code: "MAT_CONVERTED",
                Title: $"Converted {convertedMaterials.Count} material(s)",
                Message: $"Generated {convertedMaterials.Count} BGSM preview spec(s) from Godot .tres materials.",
                Severity: BackportCheckSeverity.Pass,
                FixHint: string.Empty));
        }

        if (scriptCount > 0 && settings.GenerateSeq)
        {
            checks.Add(new BackportCheckItem(
                Category: "Scripts",
                Code: "SCRIPTS_STAGED",
                Title: $"Staged {scriptCount} script file(s)",
                Message: "Papyrus scripts (.psc/.pex) are staged under Data/Scripts/. Compile .psc to .pex and generate a .seq file if adding start-game-enabled quests.",
                Severity: BackportCheckSeverity.Pass,
                FixHint: string.Empty));
        }

        if (meshCount > 0)
        {
            checks.Add(new BackportCheckItem(
                Category: "Meshes",
                Code: "MESHES_DETECTED",
                Title: $"Detected {meshCount} non-NIF mesh file(s)",
                Message: "See vanilla_backport_report.json for socket mapping recommendations.",
                Severity: BackportCheckSeverity.Warning,
                FixHint: "Convert meshes to NIF with matching vanilla socket nodes."));
        }

        if (audioCount > 0)
        {
            checks.Add(new BackportCheckItem(
                Category: "Audio",
                Code: "AUDIO_STAGED",
                Title: $"Staged {audioCount} audio file(s)",
                Message: "Audio files are staged under Data/Sound/. Convert .wav files to .xwm/.fuz if needed for vanilla dialogue.",
                Severity: BackportCheckSeverity.Pass,
                FixHint: string.Empty));
        }
    }

    private static void InspectGardenManifest(string manifestPath, List<BackportCheckItem> checks)
    {
        try
        {
            var json = ReadUtf8NoBom(manifestPath);
            var manifest = JsonSerializer.Deserialize<GardenModManifestDto>(json, ManifestJsonOptions);
            if (manifest is null)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(manifest.EntryAssembly))
            {
                checks.Add(new BackportCheckItem(
                    Category: "GardenOnly",
                    Code: "GARDEN_ENTRY_ASSEMBLY",
                    Title: "Garden-only C# assembly detected",
                    Message: $"gardenmod.json references entryAssembly '{manifest.EntryAssembly}', which vanilla Fallout 4 cannot load.",
                    Severity: BackportCheckSeverity.Warning,
                    FixHint: "Port required runtime logic to Papyrus or an optional native plugin."));
            }

            if (manifest.DataPatchDirs is not null && manifest.DataPatchDirs.Count > 0)
            {
                checks.Add(new BackportCheckItem(
                    Category: "GardenOnly",
                    Code: "GARDEN_DATA_PATCH_DIRS",
                    Title: "Garden-only data patch directories detected",
                    Message: $"gardenmod.json defines {manifest.DataPatchDirs.Count} dataPatchDirs entry(ies), which vanilla Fallout 4 cannot apply automatically.",
                    Severity: BackportCheckSeverity.Warning,
                    FixHint: "Bake JSON record patches into your custom .esp/.esl plugin before shipping."));
            }
        }
        catch (Exception ex)
        {
            checks.Add(new BackportCheckItem(
                Category: "GardenOnly",
                Code: "MANIFEST_PARSE_WARNING",
                Title: "Could not parse gardenmod.json",
                Message: $"Skipped Garden manifest inspection: {ex.Message}",
                Severity: BackportCheckSeverity.Warning,
                FixHint: "Fix JSON syntax errors in gardenmod.json."));
        }
    }

    private static string BuildDataEntryPath(string relPath, string ext, string modSlug)
    {
        var normalized = relPath.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
        {
            return normalized;
        }
        if (string.Equals(ext, ".psc", StringComparison.OrdinalIgnoreCase))
        {
            if (normalized.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase))
            {
                return $"Data/{normalized}";
            }
            return $"Data/Scripts/Source/User/{normalized}";
        }
        if (string.Equals(ext, ".pex", StringComparison.OrdinalIgnoreCase))
        {
            if (normalized.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase))
            {
                return $"Data/{normalized}";
            }
            return $"Data/Scripts/{normalized}";
        }
        if (string.Equals(ext, ".seq", StringComparison.OrdinalIgnoreCase))
        {
            if (normalized.StartsWith("SEQ/", StringComparison.OrdinalIgnoreCase))
            {
                return $"Data/{normalized}";
            }
            return $"Data/SEQ/{Path.GetFileName(normalized)}";
        }
        if (IsAudioExtension(ext))
        {
            if (normalized.StartsWith("Sound/", StringComparison.OrdinalIgnoreCase))
            {
                return $"Data/{normalized}";
            }
            return $"Data/Sound/FX/{modSlug}/{Path.GetFileName(normalized)}";
        }
        return $"Data/{normalized}";
    }

    private static string BuildInstallGuide(VanillaBackportPlan plan, string modSlug)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Vanilla Fallout 4 Backport Package: {plan.ModName}");
        sb.AppendLine($"Target Runtime: {plan.Target}");
        sb.AppendLine($"Package Style: {plan.PackageStyle}");
        sb.AppendLine();
        sb.AppendLine("Install with Mod Organizer 2 or Vortex:");
        sb.AppendLine("1. Add this .zip archive to your mod manager.");
        sb.AppendLine("2. Enable the mod so the Data/ folder merges into your load order.");
        if (!string.IsNullOrWhiteSpace(plan.PluginFileName))
        {
            sb.AppendLine($"3. Enable '{plan.PluginFileName}' in your plugins list.");
        }
        sb.AppendLine();
        sb.AppendLine($"Converted BGSM specs are placed under Data/Materials/{modSlug}/*.bgsm.json.");
        sb.AppendLine("Review vanilla_backport_report.json for warnings, socket mappings, and remaining conversion steps.");
        return sb.ToString();
    }

    private static bool IsMeshExtension(string ext) =>
        string.Equals(ext, ".tscn", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".glb", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".fbx", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".obj", StringComparison.OrdinalIgnoreCase);

    private static bool IsScriptExtension(string ext) =>
        string.Equals(ext, ".psc", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".pex", StringComparison.OrdinalIgnoreCase);

    private static bool IsAudioExtension(string ext) =>
        string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".xwm", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".fuz", StringComparison.OrdinalIgnoreCase);

    private static bool IsVanillaNativeAssetExtension(string ext) =>
        string.Equals(ext, ".nif", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".bgsm", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".bgem", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".dds", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".hkx", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".swf", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".seq", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".lip", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ext, ".tri", StringComparison.OrdinalIgnoreCase);

    private static bool IsPrecombineOrPrevisPath(string relPath)
    {
        var normalized = relPath.Replace('\\', '/').TrimStart('/');
        if (normalized.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized.Substring(5);
        }
        return normalized.StartsWith("Vis/", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("Meshes/PreCombined/", StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadUtf8NoBom(string path) =>
        Encoding.UTF8.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');

    private static string EnsureUniqueEntryName(string candidate, HashSet<string> usedEntries)
    {
        if (usedEntries.Add(candidate))
        {
            return candidate;
        }

        var slash = candidate.LastIndexOf('/');
        var dir = slash >= 0 ? candidate.Substring(0, slash + 1) : string.Empty;
        var file = slash >= 0 ? candidate.Substring(slash + 1) : candidate;
        var dot = file.IndexOf('.');
        var stem = dot >= 0 ? file.Substring(0, dot) : file;
        var ext = dot >= 0 ? file.Substring(dot) : string.Empty;

        var counter = 2;
        while (true)
        {
            var next = $"{dir}{stem}_{counter}{ext}";
            if (usedEntries.Add(next))
            {
                return next;
            }
            counter++;
        }
    }

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Utf8NoBom.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static bool IsPathWithinDirectory(string candidatePath, string rootDirectory)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        if (!string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            var prefix = normalizedRoot + Path.DirectorySeparatorChar;
            if (!normalizedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return !HasReparsePointInPath(normalizedCandidate, normalizedRoot);
    }

    private static bool HasReparsePointInPath(string fullPath, string? stopAtDirectory)
    {
        try
        {
            var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            var stop = string.IsNullOrWhiteSpace(stopAtDirectory)
                ? null
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(stopAtDirectory));

            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    var attrs = File.GetAttributes(current);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                    {
                        return true;
                    }
                }

                if (stop is not null && string.Equals(current, stop, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = parent;
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temporary archive.
        }
    }
}
