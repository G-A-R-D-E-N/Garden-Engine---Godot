using System.Text;
using OpenCommonwealth.Core.Mods;

namespace OpenCommonwealth.Core.Mcm;

public sealed record LegacyMcmReport(
    bool Detected,
    IReadOnlyList<string> SuppressedPlugins,
    IReadOnlyList<string> KeptForMasterDependency,
    IReadOnlyList<string> SuppressedArchives,
    IReadOnlyList<string> DetectedLooseFiles,
    bool AutoDisabledInPluginsTxt,
    string UserGuidance)
{
    public static LegacyMcmReport None { get; } = new(
        Detected: false,
        SuppressedPlugins: Array.Empty<string>(),
        KeptForMasterDependency: Array.Empty<string>(),
        SuppressedArchives: Array.Empty<string>(),
        DetectedLooseFiles: Array.Empty<string>(),
        AutoDisabledInPluginsTxt: false,
        UserGuidance: string.Empty);

    public bool HasMasterDependentLegacyPlugin => KeptForMasterDependency.Count > 0;
}

public sealed record LegacyMcmPluginFilterResult(
    IReadOnlyList<string> KeptPlugins,
    IReadOnlyList<string> SuppressedPlugins,
    IReadOnlyList<string> KeptForMasterDependency);

public sealed record PluginsTxtUpdateResult(
    bool Updated,
    bool ManagedExternally,
    IReadOnlyList<string> DisabledPlugins,
    string Message);

public static class LegacyMcmSuppression
{
    public const string SuppressionReason =
        "Suppressed — Garden Engine has a built-in Mod Configuration Menu. Please disable the old MCM mod in your mod manager.";

    private static readonly string[] LegacyPluginNames =
    {
        "MCM.esp",
        "MCM.esl",
        "ModConfigurationMenu.esp",
    };

    private static readonly string[] LegacyArchiveStems =
    {
        "MCM",
        "ModConfigurationMenu",
    };

    private static readonly string[][] LegacyLooseFilePaths =
    {
        new[] { "F4SE", "Plugins", "mcm.dll" },
        new[] { "Interface", "ModConfigMenu.swf" },
        new[] { "Scripts", "MCM.pex" },
    };

    public static bool IsLegacyMcmPlugin(string? pathOrFileName)
    {
        if (string.IsNullOrWhiteSpace(pathOrFileName)) return false;
        var fileName = Path.GetFileName(pathOrFileName.Trim().Replace('\\', '/'));
        foreach (var candidate in LegacyPluginNames)
        {
            if (string.Equals(fileName, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsLegacyMcmArchive(string? pathOrFileName)
    {
        if (string.IsNullOrWhiteSpace(pathOrFileName)) return false;
        var fileName = Path.GetFileName(pathOrFileName.Trim().Replace('\\', '/'));
        if (!fileName.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var stem in LegacyArchiveStems)
        {
            if (fileName.Equals(stem + ".ba2", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith(stem + " - ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static LegacyMcmPluginFilterResult FilterPlugins(
        IReadOnlyList<string> pluginPaths,
        ICollection<string>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(pluginPaths);

        var hasLegacy = false;
        for (var i = 0; i < pluginPaths.Count; i++)
        {
            if (IsLegacyMcmPlugin(pluginPaths[i]))
            {
                hasLegacy = true;
                break;
            }
        }

        if (!hasLegacy)
        {
            return new LegacyMcmPluginFilterResult(
                pluginPaths.ToArray(),
                Array.Empty<string>(),
                Array.Empty<string>());
        }

        var referencedMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < pluginPaths.Count; i++)
        {
            var path = pluginPaths[i];
            if (IsLegacyMcmPlugin(path)) continue;
            foreach (var master in ReadPluginMasters(path))
                referencedMasters.Add(master);
        }

        var kept = new List<string>(pluginPaths.Count);
        var suppressed = new List<string>();
        var keptForMaster = new List<string>();

        for (var i = 0; i < pluginPaths.Count; i++)
        {
            var path = pluginPaths[i];
            if (!IsLegacyMcmPlugin(path))
            {
                kept.Add(path);
                continue;
            }

            var fileName = Path.GetFileName(path.Replace('\\', '/'));
            if (referencedMasters.Contains(fileName))
            {
                kept.Add(path);
                keptForMaster.Add(fileName);
            }
            else
            {
                suppressed.Add(fileName);
                skipped?.Add($"{fileName}: {SuppressionReason}");
            }
        }

        return new LegacyMcmPluginFilterResult(kept, suppressed, keptForMaster);
    }

    public static IReadOnlyList<string> FilterArchives(
        IEnumerable<string> archivePaths,
        ICollection<string>? suppressedArchives = null)
    {
        ArgumentNullException.ThrowIfNull(archivePaths);

        var kept = new List<string>();
        foreach (var path in archivePaths)
        {
            if (IsLegacyMcmArchive(path))
                suppressedArchives?.Add(path);
            else
                kept.Add(path);
        }
        return kept;
    }

    public static IReadOnlyList<string> ScanLegacyArchives(IEnumerable<string> dataRoots)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);

        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root))
                {
                    if (IsLegacyMcmArchive(file) && seen.Add(file))
                        found.Add(file);
                }
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"[LegacyMcm] Failed to scan archive directory '{root}': {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Console.Error.WriteLine($"[LegacyMcm] Access denied scanning archive directory '{root}': {ex.Message}");
            }
        }

        return found;
    }

    public static IReadOnlyList<string> ScanLooseFiles(IEnumerable<string> dataRoots)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);

        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            foreach (var segments in LegacyLooseFilePaths)
            {
                var match = FindFileCaseInsensitive(root, segments);
                if (match is not null && seen.Add(match))
                    found.Add(match);
            }
        }

        return found;
    }

    public static IReadOnlyList<string> ReadPluginMasters(string pluginPath)
    {
        var header = PluginHeaderReader.Read(pluginPath);
        return header.IsValid ? header.Masters : Array.Empty<string>();
    }

    public static LegacyMcmReport Combine(
        IReadOnlyList<string>? suppressedPlugins = null,
        IReadOnlyList<string>? keptForMasterDependency = null,
        IReadOnlyList<string>? suppressedArchives = null,
        IReadOnlyList<string>? detectedLooseFiles = null,
        bool autoDisabledInPluginsTxt = false)
    {
        var plugins = Dedupe(suppressedPlugins);
        var kept = Dedupe(keptForMasterDependency);
        var archives = Dedupe(suppressedArchives);
        var loose = Dedupe(detectedLooseFiles);

        var detected = plugins.Count > 0 || kept.Count > 0 || archives.Count > 0 || loose.Count > 0 || autoDisabledInPluginsTxt;
        if (!detected) return LegacyMcmReport.None;

        var guidance = BuildUserGuidance(plugins, kept, archives, loose, autoDisabledInPluginsTxt);
        return new LegacyMcmReport(
            Detected: true,
            SuppressedPlugins: plugins,
            KeptForMasterDependency: kept,
            SuppressedArchives: archives,
            DetectedLooseFiles: loose,
            AutoDisabledInPluginsTxt: autoDisabledInPluginsTxt,
            UserGuidance: guidance);
    }

    public static LegacyMcmReport Merge(
        LegacyMcmReport? baseline,
        IReadOnlyList<string>? suppressedPlugins = null,
        IReadOnlyList<string>? keptForMasterDependency = null,
        IReadOnlyList<string>? suppressedArchives = null,
        IReadOnlyList<string>? detectedLooseFiles = null,
        bool? autoDisabledInPluginsTxt = null)
    {
        var baseReport = baseline ?? LegacyMcmReport.None;
        return Combine(
            suppressedPlugins: Concat(baseReport.SuppressedPlugins, suppressedPlugins),
            keptForMasterDependency: Concat(baseReport.KeptForMasterDependency, keptForMasterDependency),
            suppressedArchives: Concat(baseReport.SuppressedArchives, suppressedArchives),
            detectedLooseFiles: Concat(baseReport.DetectedLooseFiles, detectedLooseFiles),
            autoDisabledInPluginsTxt: autoDisabledInPluginsTxt ?? baseReport.AutoDisabledInPluginsTxt);
    }

    public static PluginsTxtUpdateResult DisableInPluginsTxt(string pluginsTxtPath) =>
        DisableInPluginsTxt(pluginsTxtPath, keepPlugins: null);

    public static PluginsTxtUpdateResult DisableInPluginsTxt(
        string pluginsTxtPath,
        IEnumerable<string>? keepPlugins)
    {
        if (string.IsNullOrWhiteSpace(pluginsTxtPath) || !File.Exists(pluginsTxtPath))
        {
            return new PluginsTxtUpdateResult(
                Updated: false,
                ManagedExternally: false,
                DisabledPlugins: Array.Empty<string>(),
                Message: "plugins.txt was not found.");
        }

        if (IsManagedByExternalModManager(pluginsTxtPath, out var managerReason))
        {
            return new PluginsTxtUpdateResult(
                Updated: false,
                ManagedExternally: true,
                DisabledPlugins: Array.Empty<string>(),
                Message: managerReason);
        }

        var keepSet = keepPlugins is null
            ? null
            : new HashSet<string>(
                keepPlugins.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Path.GetFileName(p.Trim().Replace('\\', '/'))),
                StringComparer.OrdinalIgnoreCase);

        var rawBytes = File.ReadAllBytes(pluginsTxtPath);
        var hasUtf8Bom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasUtf8Bom);
        var text = encoding.GetString(hasUtf8Bom ? rawBytes.AsSpan(3) : rawBytes);

        var disabled = new List<string>();
        var output = new StringBuilder(text.Length + 32);
        var index = 0;

        while (index < text.Length)
        {
            var lineStart = index;
            while (index < text.Length && text[index] != '\r' && text[index] != '\n')
                index++;

            var line = text[lineStart..index];
            var eolStart = index;
            if (index < text.Length)
            {
                if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    index += 2;
                else
                    index += 1;
            }
            var eol = text[eolStart..index];

            var trimmedStart = line.TrimStart();
            if (trimmedStart.StartsWith('*'))
            {
                var pluginName = trimmedStart[1..].Trim();
                if (IsLegacyMcmPlugin(pluginName) && (keepSet is null || !keepSet.Contains(pluginName)))
                {
                    var leadingWhitespaceLength = line.Length - trimmedStart.Length;
                    output.Append(line, 0, leadingWhitespaceLength);
                    output.Append("# ");
                    output.Append(pluginName);
                    output.Append(eol);
                    disabled.Add(pluginName);
                    continue;
                }
            }

            output.Append(line);
            output.Append(eol);
        }

        if (disabled.Count == 0)
        {
            return new PluginsTxtUpdateResult(
                Updated: false,
                ManagedExternally: false,
                DisabledPlugins: Array.Empty<string>(),
                Message: "No active legacy MCM plugins were found in plugins.txt.");
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(pluginsTxtPath)) ?? ".";
        var tempPath = Path.Combine(directory, $"{Path.GetFileName(pluginsTxtPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, output.ToString(), encoding);
            File.Move(tempPath, pluginsTxtPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException ex)
            {
                Console.Error.WriteLine($"[LegacyMcm] Failed to delete temp file '{tempPath}': {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                Console.Error.WriteLine($"[LegacyMcm] Access denied deleting temp file '{tempPath}': {ex.Message}");
            }
            throw;
        }

        return new PluginsTxtUpdateResult(
            Updated: true,
            ManagedExternally: false,
            DisabledPlugins: disabled,
            Message: $"Disabled legacy MCM plugin(s) in plugins.txt: {string.Join(", ", disabled)}.");
    }

    private static bool IsManagedByExternalModManager(string pluginsTxtPath, out string reason)
    {
        try
        {
            var attributes = File.GetAttributes(pluginsTxtPath);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                reason = "plugins.txt is read-only and appears to be controlled by an external mod manager. Please disable the old MCM mod in your mod manager.";
                return true;
            }

            var fullPath = Path.GetFullPath(pluginsTxtPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                if (File.Exists(Path.Combine(directory, "modlist.txt")))
                {
                    reason = "plugins.txt is inside a Mod Organizer 2 profile directory. Please disable the old MCM mod directly in Mod Organizer 2.";
                    return true;
                }

                var parent = Directory.GetParent(directory);
                var grandParent = parent?.Parent;
                if ((parent is not null && File.Exists(Path.Combine(parent.FullName, "ModOrganizer.ini"))) ||
                    (grandParent is not null && File.Exists(Path.Combine(grandParent.FullName, "ModOrganizer.ini"))))
                {
                    reason = "plugins.txt is controlled by Mod Organizer 2. Please disable the old MCM mod directly in Mod Organizer 2.";
                    return true;
                }
            }
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"[LegacyMcm] Failed to inspect plugins.txt manager state for '{pluginsTxtPath}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"[LegacyMcm] Access denied inspecting plugins.txt manager state for '{pluginsTxtPath}': {ex.Message}");
        }

        reason = string.Empty;
        return false;
    }

    private static string BuildUserGuidance(
        IReadOnlyList<string> suppressedPlugins,
        IReadOnlyList<string> keptForMasterDependency,
        IReadOnlyList<string> suppressedArchives,
        IReadOnlyList<string> detectedLooseFiles,
        bool autoDisabledInPluginsTxt)
    {
        if (keptForMasterDependency.Count > 0)
        {
            var keptList = string.Join(", ", keptForMasterDependency);
            return $"Legacy MCM plugin ({keptList}) was kept in the load order because another mod lists it as a master, " +
                   "but its archives, F4SE DLL, SWF, scripts, and legacy quests/UI are suppressed. " +
                   "Garden Engine has a built-in Mod Configuration Menu — please disable the old MCM mod in your mod manager when possible.";
        }

        if (autoDisabledInPluginsTxt)
        {
            return "Legacy Fallout 4 MCM was suppressed and commented out in plugins.txt because Garden Engine has a built-in Mod Configuration Menu. " +
                   "Please also disable the old MCM mod in your mod manager.";
        }

        if (suppressedPlugins.Count > 0 || suppressedArchives.Count > 0 || detectedLooseFiles.Count > 0)
        {
            return "Legacy Fallout 4 MCM was detected and suppressed because Garden Engine has a built-in Mod Configuration Menu. " +
                   "Please disable the old MCM mod in your mod manager.";
        }

        return string.Empty;
    }

    private static string? FindFileCaseInsensitive(string root, string[] segments)
    {
        var current = root;
        try
        {
            for (var i = 0; i < segments.Length - 1; i++)
            {
                string? nextDir = null;
                foreach (var dir in Directory.EnumerateDirectories(current))
                {
                    if (string.Equals(Path.GetFileName(dir), segments[i], StringComparison.OrdinalIgnoreCase))
                    {
                        nextDir = dir;
                        break;
                    }
                }
                if (nextDir is null) return null;
                current = nextDir;
            }

            var targetFile = segments[^1];
            foreach (var file in Directory.EnumerateFiles(current))
            {
                if (string.Equals(Path.GetFileName(file), targetFile, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"[LegacyMcm] Failed to resolve relative path '{string.Join('/', segments)}' under '{root}': {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"[LegacyMcm] Access denied resolving relative path '{string.Join('/', segments)}' under '{root}': {ex.Message}");
        }

        return null;
    }

    private static IReadOnlyList<string> Dedupe(IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0) return Array.Empty<string>();
        var list = new List<string>(items.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item) && seen.Add(item))
                list.Add(item);
        }
        return list.Count == 0 ? Array.Empty<string>() : list;
    }

    private static IReadOnlyList<string>? Concat(IReadOnlyList<string> first, IReadOnlyList<string>? second)
    {
        if (second is null || second.Count == 0) return first;
        if (first.Count == 0) return second;
        var merged = new List<string>(first.Count + second.Count);
        merged.AddRange(first);
        merged.AddRange(second);
        return merged;
    }
}
