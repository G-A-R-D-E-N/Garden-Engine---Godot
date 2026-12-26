namespace OpenCommonwealth.Core.Mods;

public sealed record SuppressedModEntry(
    string ModName,
    string RootPath,
    string RuleId,
    string DisplayName,
    string Reason,
    bool Overridden,
    IReadOnlyList<string> MatchedSignals);

public sealed record SuppressedPluginEntry(
    string PluginName,
    string? PluginPath,
    string RuleId,
    string DisplayName,
    string Reason,
    bool Overridden);

public sealed record UnsupportedDllEntry(
    string ModName,
    string RootPath,
    string DllName,
    string RelativePath,
    string Warning);

public sealed record ModCompatibilityReport(
    IReadOnlyList<SuppressedModEntry> SuppressedMods,
    IReadOnlyList<SuppressedPluginEntry> SuppressedPlugins,
    IReadOnlyList<string> SuppressedDataRoots,
    IReadOnlyList<string> SuppressedScriptPrefixes,
    IReadOnlyList<UnsupportedDllEntry> UnsupportedDlls,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<SuppressedModEntry>? EmulatedMods = null)
{
    public static ModCompatibilityReport Empty { get; } = new(
        Array.Empty<SuppressedModEntry>(),
        Array.Empty<SuppressedPluginEntry>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<UnsupportedDllEntry>(),
        Array.Empty<string>(),
        Array.Empty<SuppressedModEntry>());

    public bool HasFindings =>
        SuppressedMods.Count > 0 ||
        SuppressedPlugins.Count > 0 ||
        UnsupportedDlls.Count > 0 ||
        Warnings.Count > 0 ||
        (EmulatedMods is { Count: > 0 });

    public bool IsScriptSuppressed(string? scriptNameOrPath) =>
        ModCompatibilityFilter.IsScriptSuppressed(scriptNameOrPath, SuppressedScriptPrefixes);
}

public sealed record ModCompatibilityFilterResult(
    IReadOnlyList<string> KeptDataRoots,
    IReadOnlyList<string> KeptLoadOrder,
    IReadOnlyDictionary<string, string> KeptResolvedPlugins,
    IReadOnlyList<string> KeptPluginPaths,
    ModCompatibilityReport Report);

public static class ModCompatibilityFilter
{
    public static ModCompatibilityFilterResult Filter(
        IReadOnlyList<string> dataRoots,
        IReadOnlyList<string> loadOrder,
        IReadOnlyDictionary<string, string>? resolvedPlugins = null,
        string? gameDataFolder = null,
        ModCompatibilityCatalog? catalog = null,
        ModCompatibilityOverrideStore? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);
        ArgumentNullException.ThrowIfNull(loadOrder);

        var activeCatalog = catalog ?? ModCompatibilityCatalog.Default;
        var activeOverrides = overrides ?? ModCompatibilityOverrideStore.Empty;
        var scannedRoots = ModCompatibilityScanner.ScanDataRoots(dataRoots, gameDataFolder);

        var keptDataRoots = new List<string>(dataRoots.Count);
        var suppressedMods = new List<SuppressedModEntry>();
        var emulatedMods = new List<SuppressedModEntry>();
        var suppressedPlugins = new List<SuppressedPluginEntry>();
        var suppressedPluginNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var suppressedPluginMap = new Dictionary<string, SuppressedPluginEntry>(StringComparer.OrdinalIgnoreCase);
        var forceAllowedPluginNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var forceAllowedRoots = new List<string>();
        var suppressedDataRoots = new List<string>();
        var suppressedScriptPrefixes = new List<string>();
        var suppressedScriptPrefixSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsupportedDlls = new List<UnsupportedDllEntry>();
        var warnings = new List<string>();

        void AddScriptPrefixes(IEnumerable<string> prefixes)
        {
            foreach (var prefix in prefixes)
            {
                if (!string.IsNullOrWhiteSpace(prefix) && suppressedScriptPrefixSet.Add(prefix))
                    suppressedScriptPrefixes.Add(prefix);
            }
        }

        void RecordSuppressedPlugin(string pluginName, string? pluginPath, string ruleId, string displayName, string reason, bool overridden)
        {
            if (ModCompatibilityCatalog.IsProtectedPlugin(pluginName)) return;
            if (!suppressedPluginNames.Add(pluginName)) return;
            var entry = new SuppressedPluginEntry(pluginName, pluginPath, ruleId, displayName, reason, overridden);
            suppressedPlugins.Add(entry);
            suppressedPluginMap[pluginName] = entry;
        }

        foreach (var root in scannedRoots)
        {
            if (root.IsVanillaDataFolder)
            {
                keptDataRoots.Add(root.RootPath);
                EvaluateVanillaRoot(
                    root, activeCatalog, activeOverrides,
                    suppressedMods, emulatedMods, unsupportedDlls, warnings,
                    RecordSuppressedPlugin, AddScriptPrefixes,
                    plugin => forceAllowedPluginNames.Add(plugin));
                continue;
            }

            var hasProtectedPlugin = root.PluginNames.Any(ModCompatibilityCatalog.IsProtectedPlugin);
            var matchedRules = MatchRulesForModRoot(root, activeCatalog);
            var primarySuppressRule = matchedRules
                .FirstOrDefault(m => m.Rule.Action == ModCompatibilityAction.SuppressRedundant);

            var overrideKeys = CollectModOverrideKeys(root, matchedRules.Select(m => m.Rule));
            var hasOverride = activeOverrides.TryGetEffectiveOverride(overrideKeys, out var effectiveOverride);

            var shouldSuppressMod = false;
            var suppressedByOverride = false;
            ModCompatibilityRule? appliedRule = null;
            IReadOnlyList<string> signals = Array.Empty<string>();

            if (!hasProtectedPlugin)
            {
                if (hasOverride && effectiveOverride is not null)
                {
                    if (effectiveOverride.Action == ModCompatibilityOverrideAction.ForceSuppress)
                    {
                        shouldSuppressMod = true;
                        suppressedByOverride = true;
                        appliedRule = primarySuppressRule.Rule;
                        signals = (IReadOnlyList<string>?)primarySuppressRule.Signals ?? new[] { $"override:{effectiveOverride.Key}" };
                    }
                    else if (effectiveOverride.Action == ModCompatibilityOverrideAction.ForceAllow)
                    {
                        shouldSuppressMod = false;
                        forceAllowedRoots.Add(root.RootPath);
                        foreach (var plugin in root.PluginNames)
                            forceAllowedPluginNames.Add(plugin);
                    }
                }
                else if (primarySuppressRule.Rule is not null)
                {
                    shouldSuppressMod = true;
                    appliedRule = primarySuppressRule.Rule;
                    signals = primarySuppressRule.Signals;
                }
            }

            if (shouldSuppressMod)
            {
                var ruleId = appliedRule?.Id ?? "user-override";
                var displayName = appliedRule?.DisplayName ?? root.ModName;
                var reason = !string.IsNullOrWhiteSpace(effectiveOverride?.Reason)
                    ? effectiveOverride!.Reason!
                    : appliedRule?.Reason ?? "Suppressed by user override.";

                suppressedDataRoots.Add(root.RootPath);
                suppressedMods.Add(new SuppressedModEntry(
                    root.ModName, root.RootPath, ruleId, displayName, reason, suppressedByOverride, signals));

                foreach (var plugin in root.PluginNames)
                {
                    var fullPath = Path.Combine(root.RootPath, plugin);
                    RecordSuppressedPlugin(plugin, fullPath, ruleId, displayName, reason, suppressedByOverride);
                }

                if (appliedRule is not null)
                    AddScriptPrefixes(appliedRule.ScriptPrefixes);
                continue;
            }

            // Mod is kept enabled. Never disable or strip a mod due to an unknown F4SE DLL,
            // and never load the DLL — record a warning for every unknown F4SE DLL.
            keptDataRoots.Add(root.RootPath);
            foreach (var emulateMatch in matchedRules.Where(m => m.Rule.Action == ModCompatibilityAction.EmulateBuiltIn))
            {
                emulatedMods.Add(new SuppressedModEntry(
                    root.ModName,
                    root.RootPath,
                    emulateMatch.Rule.Id,
                    emulateMatch.Rule.DisplayName,
                    emulateMatch.Rule.Reason,
                    Overridden: false,
                    MatchedSignals: emulateMatch.Signals));
            }
            RecordUnknownF4seDlls(root, activeCatalog, unsupportedDlls, warnings);
        }

        // Also evaluate plugins in loadOrder directly (handles plugins in vanilla Data or unresolved roots).
        foreach (var pluginName in loadOrder)
        {
            if (string.IsNullOrWhiteSpace(pluginName)) continue;
            if (ModCompatibilityCatalog.IsProtectedPlugin(pluginName)) continue;
            if (suppressedPluginNames.Contains(pluginName)) continue;
            if (forceAllowedPluginNames.Contains(pluginName)) continue;

            string? pluginPath = null;
            resolvedPlugins?.TryGetValue(pluginName, out pluginPath);

            if (!string.IsNullOrWhiteSpace(pluginPath))
            {
                var pluginDir = Path.GetDirectoryName(pluginPath);
                if (!string.IsNullOrWhiteSpace(pluginDir) &&
                    forceAllowedRoots.Any(r => ModCompatibilityScanner.SamePath(pluginDir, r)))
                {
                    continue;
                }
            }

            var matchedRule = FindRuleByPluginName(pluginName, activeCatalog);
            var overrideKeysList = new List<string> { pluginName };
            if (matchedRule is not null)
                overrideKeysList.Add(matchedRule.Id);
            if (!string.IsNullOrWhiteSpace(pluginPath))
            {
                var pluginDir = Path.GetDirectoryName(pluginPath);
                if (!string.IsNullOrWhiteSpace(pluginDir))
                {
                    var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginDir));
                    if (!string.IsNullOrWhiteSpace(folderName))
                        overrideKeysList.Add(folderName);
                }
            }

            if (activeOverrides.TryGetEffectiveOverride(overrideKeysList, out var ov) && ov is not null)
            {
                if (ov.Action == ModCompatibilityOverrideAction.ForceAllow)
                    continue;

                if (ov.Action == ModCompatibilityOverrideAction.ForceSuppress)
                {
                    var reason = !string.IsNullOrWhiteSpace(ov.Reason)
                        ? ov.Reason!
                        : matchedRule?.Reason ?? "Suppressed by user override.";
                    RecordSuppressedPlugin(
                        pluginName, pluginPath,
                        matchedRule?.Id ?? "user-override",
                        matchedRule?.DisplayName ?? pluginName,
                        reason, overridden: true);
                    if (matchedRule is not null)
                        AddScriptPrefixes(matchedRule.ScriptPrefixes);
                    continue;
                }
            }

            if (matchedRule is not null && matchedRule.Action == ModCompatibilityAction.SuppressRedundant)
            {
                RecordSuppressedPlugin(
                    pluginName, pluginPath,
                    matchedRule.Id, matchedRule.DisplayName, matchedRule.Reason, overridden: false);
                AddScriptPrefixes(matchedRule.ScriptPrefixes);
            }
        }

        var keptLoadOrder = new List<string>(loadOrder.Count);
        var keptResolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keptPluginPaths = new List<string>(loadOrder.Count);

        foreach (var pluginName in loadOrder)
        {
            if (suppressedPluginNames.Contains(pluginName)) continue;
            keptLoadOrder.Add(pluginName);

            if (resolvedPlugins is not null && resolvedPlugins.TryGetValue(pluginName, out var path))
            {
                keptResolved[pluginName] = path;
                keptPluginPaths.Add(path);
            }
            else if (!string.IsNullOrWhiteSpace(gameDataFolder))
            {
                var candidate = Path.Combine(gameDataFolder, pluginName);
                if (File.Exists(candidate))
                {
                    keptResolved[pluginName] = candidate;
                    keptPluginPaths.Add(candidate);
                }
            }
        }

        // Guard: preserve any suppressed plugin that is required as a master by a kept active plugin
        // so auto-suppression never breaks a modlist's master dependencies.
        if (suppressedPluginNames.Count > 0)
        {
            var neededMasters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pluginName in keptLoadOrder)
            {
                if (!keptResolved.TryGetValue(pluginName, out var pluginPath)) continue;
                var masters = ReadPluginMasters(pluginPath);
                foreach (var master in masters)
                {
                    if (suppressedPluginMap.TryGetValue(master, out var sup))
                    {
                        neededMasters.Add(master);
                        warnings.Add(
                            $"Plugin '{pluginName}' requires '{master}' ({sup.DisplayName}) as a master; " +
                            "kept the master loaded automatically to preserve load order integrity.");
                    }
                }
            }

            if (neededMasters.Count > 0)
            {
                foreach (var master in neededMasters)
                {
                    suppressedPluginNames.Remove(master);
                    suppressedPluginMap.Remove(master);
                }

                suppressedPlugins.RemoveAll(p => neededMasters.Contains(p.PluginName));

                keptLoadOrder.Clear();
                keptResolved.Clear();
                keptPluginPaths.Clear();
                foreach (var pluginName in loadOrder)
                {
                    if (suppressedPluginNames.Contains(pluginName)) continue;
                    keptLoadOrder.Add(pluginName);

                    if (resolvedPlugins is not null && resolvedPlugins.TryGetValue(pluginName, out var path))
                    {
                        keptResolved[pluginName] = path;
                        keptPluginPaths.Add(path);
                    }
                    else if (!string.IsNullOrWhiteSpace(gameDataFolder))
                    {
                        var candidate = Path.Combine(gameDataFolder, pluginName);
                        if (File.Exists(candidate))
                        {
                            keptResolved[pluginName] = candidate;
                            keptPluginPaths.Add(candidate);
                        }
                    }
                }
            }
        }

        var report = new ModCompatibilityReport(
            SuppressedMods: suppressedMods,
            SuppressedPlugins: suppressedPlugins,
            SuppressedDataRoots: suppressedDataRoots,
            SuppressedScriptPrefixes: suppressedScriptPrefixes,
            UnsupportedDlls: unsupportedDlls,
            Warnings: warnings,
            EmulatedMods: emulatedMods);

        return new ModCompatibilityFilterResult(
            KeptDataRoots: keptDataRoots,
            KeptLoadOrder: keptLoadOrder,
            KeptResolvedPlugins: keptResolved,
            KeptPluginPaths: keptPluginPaths,
            Report: report);
    }

    private static IReadOnlyList<string> ReadPluginMasters(string pluginPath)
    {
        if (string.IsNullOrWhiteSpace(pluginPath) || !File.Exists(pluginPath))
            return Array.Empty<string>();
        try
        {
            using var stream = File.OpenRead(pluginPath);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 24) return Array.Empty<string>();
            var typeBytes = reader.ReadBytes(4);
            if (typeBytes[0] != (byte)'T' || typeBytes[1] != (byte)'E' || typeBytes[2] != (byte)'S' || typeBytes[3] != (byte)'4')
                return Array.Empty<string>();
            var dataSize = reader.ReadUInt32();
            stream.Position = 24;
            var end = Math.Min(stream.Length, 24L + dataSize);
            var masters = new List<string>();
            while (stream.Position + 6 <= end)
            {
                var sub = reader.ReadBytes(4);
                var len = reader.ReadUInt16();
                if (stream.Position + len > end) break;
                var payload = reader.ReadBytes(len);
                if (sub[0] == (byte)'M' && sub[1] == (byte)'A' && sub[2] == (byte)'S' && sub[3] == (byte)'T' && len > 0)
                {
                    var trimmedLen = payload[^1] == 0 ? len - 1 : len;
                    var name = System.Text.Encoding.UTF8.GetString(payload, 0, trimmedLen).Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                        masters.Add(name);
                }
            }
            return masters.Count == 0 ? Array.Empty<string>() : masters;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    public static ModCompatibilityFilterResult FilterDataRoots(
        IReadOnlyList<string> dataRoots,
        string? gameDataFolder = null,
        ModCompatibilityCatalog? catalog = null,
        ModCompatibilityOverrideStore? overrides = null) =>
        Filter(dataRoots, Array.Empty<string>(), null, gameDataFolder, catalog, overrides);

    public static ModCompatibilityFilterResult FilterVanilla(
        string dataFolder,
        IReadOnlyList<string> loadOrder,
        ModCompatibilityCatalog? catalog = null,
        ModCompatibilityOverrideStore? overrides = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        ArgumentNullException.ThrowIfNull(loadOrder);

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in loadOrder)
        {
            var path = Path.Combine(dataFolder, plugin);
            if (File.Exists(path))
                resolved[plugin] = path;
        }

        return Filter(new[] { dataFolder }, loadOrder, resolved, dataFolder, catalog, overrides);
    }

    public static bool IsScriptSuppressed(string? scriptNameOrPath, IReadOnlyList<string>? suppressedPrefixes)
    {
        if (string.IsNullOrWhiteSpace(scriptNameOrPath) || suppressedPrefixes is null || suppressedPrefixes.Count == 0)
            return false;

        var normalized = scriptNameOrPath.Trim().Replace('\\', '/');
        if (normalized.StartsWith("Scripts/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Scripts/".Length..];
        if (normalized.EndsWith(".pex", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];

        var fileName = Path.GetFileName(normalized);
        foreach (var prefix in suppressedPrefixes)
        {
            if (string.IsNullOrWhiteSpace(prefix)) continue;
            if (normalized.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(prefix + ":", StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void EvaluateVanillaRoot(
        ScannedModRoot root,
        ModCompatibilityCatalog catalog,
        ModCompatibilityOverrideStore overrides,
        List<SuppressedModEntry> suppressedMods,
        List<SuppressedModEntry> emulatedMods,
        List<UnsupportedDllEntry> unsupportedDlls,
        List<string> warnings,
        Action<string, string?, string, string, string, bool> recordSuppressedPlugin,
        Action<IEnumerable<string>> addScriptPrefixes,
        Action<string> recordForceAllowedPlugin)
    {
        var knownSuppressedDlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in catalog.Rules)
        {
            if (rule.Action == ModCompatibilityAction.EmulateBuiltIn)
            {
                var emulatedSignals = MatchRuleSignalsForVanilla(root, rule);
                if (emulatedSignals.Count > 0)
                {
                    emulatedMods.Add(new SuppressedModEntry(
                        ModName: rule.DisplayName,
                        RootPath: root.RootPath,
                        RuleId: rule.Id,
                        DisplayName: rule.DisplayName,
                        Reason: rule.Reason,
                        Overridden: false,
                        MatchedSignals: emulatedSignals));
                }
                continue;
            }

            if (rule.Action != ModCompatibilityAction.SuppressRedundant) continue;

            var signals = MatchRuleSignalsForVanilla(root, rule);
            if (signals.Count == 0) continue;

            var keys = new List<string> { rule.Id, rule.DisplayName };
            keys.AddRange(rule.PluginNames);
            keys.AddRange(rule.DllNames);

            if (overrides.TryGetEffectiveOverride(keys, out var ov) &&
                ov is not null &&
                ov.Action == ModCompatibilityOverrideAction.ForceAllow)
            {
                foreach (var plugin in root.PluginNames)
                {
                    if (rule.PluginNames.Any(p => p.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
                        recordForceAllowedPlugin(plugin);
                }
                continue;
            }

            suppressedMods.Add(new SuppressedModEntry(
                ModName: rule.DisplayName,
                RootPath: root.RootPath,
                RuleId: rule.Id,
                DisplayName: rule.DisplayName,
                Reason: rule.Reason,
                Overridden: false,
                MatchedSignals: signals));

            foreach (var dll in rule.DllNames)
                knownSuppressedDlls.Add(dll);

            foreach (var plugin in root.PluginNames)
            {
                if (rule.PluginNames.Any(p => p.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
                {
                    recordSuppressedPlugin(
                        plugin, Path.Combine(root.RootPath, plugin),
                        rule.Id, rule.DisplayName, rule.Reason, false);
                }
            }

            addScriptPrefixes(rule.ScriptPrefixes);
        }

        for (var i = 0; i < root.DllNames.Count; i++)
        {
            var dllName = root.DllNames[i];
            var relPath = root.DllRelativePaths[i];
            if (!relPath.StartsWith("F4SE/Plugins/", StringComparison.OrdinalIgnoreCase)) continue;
            if (knownSuppressedDlls.Contains(dllName) || IsKnownSuppressedDll(dllName, catalog)) continue;

            var inspection = F4seDllInspector.InspectFile(Path.Combine(root.RootPath, relPath));
            var detail = inspection.IsValidPe ? $" [{inspection.FormatSummary()}]" : string.Empty;
            var warning =
                $"Vanilla Data folder contains unsupported F4SE plugin '{dllName}' ({relPath}){detail}. " +
                "The DLL will not be loaded, but plugins and assets remain enabled.";
            unsupportedDlls.Add(new UnsupportedDllEntry(root.ModName, root.RootPath, dllName, relPath, warning));
            warnings.Add(warning);
        }
    }

    private static void RecordUnknownF4seDlls(
        ScannedModRoot root,
        ModCompatibilityCatalog catalog,
        List<UnsupportedDllEntry> unsupportedDlls,
        List<string> warnings)
    {
        for (var i = 0; i < root.DllNames.Count; i++)
        {
            var dllName = root.DllNames[i];
            var relPath = root.DllRelativePaths[i];
            if (!relPath.StartsWith("F4SE/Plugins/", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsKnownSuppressedDll(dllName, catalog)) continue;

            var inspection = F4seDllInspector.InspectFile(Path.Combine(root.RootPath, relPath));
            var detail = inspection.IsValidPe ? $" [{inspection.FormatSummary()}]" : string.Empty;
            var warning =
                $"Mod '{root.ModName}' contains unsupported F4SE plugin '{dllName}' ({relPath}){detail}. " +
                "The DLL will not be loaded, but the mod's plugins and assets remain enabled.";
            unsupportedDlls.Add(new UnsupportedDllEntry(root.ModName, root.RootPath, dllName, relPath, warning));
            warnings.Add(warning);
        }
    }

    private static bool IsKnownSuppressedDll(string dllName, ModCompatibilityCatalog catalog)
    {
        foreach (var rule in catalog.Rules)
        {
            if (rule.Action is not (ModCompatibilityAction.SuppressRedundant or ModCompatibilityAction.EmulateBuiltIn))
                continue;
            foreach (var known in rule.DllNames)
            {
                if (known.Equals(dllName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static List<(ModCompatibilityRule Rule, List<string> Signals)> MatchRulesForModRoot(
        ScannedModRoot root,
        ModCompatibilityCatalog catalog)
    {
        var matches = new List<(ModCompatibilityRule, List<string>)>();
        foreach (var rule in catalog.Rules)
        {
            var signals = new List<string>();

            if (root.NexusModId is { } modId && rule.NexusModIds.Contains(modId))
                signals.Add($"nexus:{modId}");

            foreach (var dll in root.DllNames)
            {
                if (rule.DllNames.Any(d => d.Equals(dll, StringComparison.OrdinalIgnoreCase)))
                    signals.Add($"dll:{dll}");
            }

            foreach (var plugin in root.PluginNames)
            {
                if (ModCompatibilityCatalog.IsProtectedPlugin(plugin)) continue;
                if (rule.PluginNames.Any(p => p.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
                    signals.Add($"plugin:{plugin}");
            }

            foreach (var file in root.NotableFiles)
            {
                if (!rule.FileGlobs.Any(g => ModCompatibilityCatalog.MatchesGlob(file, g)))
                    continue;

                // A lone config file (.ini/.toml/.json/.txt) inside a multi-mod bundle that also ships
                // unrelated plugins or other DLLs should not suppress the entire bundle folder.
                var isConfigFile = file.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".toml", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
                if (isConfigFile && HasUnrelatedContent(root, rule))
                    continue;

                signals.Add($"file:{file}");
            }

            foreach (var glob in rule.ModFolderGlobs)
            {
                if (ModCompatibilityCatalog.MatchesGlob(root.ModName, glob))
                    signals.Add($"folder:{root.ModName}");
            }

            if (signals.Count > 0)
                matches.Add((rule, signals));
        }

        return matches;
    }

    private static bool HasUnrelatedContent(ScannedModRoot root, ModCompatibilityRule rule)
    {
        foreach (var plugin in root.PluginNames)
        {
            if (!rule.PluginNames.Any(p => p.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        foreach (var dll in root.DllNames)
        {
            if (!rule.DllNames.Any(d => d.Equals(dll, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private static List<string> MatchRuleSignalsForVanilla(ScannedModRoot root, ModCompatibilityRule rule)
    {
        var signals = new List<string>();

        foreach (var dll in root.DllNames)
        {
            if (rule.DllNames.Any(d => d.Equals(dll, StringComparison.OrdinalIgnoreCase)))
                signals.Add($"dll:{dll}");
        }

        foreach (var plugin in root.PluginNames)
        {
            if (ModCompatibilityCatalog.IsProtectedPlugin(plugin)) continue;
            if (rule.PluginNames.Any(p => p.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
                signals.Add($"plugin:{plugin}");
        }

        foreach (var file in root.NotableFiles)
        {
            if (rule.FileGlobs.Any(g => ModCompatibilityCatalog.MatchesGlob(file, g)))
                signals.Add($"file:{file}");
        }

        return signals;
    }

    private static ModCompatibilityRule? FindRuleByPluginName(string pluginName, ModCompatibilityCatalog catalog)
    {
        foreach (var rule in catalog.Rules)
        {
            if (rule.PluginNames.Any(p => p.Equals(pluginName, StringComparison.OrdinalIgnoreCase)))
                return rule;
        }

        return null;
    }

    private static IEnumerable<string> CollectModOverrideKeys(ScannedModRoot root, IEnumerable<ModCompatibilityRule> rules)
    {
        yield return root.ModName;
        foreach (var rule in rules)
            yield return rule.Id;
        foreach (var plugin in root.PluginNames)
            yield return plugin;
        foreach (var dll in root.DllNames)
            yield return dll;
    }
}
