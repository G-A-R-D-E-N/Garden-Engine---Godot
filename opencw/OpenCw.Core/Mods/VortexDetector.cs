using System.Text.Json;

namespace OpenCommonwealth.Core.Mods;

public sealed record VortexDeployedMod(
    string Name,
    string? StagingFolderPath,
    int DeployedFileCount,
    IReadOnlyList<string> Plugins);

public sealed record VortexInstallLayout(
    string? DeploymentManifestPath,
    string? StagingModsDir,
    string DeploymentMethod,
    IReadOnlyList<VortexDeployedMod> DeployedMods,
    IReadOnlyDictionary<string, string> PluginToModMap);

/// <summary>
/// Pure-C# detector for Vortex Mod Manager deployments (vortex.deployment.json and __vortex_staging_folder).
/// Maps deployed Fallout 4 Data plugins back to their owning Vortex mod names and locates staging folders.
/// </summary>
public static class VortexDetector
{
    public const string DeploymentManifestFile = "vortex.deployment.json";
    public const string StagingMarkerFile = "__vortex_staging_folder";

    public static bool IsVortexStagingFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;
        return File.Exists(Path.Combine(dir, StagingMarkerFile));
    }

    public static VortexInstallLayout? TryDetect(
        string? fallout4DataDir,
        string? userModsDir = null,
        string? appDataOverride = null)
    {
        string? manifestPath = !string.IsNullOrWhiteSpace(fallout4DataDir)
            ? Path.Combine(fallout4DataDir, DeploymentManifestFile)
            : null;
        bool hasManifest = manifestPath is not null && File.Exists(manifestPath);

        string? stagingDir = ResolveStagingDir(fallout4DataDir, userModsDir, appDataOverride);
        if (!hasManifest && stagingDir is null)
            return null;

        string deploymentMethod = "unknown";
        var fileCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pluginsByMod = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var pluginToMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (hasManifest && manifestPath is not null)
        {
            ParseManifest(manifestPath, ref deploymentMethod, fileCounts, pluginsByMod, pluginToMod);
        }

        // Also include any mod directories present in the staging folder that weren't in the manifest
        if (stagingDir is not null && Directory.Exists(stagingDir))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(stagingDir))
                {
                    var name = Path.GetFileName(dir);
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.'))
                        continue;
                    if (!fileCounts.ContainsKey(name))
                        fileCounts[name] = 0;

                    if (!pluginsByMod.TryGetValue(name, out var modPlugins))
                    {
                        modPlugins = new List<string>();
                        pluginsByMod[name] = modPlugins;
                    }

                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        var fileName = Path.GetFileName(file);
                        if (!IsPluginFile(fileName)) continue;
                        if (!modPlugins.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                            modPlugins.Add(fileName);
                        pluginToMod.TryAdd(fileName, name);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        var mods = fileCounts.Keys
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                string? folder = stagingDir is not null
                    ? Path.Combine(stagingDir, name)
                    : null;
                if (folder is not null && !Directory.Exists(folder))
                    folder = null;

                var plugins = pluginsByMod.TryGetValue(name, out var list)
                    ? (IReadOnlyList<string>)list
                    : Array.Empty<string>();
                return new VortexDeployedMod(name, folder, fileCounts[name], plugins);
            })
            .ToList();

        return new VortexInstallLayout(
            hasManifest ? manifestPath : null,
            stagingDir,
            deploymentMethod,
            mods,
            pluginToMod);
    }

    private static string? ResolveStagingDir(string? fallout4DataDir, string? userModsDir, string? appDataOverride)
    {
        if (IsVortexStagingFolder(userModsDir))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(userModsDir!));

        if (!string.IsNullOrWhiteSpace(userModsDir) && Directory.Exists(userModsDir))
        {
            var nested = Path.Combine(userModsDir, "fallout4", "mods");
            if (IsVortexStagingFolder(nested))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(nested));
            var nestedMods = Path.Combine(userModsDir, "mods");
            if (IsVortexStagingFolder(nestedMods))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(nestedMods));
        }

        var appData = !string.IsNullOrWhiteSpace(appDataOverride)
            ? appDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            var defaultStaging = Path.Combine(appData, "Vortex", "fallout4", "mods");
            if (Directory.Exists(defaultStaging))
                return defaultStaging;
        }

        if (!string.IsNullOrWhiteSpace(fallout4DataDir))
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(fallout4DataDir));
                if (!string.IsNullOrWhiteSpace(root))
                {
                    var sameDrive = Path.Combine(root, "Vortex Mods", "fallout4");
                    if (Directory.Exists(sameDrive))
                        return sameDrive;
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        return null;
    }

    private static void ParseManifest(
        string manifestPath,
        ref string deploymentMethod,
        Dictionary<string, int> fileCounts,
        Dictionary<string, List<string>> pluginsByMod,
        Dictionary<string, string> pluginToMod)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("deploymentMethod", out var dm) && dm.ValueKind == JsonValueKind.String)
                deploymentMethod = dm.GetString() ?? deploymentMethod;

            if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in files.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var source = item.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String
                    ? s.GetString()?.Trim()
                    : null;
                var relPath = item.TryGetProperty("relPath", out var r) && r.ValueKind == JsonValueKind.String
                    ? r.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(source))
                    continue;

                fileCounts[source] = fileCounts.TryGetValue(source, out var count) ? count + 1 : 1;

                if (!string.IsNullOrWhiteSpace(relPath) && !relPath.Contains('\\') && !relPath.Contains('/') && IsPluginFile(relPath))
                {
                    if (!pluginsByMod.TryGetValue(source, out var list))
                    {
                        list = new List<string>();
                        pluginsByMod[source] = list;
                    }
                    if (!list.Contains(relPath, StringComparer.OrdinalIgnoreCase))
                        list.Add(relPath);
                    pluginToMod[relPath] = source;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
    }

    private static bool IsPluginFile(string fileName) =>
        fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
        || fileName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase);
}
