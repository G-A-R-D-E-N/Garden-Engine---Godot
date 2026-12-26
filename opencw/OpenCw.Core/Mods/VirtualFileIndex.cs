namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Aggregate virtual file conflict classification for an enabled mod package.
/// </summary>
public enum ModConflictFlags
{
    None,
    Wins,
    Loses,
    Mixed,
    Redundant,
}

/// <summary>
/// Conflict metadata for a single normalized relative file path across active mod packages.
/// </summary>
public sealed record FileConflictRecord(
    string RelativePath,
    string WinnerMod,
    IReadOnlyList<string> ProvidingModsLowToHigh,
    bool IsArchive);

/// <summary>
/// Per-mod conflict summary calculated by <see cref="VirtualFileIndex.Build"/>.
/// </summary>
public sealed record ModConflictSummary(
    string ModName,
    ModConflictFlags Flags,
    int TotalFiles,
    int WinningFiles,
    int OverwrittenFiles,
    IReadOnlyList<FileConflictRecord> Wins,
    IReadOnlyList<FileConflictRecord> Losses);

/// <summary>
/// Full result of indexing the virtual file tree across enabled mod packages.
/// </summary>
public sealed record VirtualFileIndexResult(
    IReadOnlyDictionary<string, FileConflictRecord> AllFiles,
    IReadOnlyDictionary<string, ModConflictSummary> ByMod,
    int TotalConflictCount);

/// <summary>
/// Computes virtual file ownership and overwrite conflicts across MO2-style mod packages.
/// </summary>
public static class VirtualFileIndex
{
    private const string OverwriteProviderName = "Overwrite";

    public static VirtualFileIndexResult Build(
        IReadOnlyList<ModPackageEntry> packagesLowToHigh,
        string? overwriteDir = null)
    {
        ArgumentNullException.ThrowIfNull(packagesLowToHigh);

        var fileProviders = new Dictionary<string, (string CanonicalPath, List<string> Providers)>(
            StringComparer.OrdinalIgnoreCase);
        var enabledModNames = new List<string>();
        var seenMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pkg in packagesLowToHigh)
        {
            if (!pkg.Enabled || pkg.IsSeparator)
                continue;

            if (seenMods.Add(pkg.Name))
                enabledModNames.Add(pkg.Name);

            if (string.IsNullOrWhiteSpace(pkg.FolderPath) || !Directory.Exists(pkg.FolderPath))
                continue;

            IndexDirectory(pkg.FolderPath, pkg.Name, fileProviders);
        }

        if (!string.IsNullOrWhiteSpace(overwriteDir) && Directory.Exists(overwriteDir))
        {
            IndexDirectory(overwriteDir, OverwriteProviderName, fileProviders);
        }

        var allFiles = new Dictionary<string, FileConflictRecord>(fileProviders.Count, StringComparer.OrdinalIgnoreCase);
        int totalConflictCount = 0;

        var totalByMod = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var winningByMod = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var overwrittenByMod = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var winsByMod = new Dictionary<string, List<FileConflictRecord>>(StringComparer.OrdinalIgnoreCase);
        var lossesByMod = new Dictionary<string, List<FileConflictRecord>>(StringComparer.OrdinalIgnoreCase);

        foreach (var modName in enabledModNames)
        {
            totalByMod[modName] = 0;
            winningByMod[modName] = 0;
            overwrittenByMod[modName] = 0;
            winsByMod[modName] = new List<FileConflictRecord>();
            lossesByMod[modName] = new List<FileConflictRecord>();
        }

        foreach (var (canonicalPath, providers) in fileProviders.Values)
        {
            var winner = providers[^1];
            bool isArchive = canonicalPath.EndsWith(".ba2", StringComparison.OrdinalIgnoreCase);
            var record = new FileConflictRecord(canonicalPath, winner, providers, isArchive);
            allFiles[canonicalPath] = record;

            bool isConflict = providers.Count > 1;
            if (isConflict)
                totalConflictCount++;

            foreach (var provider in providers)
            {
                if (!totalByMod.ContainsKey(provider))
                    continue;

                totalByMod[provider]++;
                if (string.Equals(provider, winner, StringComparison.OrdinalIgnoreCase))
                {
                    winningByMod[provider]++;
                    if (isConflict)
                        winsByMod[provider].Add(record);
                }
                else
                {
                    overwrittenByMod[provider]++;
                    lossesByMod[provider].Add(record);
                }
            }
        }

        var byMod = new Dictionary<string, ModConflictSummary>(enabledModNames.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var modName in enabledModNames)
        {
            int total = totalByMod[modName];
            int winning = winningByMod[modName];
            int overwritten = overwrittenByMod[modName];
            var wins = winsByMod[modName];
            var losses = lossesByMod[modName];

            ModConflictFlags flags;
            if (total > 0 && winning == 0 && overwritten == total)
                flags = ModConflictFlags.Redundant;
            else if (wins.Count > 0 && losses.Count > 0)
                flags = ModConflictFlags.Mixed;
            else if (wins.Count > 0)
                flags = ModConflictFlags.Wins;
            else if (losses.Count > 0)
                flags = ModConflictFlags.Loses;
            else
                flags = ModConflictFlags.None;

            byMod[modName] = new ModConflictSummary(modName, flags, total, winning, overwritten, wins, losses);
        }

        return new VirtualFileIndexResult(allFiles, byMod, totalConflictCount);
    }

    private static void IndexDirectory(
        string folderPath,
        string providerName,
        Dictionary<string, (string CanonicalPath, List<string> Providers)> fileProviders)
    {
        foreach (var file in Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(folderPath, file).Replace('\\', '/');
            if (rel.Equals("meta.ini", StringComparison.OrdinalIgnoreCase))
                continue;

            if (rel.EndsWith(ModPackageStore.HiddenExtension, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!fileProviders.TryGetValue(rel, out var entry))
            {
                entry = (rel, new List<string>(1));
                fileProviders[rel] = entry;
            }

            if (entry.Providers.Count == 0 ||
                !string.Equals(entry.Providers[^1], providerName, StringComparison.OrdinalIgnoreCase))
            {
                entry.Providers.Add(providerName);
            }
        }
    }
}
