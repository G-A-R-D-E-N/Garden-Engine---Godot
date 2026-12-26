using OpenCommonwealth.Core.Mcm;
using OpenCommonwealth.Core.Mods.Bridge;

namespace OpenCommonwealth.Core.Mods;

public enum DetectedConfigKind
{
    McmJson = 0,
    Ini = 1,
    Toml = 2,
    Json = 3,
    McmKeybinds = 4,
}

public sealed record DetectedConfigFile(
    DetectedConfigKind Kind,
    string RelativePath,
    string FullPath);

public sealed record DetectedAssetCounts(
    int Textures,
    int Archives,
    int Meshes,
    int Scripts,
    int Sounds,
    int InterfaceFiles,
    int Dlls)
{
    public static DetectedAssetCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);

    public int TotalAssets => Textures + Archives + Meshes + Scripts + Sounds + InterfaceFiles + Dlls;

    public string FormatSummary()
    {
        if (TotalAssets == 0) return "no assets";

        var parts = new List<string>(7);
        AddPart(parts, Archives, "archive", "archives");
        AddPart(parts, Textures, "texture", "textures");
        AddPart(parts, Meshes, "mesh", "meshes");
        AddPart(parts, Scripts, "script", "scripts");
        AddPart(parts, Sounds, "sound", "sounds");
        AddPart(parts, InterfaceFiles, "interface file", "interface files");
        AddPart(parts, Dlls, "DLL", "DLLs");
        return string.Join(", ", parts);
    }

    private static void AddPart(List<string> parts, int count, string singular, string plural)
    {
        if (count <= 0) return;
        parts.Add(count == 1 ? $"1 {singular}" : $"{count} {plural}");
    }
}

public sealed record DetectedPluginInfo(
    string FileName,
    string FullPath,
    PluginFileKind Kind,
    int LoadOrderIndex,
    bool IsBaseMaster,
    IReadOnlyList<string> Masters,
    string Author,
    string Description,
    int RecordCount,
    bool Suppressed,
    bool KeptForMasterDependency);

public sealed record DetectedF4seDllInfo(
    string DllName,
    string RelativePath,
    string FullPath,
    F4seDllInspectionResult? Inspection,
    string BridgeStatus,
    string BridgeDetail,
    bool Suppressed);

public sealed record DetectedMod(
    string ModId,
    string ModName,
    string RootPath,
    bool IsVanillaDataFolder,
    int? NexusModId,
    IReadOnlyList<DetectedPluginInfo> Plugins,
    IReadOnlyList<DetectedF4seDllInfo> F4seDlls,
    IReadOnlyList<DetectedConfigFile> ConfigFiles,
    IReadOnlyList<string> ScriptNames,
    DetectedAssetCounts Assets,
    ModCompatibilityAction EffectiveAction,
    bool IsSuppressed,
    bool IsLegacyMcm,
    bool KeptForMasterDependency,
    string? SuppressionRuleId,
    string? SuppressionReason);

public sealed record ModDetectionSnapshot(
    int SessionId,
    DateTimeOffset CapturedAtUtc,
    string GameDataFolder,
    IReadOnlyList<string> ExistingDataRoots,
    IReadOnlyList<DetectedMod> Mods,
    ModCompatibilityReport? CompatibilityReport,
    LegacyMcmReport LegacyMcm)
{
    public static ModDetectionSnapshot Empty { get; } = new(
        SessionId: 0,
        CapturedAtUtc: DateTimeOffset.MinValue,
        GameDataFolder: string.Empty,
        ExistingDataRoots: Array.Empty<string>(),
        Mods: Array.Empty<DetectedMod>(),
        CompatibilityReport: ModCompatibilityReport.Empty,
        LegacyMcm: LegacyMcmReport.None);

    public DetectedMod? FindByPlugin(string pluginNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(pluginNameOrPath)) return null;
        var target = Path.GetFileName(pluginNameOrPath.Trim());
        foreach (var mod in Mods)
        {
            foreach (var plugin in mod.Plugins)
            {
                if (plugin.FileName.Equals(target, StringComparison.OrdinalIgnoreCase))
                    return mod;
            }
        }
        return null;
    }

    public DetectedMod? FindByModName(string modName)
    {
        if (string.IsNullOrWhiteSpace(modName)) return null;
        var target = modName.Trim();
        foreach (var mod in Mods)
        {
            if (mod.ModName.Equals(target, StringComparison.OrdinalIgnoreCase))
                return mod;
        }
        return null;
    }

    public DetectedMod? FindByDll(string dllNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(dllNameOrPath)) return null;
        var target = Path.GetFileName(dllNameOrPath.Trim());
        foreach (var mod in Mods)
        {
            foreach (var dll in mod.F4seDlls)
            {
                if (dll.DllName.Equals(target, StringComparison.OrdinalIgnoreCase))
                    return mod;
            }
        }
        return null;
    }

    public IReadOnlyList<DetectedMod> GetPluginlessMods() =>
        Mods.Where(m => m.Plugins.Count == 0).ToList();

    public IReadOnlyList<DetectedMod> GetSuppressedMods() =>
        Mods.Where(m => m.IsSuppressed).ToList();

    public IReadOnlyList<DetectedMod> GetF4seMods() =>
        Mods.Where(m => m.F4seDlls.Count > 0).ToList();
}

/// <summary>
/// Unified mod detection facade shared by F4SE bridge diagnostics and the built-in MCM runtime catalog.
/// Performs a single pass over existing data roots to aggregate plugins, F4SE DLLs, configs, scripts,
/// asset counts, compatibility suppression status, and live bridge load outcomes.
/// </summary>
public static class ModDetectionService
{
    public const long MaxConfigJsonBytes = 256 * 1024;

    private static readonly HashSet<string> BaseMasters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Fallout4.esm",
        "DLCRobot.esm",
        "DLCworkshop01.esm",
        "DLCCoast.esm",
        "DLCworkshop02.esm",
        "DLCworkshop03.esm",
        "DLCNukaWorld.esm",
    };

    private static readonly HashSet<string> SkippedIniNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "meta.ini",
        "mcm.ini",
        "ModConfigurationMenu.ini",
    };

    private static readonly string[] ArchiveExtensions = { ".ba2", ".bsa" };

    public static ModDetectionSnapshot BuildSnapshot(
        IReadOnlyList<string>? dataRoots,
        IReadOnlyList<string>? pluginPaths = null,
        string? gameDataFolder = null,
        ModCompatibilityReport? compatibilityReport = null,
        LegacyMcmReport? legacyMcm = null,
        int sessionId = 0,
        Func<string, (string Status, string Detail)>? bridgeStatusResolver = null,
        IReadOnlyList<F4seBridgeLoadResult>? bridgeResults = null,
        F4seBridgeHost? bridgeHost = null,
        bool inspectDlls = true)
    {
        var activeGameData = gameDataFolder?.Trim() ?? string.Empty;
        var activeLegacy = legacyMcm ?? LegacyMcmReport.None;
        var existingRoots = FilterExistingRoots(dataRoots);

        var loadOrderMap = BuildLoadOrderMap(pluginPaths);
        var suppressedModByRoot = BuildSuppressedModByRootMap(compatibilityReport);
        var suppressedPluginMap = BuildSuppressedPluginMap(compatibilityReport);
        var suppressedRoots = BuildPathSet(compatibilityReport?.SuppressedDataRoots);
        var legacySuppressedPlugins = new HashSet<string>(activeLegacy.SuppressedPlugins, StringComparer.OrdinalIgnoreCase);
        var legacyKeptPlugins = new HashSet<string>(activeLegacy.KeptForMasterDependency, StringComparer.OrdinalIgnoreCase);
        var bridgeResultByPath = new Dictionary<string, F4seBridgeLoadResult>(StringComparer.OrdinalIgnoreCase);
        var bridgeResultByName = new Dictionary<string, F4seBridgeLoadResult>(StringComparer.OrdinalIgnoreCase);
        if (bridgeResults is not null)
        {
            foreach (var result in bridgeResults)
            {
                if (!string.IsNullOrWhiteSpace(result.DllPath))
                    bridgeResultByPath[NormalizePath(result.DllPath)] = result;
                var fileName = Path.GetFileName(result.DllPath);
                if (!string.IsNullOrWhiteSpace(fileName))
                    bridgeResultByName[fileName] = result;
            }
        }

        var loadedHostByPath = new Dictionary<string, F4seLoadedPluginInfo>(StringComparer.OrdinalIgnoreCase);
        var quarantinedHostByPath = new Dictionary<string, F4seQuarantinedPluginInfo>(StringComparer.OrdinalIgnoreCase);
        if (bridgeHost is not null)
        {
            foreach (var loaded in bridgeHost.LoadedPlugins)
            {
                if (!string.IsNullOrWhiteSpace(loaded.DllPath))
                    loadedHostByPath[NormalizePath(loaded.DllPath)] = loaded;
            }
            foreach (var quarantined in bridgeHost.QuarantinedPlugins)
            {
                if (!string.IsNullOrWhiteSpace(quarantined.DllPath))
                    quarantinedHostByPath[NormalizePath(quarantined.DllPath)] = quarantined;
            }
        }

        var scannedRoots = existingRoots.Count > 0
            ? ModCompatibilityScanner.ScanDataRoots(existingRoots, activeGameData)
            : Array.Empty<ScannedModRoot>();

        var mods = new List<DetectedMod>(scannedRoots.Count);
        foreach (var scanned in scannedRoots)
        {
            var normRoot = NormalizePath(scanned.RootPath);
            suppressedModByRoot.TryGetValue(normRoot, out var suppressedModEntry);
            var isRootSuppressed = suppressedModEntry is not null || suppressedRoots.Contains(normRoot);

            var plugins = BuildPlugins(
                scanned,
                loadOrderMap,
                suppressedPluginMap,
                legacySuppressedPlugins,
                legacyKeptPlugins,
                isRootSuppressed);

            var hasLegacyPlugin = plugins.Any(p => LegacyMcmSuppression.IsLegacyMcmPlugin(p.FileName));
            var hasLegacyDll = scanned.DllNames.Any(d => d.Equals("mcm.dll", StringComparison.OrdinalIgnoreCase));
            var isLegacyMcm = !scanned.IsVanillaDataFolder &&
                              (hasLegacyPlugin || hasLegacyDll ||
                               string.Equals(suppressedModEntry?.RuleId, "mcm", StringComparison.OrdinalIgnoreCase));
            var keptForMasterDependency = !scanned.IsVanillaDataFolder && plugins.Any(p => p.KeptForMasterDependency);

            var f4seDlls = BuildDlls(
                scanned,
                isRootSuppressed,
                inspectDlls,
                bridgeStatusResolver,
                bridgeResultByPath,
                bridgeResultByName,
                loadedHostByPath,
                quarantinedHostByPath);

            var configFiles = DiscoverConfigFiles(scanned.RootPath);
            var assets = CountAssets(scanned);

            var suppressionRuleId = suppressedModEntry?.RuleId;
            var suppressionReason = suppressedModEntry?.Reason;
            if (!scanned.IsVanillaDataFolder)
            {
                if (suppressionRuleId is null && isLegacyMcm && (isRootSuppressed || plugins.Any(p => p.Suppressed) || f4seDlls.Any(d => d.Suppressed)))
                {
                    suppressionRuleId = "mcm";
                    suppressionReason = LegacyMcmSuppression.SuppressionReason;
                }
                else if (suppressionRuleId is null && plugins.Count > 0 && plugins.All(p => p.Suppressed))
                {
                    var firstMatch = plugins
                        .Select(p => suppressedPluginMap.TryGetValue(p.FileName, out var e) ? e : null)
                        .FirstOrDefault(e => e is not null);
                    if (firstMatch is not null)
                    {
                        suppressionRuleId = firstMatch.RuleId;
                        suppressionReason = firstMatch.Reason;
                    }
                }
            }

            var isSuppressed = scanned.IsVanillaDataFolder
                ? isRootSuppressed
                : isRootSuppressed ||
                  (isLegacyMcm && (f4seDlls.Any(d => d.Suppressed) || plugins.Any(p => p.Suppressed))) ||
                  (plugins.Count > 0 && plugins.All(p => p.Suppressed)) ||
                  (plugins.Count == 0 && f4seDlls.Count > 0 && f4seDlls.All(d => d.Suppressed));

            var effectiveAction = DetermineEffectiveAction(
                isSuppressed,
                suppressionRuleId,
                f4seDlls);

            var modId = BuildModId(scanned);
            mods.Add(new DetectedMod(
                ModId: modId,
                ModName: scanned.ModName,
                RootPath: scanned.RootPath,
                IsVanillaDataFolder: scanned.IsVanillaDataFolder,
                NexusModId: scanned.NexusModId,
                Plugins: plugins,
                F4seDlls: f4seDlls,
                ConfigFiles: configFiles,
                ScriptNames: scanned.ScriptNames,
                Assets: assets,
                EffectiveAction: effectiveAction,
                IsSuppressed: isSuppressed,
                IsLegacyMcm: isLegacyMcm,
                KeptForMasterDependency: keptForMasterDependency,
                SuppressionRuleId: suppressionRuleId,
                SuppressionReason: suppressionReason));
        }

        return new ModDetectionSnapshot(
            SessionId: sessionId,
            CapturedAtUtc: DateTimeOffset.UtcNow,
            GameDataFolder: activeGameData,
            ExistingDataRoots: existingRoots,
            Mods: mods,
            CompatibilityReport: compatibilityReport ?? ModCompatibilityReport.Empty,
            LegacyMcm: activeLegacy);
    }

    private static List<string> FilterExistingRoots(IReadOnlyList<string>? dataRoots)
    {
        var result = new List<string>();
        if (dataRoots is null || dataRoots.Count == 0) return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var trimmed = Path.TrimEndingDirectorySeparator(root.Trim());
            if (!Directory.Exists(trimmed)) continue;
            if (seen.Add(NormalizePath(trimmed)))
                result.Add(trimmed);
        }

        return result;
    }

    private static Dictionary<string, int> BuildLoadOrderMap(IReadOnlyList<string>? pluginPaths)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (pluginPaths is null) return map;

        for (var i = 0; i < pluginPaths.Count; i++)
        {
            var path = pluginPaths[i];
            if (string.IsNullOrWhiteSpace(path)) continue;
            var fileName = Path.GetFileName(path.Trim());
            if (!string.IsNullOrEmpty(fileName) && !map.ContainsKey(fileName))
                map[fileName] = i;
        }

        return map;
    }

    private static Dictionary<string, SuppressedModEntry> BuildSuppressedModByRootMap(ModCompatibilityReport? report)
    {
        var map = new Dictionary<string, SuppressedModEntry>(StringComparer.OrdinalIgnoreCase);
        if (report is null) return map;

        foreach (var entry in report.SuppressedMods)
        {
            if (!string.IsNullOrWhiteSpace(entry.RootPath))
                map[NormalizePath(entry.RootPath)] = entry;
        }

        return map;
    }

    private static Dictionary<string, SuppressedPluginEntry> BuildSuppressedPluginMap(ModCompatibilityReport? report)
    {
        var map = new Dictionary<string, SuppressedPluginEntry>(StringComparer.OrdinalIgnoreCase);
        if (report is null) return map;

        foreach (var entry in report.SuppressedPlugins)
        {
            if (!string.IsNullOrWhiteSpace(entry.PluginName))
                map[entry.PluginName] = entry;
        }

        return map;
    }

    private static HashSet<string> BuildPathSet(IReadOnlyList<string>? paths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (paths is null) return set;

        foreach (var path in paths)
        {
            if (!string.IsNullOrWhiteSpace(path))
                set.Add(NormalizePath(path));
        }

        return set;
    }

    private static IReadOnlyList<DetectedPluginInfo> BuildPlugins(
        ScannedModRoot scanned,
        Dictionary<string, int> loadOrderMap,
        Dictionary<string, SuppressedPluginEntry> suppressedPluginMap,
        HashSet<string> legacySuppressedPlugins,
        HashSet<string> legacyKeptPlugins,
        bool isRootSuppressed)
    {
        if (scanned.PluginNames.Count == 0) return Array.Empty<DetectedPluginInfo>();

        var result = new List<DetectedPluginInfo>(scanned.PluginNames.Count);
        foreach (var pluginName in scanned.PluginNames)
        {
            var fullPath = Path.Combine(scanned.RootPath, pluginName);
            var header = PluginHeaderReader.Read(fullPath);
            var kind = PluginHeaderReader.KindOf(pluginName, header);
            var loadIndex = loadOrderMap.TryGetValue(pluginName, out var idx) ? idx : -1;
            var isBaseMaster = BaseMasters.Contains(pluginName);
            var keptForMaster = legacyKeptPlugins.Contains(pluginName);
            var suppressed = !keptForMaster &&
                             (isRootSuppressed ||
                              suppressedPluginMap.ContainsKey(pluginName) ||
                              legacySuppressedPlugins.Contains(pluginName));

            result.Add(new DetectedPluginInfo(
                FileName: pluginName,
                FullPath: fullPath,
                Kind: kind,
                LoadOrderIndex: loadIndex,
                IsBaseMaster: isBaseMaster,
                Masters: header.IsValid ? header.Masters : Array.Empty<string>(),
                Author: header.IsValid ? header.Author : string.Empty,
                Description: header.IsValid ? header.Description : string.Empty,
                RecordCount: header.IsValid ? header.RecordCount : -1,
                Suppressed: suppressed,
                KeptForMasterDependency: keptForMaster));
        }

        return result;
    }

    private static IReadOnlyList<DetectedF4seDllInfo> BuildDlls(
        ScannedModRoot scanned,
        bool isRootSuppressed,
        bool inspectDlls,
        Func<string, (string Status, string Detail)>? bridgeStatusResolver,
        Dictionary<string, F4seBridgeLoadResult> bridgeResultByPath,
        Dictionary<string, F4seBridgeLoadResult> bridgeResultByName,
        Dictionary<string, F4seLoadedPluginInfo> loadedHostByPath,
        Dictionary<string, F4seQuarantinedPluginInfo> quarantinedHostByPath)
    {
        if (scanned.DllRelativePaths.Count == 0) return Array.Empty<DetectedF4seDllInfo>();

        var catalog = ModCompatibilityCatalog.Default;
        var result = new List<DetectedF4seDllInfo>(scanned.DllRelativePaths.Count);

        for (var i = 0; i < scanned.DllRelativePaths.Count; i++)
        {
            var relPath = scanned.DllRelativePaths[i].Replace('\\', '/');
            var dllName = i < scanned.DllNames.Count ? scanned.DllNames[i] : Path.GetFileName(relPath);
            var fullPath = Path.Combine(scanned.RootPath, relPath.Replace('/', Path.DirectorySeparatorChar));
            var normPath = NormalizePath(fullPath);

            var inspection = inspectDlls && File.Exists(fullPath)
                ? F4seDllInspector.InspectFile(fullPath)
                : null;

            var ruleSuppressed = IsDllSuppressedByCatalog(dllName, relPath, catalog);
            var suppressed = isRootSuppressed || ruleSuppressed;

            var (status, detail) = ResolveBridgeStatus(
                dllName,
                fullPath,
                normPath,
                inspection,
                suppressed,
                bridgeStatusResolver,
                bridgeResultByPath,
                bridgeResultByName,
                loadedHostByPath,
                quarantinedHostByPath);

            result.Add(new DetectedF4seDllInfo(
                DllName: dllName,
                RelativePath: relPath,
                FullPath: fullPath,
                Inspection: inspection,
                BridgeStatus: status,
                BridgeDetail: detail,
                Suppressed: suppressed || string.Equals(status, "Suppressed", StringComparison.OrdinalIgnoreCase)));
        }

        return result;
    }

    private static (string Status, string Detail) ResolveBridgeStatus(
        string dllName,
        string fullPath,
        string normPath,
        F4seDllInspectionResult? inspection,
        bool suppressed,
        Func<string, (string Status, string Detail)>? bridgeStatusResolver,
        Dictionary<string, F4seBridgeLoadResult> bridgeResultByPath,
        Dictionary<string, F4seBridgeLoadResult> bridgeResultByName,
        Dictionary<string, F4seLoadedPluginInfo> loadedHostByPath,
        Dictionary<string, F4seQuarantinedPluginInfo> quarantinedHostByPath)
    {
        if (bridgeStatusResolver is not null)
        {
            var resolved = bridgeStatusResolver(fullPath);
            if (!string.IsNullOrWhiteSpace(resolved.Status))
                return (resolved.Status, resolved.Detail ?? string.Empty);
        }

        if (bridgeResultByPath.TryGetValue(normPath, out var bridgeResult) ||
            bridgeResultByName.TryGetValue(dllName, out bridgeResult))
        {
            var status = bridgeResult.Outcome switch
            {
                F4seBridgeLoadOutcome.Loaded => "Loaded",
                F4seBridgeLoadOutcome.QuarantinedSehFault => "QuarantinedSehFault",
                F4seBridgeLoadOutcome.Rejected => "Rejected",
                F4seBridgeLoadOutcome.RefusedByPolicy => "Suppressed",
                F4seBridgeLoadOutcome.PlatformNotSupported => "Unsupported",
                _ => "NotLoaded",
            };
            return (status, bridgeResult.Reason);
        }

        if (loadedHostByPath.TryGetValue(normPath, out var loaded))
            return ("Loaded", $"Loaded '{loaded.Name}' v{loaded.Version}.");

        if (quarantinedHostByPath.TryGetValue(normPath, out var quarantined))
            return ("QuarantinedSehFault", quarantined.Reason);

        if (suppressed)
            return ("Suppressed", "Suppressed by mod compatibility policy.");

        if (inspection is not null &&
            (!inspection.IsValidPe ||
             inspection.Machine != PeMachineKind.X64 ||
             !inspection.IsPe32Plus ||
             inspection.Kind is F4seDllKind.PreloaderOrInjector or F4seDllKind.WrongGameSkse or F4seDllKind.NonF4seDll))
        {
            return ("Unsupported", inspection.FormatSummary());
        }

        return ("NotLoaded", string.Empty);
    }

    private static bool IsDllSuppressedByCatalog(string dllName, string relPath, ModCompatibilityCatalog catalog)
    {
        foreach (var rule in catalog.Rules)
        {
            if (rule.Action is not (ModCompatibilityAction.SuppressRedundant or ModCompatibilityAction.EmulateBuiltIn))
                continue;

            if (rule.DllNames.Any(d => d.Equals(dllName, StringComparison.OrdinalIgnoreCase)))
                return true;

            if (rule.FileGlobs.Any(g =>
                    ModCompatibilityCatalog.MatchesGlob(relPath, g) ||
                    ModCompatibilityCatalog.MatchesGlob(dllName, g)))
            {
                return true;
            }
        }

        return false;
    }

    private static ModCompatibilityAction DetermineEffectiveAction(
        bool isSuppressed,
        string? suppressionRuleId,
        IReadOnlyList<DetectedF4seDllInfo> f4seDlls)
    {
        if (isSuppressed)
        {
            if (suppressionRuleId is not null)
            {
                var matchedRule = ModCompatibilityCatalog.Default.Rules
                    .FirstOrDefault(r => r.Id.Equals(suppressionRuleId, StringComparison.OrdinalIgnoreCase));
                if (matchedRule is { Action: ModCompatibilityAction.EmulateBuiltIn })
                    return ModCompatibilityAction.EmulateBuiltIn;
            }
            return ModCompatibilityAction.SuppressRedundant;
        }

        if (f4seDlls.Any(d => !d.Suppressed))
            return ModCompatibilityAction.WarnUnsupportedDll;

        return ModCompatibilityAction.Allow;
    }

    private static IReadOnlyList<DetectedConfigFile> DiscoverConfigFiles(string rootPath)
    {
        var results = new List<DetectedConfigFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfValid(DetectedConfigKind kind, string fullPath)
        {
            if (!File.Exists(fullPath)) return;
            var fileName = Path.GetFileName(fullPath);
            if (kind == DetectedConfigKind.Ini && SkippedIniNames.Contains(fileName))
                return;

            if (kind is DetectedConfigKind.McmJson or DetectedConfigKind.McmKeybinds or DetectedConfigKind.Json)
            {
                try
                {
                    if (new FileInfo(fullPath).Length > MaxConfigJsonBytes)
                        return;
                }
                catch (IOException)
                {
                    return;
                }
                catch (UnauthorizedAccessException)
                {
                    return;
                }
            }

            var rel = Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/');
            if (seen.Add(rel))
                results.Add(new DetectedConfigFile(kind, rel, fullPath));
        }

        // 1. MCM/Config/*/config.json
        var mcmConfigDir = FindDirectoryCaseInsensitive(rootPath, "MCM", "Config");
        if (mcmConfigDir is not null)
        {
            foreach (var subDir in SafeEnumerateDirectories(mcmConfigDir))
            {
                foreach (var file in SafeEnumerateFiles(subDir))
                {
                    var name = Path.GetFileName(file);
                    if (string.Equals(name, "config.json", StringComparison.OrdinalIgnoreCase))
                        AddIfValid(DetectedConfigKind.McmJson, file);
                    else if (string.Equals(name, "keybinds.json", StringComparison.OrdinalIgnoreCase))
                        AddIfValid(DetectedConfigKind.McmKeybinds, file);
                }
            }
        }

        // 2. Top-level config files (.ini, .toml, .json)
        ScanConfigDirectory(rootPath, AddIfValid);

        // 3. Common config subdirectories
        ScanConfigDirectory(FindDirectoryCaseInsensitive(rootPath, "F4SE", "Plugins"), AddIfValid);
        ScanConfigDirectory(FindDirectoryCaseInsensitive(rootPath, "MCM", "Settings"), AddIfValid);
        ScanConfigDirectory(FindDirectoryCaseInsensitive(rootPath, "Config"), AddIfValid);

        return results.Count == 0 ? Array.Empty<DetectedConfigFile>() : results;
    }

    private static void ScanConfigDirectory(string? dir, Action<DetectedConfigKind, string> addIfValid)
    {
        if (dir is null) return;
        foreach (var file in SafeEnumerateFiles(dir))
        {
            var ext = Path.GetExtension(file);
            if (ext.Equals(".ini", StringComparison.OrdinalIgnoreCase))
                addIfValid(DetectedConfigKind.Ini, file);
            else if (ext.Equals(".toml", StringComparison.OrdinalIgnoreCase))
                addIfValid(DetectedConfigKind.Toml, file);
            else if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
                addIfValid(DetectedConfigKind.Json, file);
        }
    }

    private static DetectedAssetCounts CountAssets(ScannedModRoot scanned)
    {
        var archives = 0;
        foreach (var file in SafeEnumerateFiles(scanned.RootPath))
        {
            var ext = Path.GetExtension(file);
            if (ArchiveExtensions.Any(a => ext.Equals(a, StringComparison.OrdinalIgnoreCase)))
                archives++;
        }

        var textures = CountFilesRecursive(FindDirectoryCaseInsensitive(scanned.RootPath, "Textures"));
        var meshes = CountFilesRecursive(FindDirectoryCaseInsensitive(scanned.RootPath, "Meshes"));
        var scripts = scanned.ScriptNames.Count;
        var sounds = CountFilesRecursive(FindDirectoryCaseInsensitive(scanned.RootPath, "Sound")) +
                     CountFilesRecursive(FindDirectoryCaseInsensitive(scanned.RootPath, "Sounds"));
        var interfaceFiles = CountFilesRecursive(FindDirectoryCaseInsensitive(scanned.RootPath, "Interface"));
        var dlls = scanned.DllNames.Count;

        if (textures == 0 && archives == 0 && meshes == 0 && scripts == 0 &&
            sounds == 0 && interfaceFiles == 0 && dlls == 0)
        {
            return DetectedAssetCounts.Empty;
        }

        return new DetectedAssetCounts(textures, archives, meshes, scripts, sounds, interfaceFiles, dlls);
    }

    private static int CountFilesRecursive(string? dir)
    {
        if (dir is null) return 0;
        try
        {
            var count = 0;
            foreach (var _ in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                count++;
            return count;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir).ToList();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string dir)
    {
        try
        {
            return Directory.EnumerateDirectories(dir).ToList();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private static string? FindDirectoryCaseInsensitive(string root, params string[] segments)
    {
        var current = root;
        try
        {
            foreach (var segment in segments)
            {
                string? next = null;
                foreach (var dir in Directory.EnumerateDirectories(current))
                {
                    if (string.Equals(Path.GetFileName(dir), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        next = dir;
                        break;
                    }
                }

                if (next is null) return null;
                current = next;
            }

            return current;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string BuildModId(ScannedModRoot scanned)
    {
        if (scanned.IsVanillaDataFolder)
            return "vanilla:data";
        if (scanned.NexusModId is { } nexusId)
            return $"nexus:{nexusId}";
        return $"mod:{scanned.ModName.Trim().ToLowerInvariant()}";
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (ArgumentException)
        {
            return Path.TrimEndingDirectorySeparator(path.Trim());
        }
    }
}
