namespace OpenCommonwealth.Core.Mods.NativeSdk;

public sealed record DiscoveredGardenMod(
    GardenModManifest Manifest,
    string ManifestPath,
    string ModRoot);

public sealed record GardenModMissingDependency(
    string ModId,
    string MissingDependencyId,
    string ManifestPath);

public sealed record GardenModCycleError(
    IReadOnlyList<string> ModIds,
    string Message);

public sealed record GardenModLoadError(
    string ManifestPath,
    string Error);

public sealed record GardenModDiscoveryResult(
    IReadOnlyList<DiscoveredGardenMod> LoadOrder,
    IReadOnlyList<GardenModMissingDependency> MissingDependencies,
    IReadOnlyList<GardenModCycleError> Cycles,
    IReadOnlyList<GardenModLoadError> LoadErrors,
    IReadOnlySet<string> ReplacedF4sePlugins)
{
    public bool HasIssues =>
        MissingDependencies.Count > 0 ||
        Cycles.Count > 0 ||
        LoadErrors.Count > 0;
}

public static class GardenModDiscovery
{
    public static GardenModDiscoveryResult Discover(IEnumerable<string> dataRoots)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modsById = new Dictionary<string, DiscoveredGardenMod>(StringComparer.OrdinalIgnoreCase);
        var loadErrors = new List<GardenModLoadError>();
        var replacedPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot) || !Directory.Exists(rawRoot))
                continue;

            var rootPath = Path.GetFullPath(rawRoot);
            List<string> candidateFiles;
            try
            {
                candidateFiles = Directory.EnumerateFiles(rootPath, "*.json", SearchOption.TopDirectoryOnly)
                    .Where(IsManifestFileName)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                loadErrors.Add(new GardenModLoadError(rootPath, ex.Message));
                continue;
            }

            foreach (var filePath in candidateFiles)
            {
                var fullPath = Path.GetFullPath(filePath);
                if (!seenPaths.Add(fullPath))
                    continue;

                if (!GardenModManifest.TryLoadFromFile(fullPath, out var manifest, out var error) || manifest is null)
                {
                    loadErrors.Add(new GardenModLoadError(fullPath, error ?? "Unknown manifest load error."));
                    continue;
                }

                if (modsById.TryGetValue(manifest.Id, out var existing))
                {
                    loadErrors.Add(new GardenModLoadError(
                        fullPath,
                        $"Duplicate garden mod id '{manifest.Id}' (already loaded from '{existing.ManifestPath}')."));
                    continue;
                }

                modsById[manifest.Id] = new DiscoveredGardenMod(manifest, fullPath, rootPath);

                foreach (var replaced in manifest.ReplacesF4sePlugins)
                {
                    if (!string.IsNullOrWhiteSpace(replaced))
                        replacedPlugins.Add(replaced.Trim());
                }
            }
        }

        var (loadOrder, missingDependencies, cycles) = ResolveLoadOrder(modsById);

        return new GardenModDiscoveryResult(
            LoadOrder: loadOrder,
            MissingDependencies: missingDependencies,
            Cycles: cycles,
            LoadErrors: loadErrors,
            ReplacedF4sePlugins: replacedPlugins);
    }

    private static bool IsManifestFileName(string path)
    {
        var fileName = Path.GetFileName(path);
        return fileName.Equals(GardenModManifest.DefaultFileName, StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith("." + GardenModManifest.DefaultFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static (
        IReadOnlyList<DiscoveredGardenMod> LoadOrder,
        IReadOnlyList<GardenModMissingDependency> MissingDependencies,
        IReadOnlyList<GardenModCycleError> Cycles)
        ResolveLoadOrder(Dictionary<string, DiscoveredGardenMod> modsById)
    {
        var missingDependencies = new List<GardenModMissingDependency>();
        var inDegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in modsById.Keys)
        {
            inDegree[id] = 0;
            dependents[id] = new List<string>();
        }

        foreach (var (id, mod) in modsById)
        {
            var seenDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawDep in mod.Manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(rawDep))
                    continue;

                var depId = rawDep.Trim();
                if (!seenDeps.Add(depId))
                    continue;

                if (!modsById.ContainsKey(depId))
                {
                    missingDependencies.Add(new GardenModMissingDependency(id, depId, mod.ManifestPath));
                    continue;
                }

                dependents[depId].Add(id);
                inDegree[id]++;
            }
        }

        // Kahn's algorithm with deterministic ordinal-ignore-case ordering.
        var ready = new List<string>(
            inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        ready.Sort(StringComparer.OrdinalIgnoreCase);

        var loadOrder = new List<DiscoveredGardenMod>(modsById.Count);

        while (ready.Count > 0)
        {
            var currentId = ready[0];
            ready.RemoveAt(0);
            loadOrder.Add(modsById[currentId]);

            foreach (var nextId in dependents[currentId])
            {
                var nextDegree = --inDegree[nextId];
                if (nextDegree == 0)
                {
                    var insertIdx = ready.BinarySearch(nextId, StringComparer.OrdinalIgnoreCase);
                    if (insertIdx < 0)
                        ready.Insert(~insertIdx, nextId);
                }
            }
        }

        var cycles = new List<GardenModCycleError>();
        if (loadOrder.Count < modsById.Count)
        {
            var cycleIds = inDegree
                .Where(kv => kv.Value > 0)
                .Select(kv => kv.Key)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            cycles.Add(new GardenModCycleError(
                ModIds: cycleIds,
                Message: $"Dependency cycle detected involving: {string.Join(", ", cycleIds)}."));
        }

        return (loadOrder, missingDependencies, cycles);
    }
}
