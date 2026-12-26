using OpenCommonwealth.Services.Hlod;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class WorldspacePackWriter
{
    public static SortedDictionary<string, string> CollectFiles(
        string cacheRootAbs,
        string wsFolderAbs,
        string worldspaceDirName,
        out string? packedClimateAbs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootAbs);
        ArgumentException.ThrowIfNullOrWhiteSpace(wsFolderAbs);
        ArgumentException.ThrowIfNullOrWhiteSpace(worldspaceDirName);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var ordered = Directory.EnumerateFiles(wsFolderAbs, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal);
        foreach (string file in ordered)
        {
            if (WorldspacePackLayout.EntryFor(worldspaceDirName, wsFolderAbs, file) is not { } entry)
                continue;
            files[entry] = file;
        }
        string climateAbs = WorldspacePackLayout.ClimateFilePath(cacheRootAbs, worldspaceDirName);
        if (File.Exists(climateAbs))
        {
            files[WorldspacePackLayout.ClimateEntry(worldspaceDirName)] = climateAbs;
            packedClimateAbs = climateAbs;
        }
        else
        {
            packedClimateAbs = null;
        }
        return files;
    }

    public static void EmitFiles(SortedDictionary<string, string> files, Action<string, string, bool> addFile)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(addFile);
        foreach (var (entry, file) in files)
            addFile(entry, file, !WorldspacePackLayout.IsSeekableBinary(entry)
                && !entry.EndsWith("/" + WorldspacePackLayout.LoadOrderFile, StringComparison.Ordinal));
    }

    public static bool CleanupLooseOutputs(
        string wsFolderAbs,
        string? packedClimateAbs,
        string worldspaceDirName,
        Action<string>? warn = null)
    {
        if (!TrySetAsideForeignPacks(wsFolderAbs, worldspaceDirName, warn))
            return false;
        string missingList = Path.Combine(wsFolderAbs, HlodStore.DirName, ConvertCacheProbe.MissingModelsFile);
        if (!TryReadNonEmptyFile(missingList, worldspaceDirName, out byte[]? missingListBytes, warn))
            return true;
        TryDeleteDirectory(wsFolderAbs, worldspaceDirName, warn);
        if (missingListBytes is { Length: > 0 })
            RestoreMissingList(missingList, missingListBytes, worldspaceDirName, warn);
        if (packedClimateAbs != null)
            TryDeleteFile(packedClimateAbs, worldspaceDirName, warn);
        return true;
    }

    private static bool TrySetAsideForeignPacks(string wsFolderAbs, string worldspaceDirName, Action<string>? warn)
    {
        string marker = Path.Combine(wsFolderAbs, WorldspacePackLayout.LoadOrderFile);
        if (Path.GetDirectoryName(Path.GetDirectoryName(wsFolderAbs)) is not { } root || !File.Exists(marker)) return true;
        try
        {
            string fingerprint = File.ReadAllText(marker);
            if (fingerprint == WorldspacePackLayout.OtherLoadOrder) return true;
            string own = Path.GetFullPath(WorldspacePackLayout.PackPath(root, worldspaceDirName));
            foreach (string pack in GpakCacheDiscovery.DiscoverWorldspacePacks(root, worldspaceDirName, warn))
            {
                if (string.Equals(Path.GetFullPath(pack), own, StringComparison.OrdinalIgnoreCase))
                    continue;
                bool damaged = WorldspacePackLayout.IsDamagedPack(pack);
                if (!damaged && !WorldspacePackLayout.PackIsFromAnotherLoadOrder(root, worldspaceDirName, fingerprint, unmarkedIsOther: false, pack))
                    continue;
                string aside = Path.Combine(root, WorldspacePackLayout.StaleFolder,
                    $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Path.GetFileName(pack)}");
                Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                File.Move(pack, aside);
                warn?.Invoke($"'{pack}' {(damaged ? "is damaged" : "was built for another load order")}; it was moved to '{aside}'.");
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            warn?.Invoke($"Could not move packs of '{worldspaceDirName}' built for another load order: {ex.Message}");
            return false;
        }
    }

    private static bool TryReadNonEmptyFile(
        string path,
        string worldspaceDirName,
        out byte[]? bytes,
        Action<string>? warn)
    {
        bytes = null;
        try
        {
            if (!File.Exists(path)) return true;
            byte[] data = File.ReadAllBytes(path);
            bytes = data.Length > 0 ? data : null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"Could not read '{path}' before cleaning up '{worldspaceDirName}'; keeping loose folder: {ex.Message}");
            return false;
        }
    }

    private static void TryDeleteDirectory(string wsFolderAbs, string worldspaceDirName, Action<string>? warn)
    {
        try
        {
            var loose = Directory.EnumerateFiles(wsFolderAbs).Where(static file => WorldspacePackLayout.StaysLoose(Path.GetFileName(file))).ToHashSet(StringComparer.Ordinal);
            if (loose.Count == 0)
            {
                Directory.Delete(wsFolderAbs, recursive: true);
                return;
            }
            foreach (string folder in Directory.EnumerateDirectories(wsFolderAbs)) Directory.Delete(folder, recursive: true);
            foreach (string file in Directory.EnumerateFiles(wsFolderAbs))
                if (!loose.Contains(file)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"Could not remove loose worldspace folder '{wsFolderAbs}' after packing '{worldspaceDirName}': {ex.Message}");
        }
    }

    private static void TryDeleteFile(string path, string worldspaceDirName, Action<string>? warn)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"Could not remove loose climate file '{path}' after packing '{worldspaceDirName}': {ex.Message}");
        }
    }

    private static void RestoreMissingList(string path, byte[] bytes, string worldspaceDirName, Action<string>? warn)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"Could not retain '{path}' after packing '{worldspaceDirName}': {ex.Message}");
        }
    }
}
