using System.IO;
using OpenCommonwealth.Services;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ConvertSourceSpec(string? Mo2Path, string? Profile, string DataFolder)
{
    public bool IsMo2 => Mo2Path != null;
}

public sealed record ConvertStampPin(string RadicleCommit, int AbiVersion);

public sealed record ConvertExpectationOptions(
    string? MeshFormat = null,
    string? PluginsTxt = null,
    Action<string>? LoadOrderWarn = null,
    Action<string, string>? Warn = null);

public static class ConvertOrchestratorRules
{
    public const int MeshRecordsVersion = 4;
    public const int MaxDefaultWorkers = 24;
    public const int MinAutoMemoryCeilingMb = 4096;
    public const int MaxAutoMemoryCeilingMb = 53248;
    public const int MemoryMbPerWorker = 768;

    public static int AutoMemoryCeilingMb() =>
        (int)Math.Clamp((GC.GetGCMemoryInfo().TotalAvailableMemoryBytes * 3L) / (4L * 1024 * 1024), MinAutoMemoryCeilingMb, MaxAutoMemoryCeilingMb);

    public static int ComputeDefaultWorkers(int processorCount, int memoryCeilingMb)
    {
        int byCpu = Math.Max(1, processorCount - 2);
        int byRam = Math.Max(1, memoryCeilingMb / MemoryMbPerWorker);
        return Math.Clamp(Math.Min(byCpu, byRam), 1, MaxDefaultWorkers);
    }

    public static string Stamp(ConvertStampPin pin, string records) =>
        $"radicle {pin.RadicleCommit}\nabi {pin.AbiVersion}\nrecords {records}\n";

    public static string MeshStamp(
        ConvertStampPin pin,
        IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins,
        Fo4ArchiveConfig archives)
    {
        var stamp = Stamp(pin, PluginStamp.LoadOrderHash(pin.RadicleCommit, pin.AbiVersion, MeshRecordsVersion, plugins));
        var names = archives.IniArchives;
        return names.Count == 0 ? stamp : stamp + $"archives {string.Join(',', names).ToLowerInvariant()}\n";
    }

    public static double? StageFraction(string outAbs, StageSpec spec)
    {
        if (spec.Stage is ConvertStage.Meshes or ConvertStage.LodNifs)
            return ConvertCacheProbe.ReadMeshProgress(outAbs) is { Total: > 0 } m ? (double)m.Done / m.Total : null;
        return StageProgress.Read(outAbs, spec.Key) is { Total: > 0 } p ? Math.Min(1.0, (double)p.Done / p.Total) : null;
    }

    public static void ClearStaleProgress(string outDir, IEnumerable<ConvertStage> stages, Action<string>? warn = null)
    {
        foreach (var stage in stages)
        {
            try
            {
                if (stage is ConvertStage.Meshes or ConvertStage.LodNifs)
                    File.Delete(Path.Combine(outDir, ConvertCacheProbe.MeshProgressFile));
                if (stage == ConvertStage.Worldspace)
                    StageProgress.Reset(outDir, "worldspace");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn?.Invoke($"could not clear stale progress in '{outDir}': {ex.Message}");
            }
        }
    }

    public static ConvertSourceSpec? ResolveSource(string? mo2Path, string? profile, string? dataFolder, Func<string?> fallout4Root)
    {
        if (!string.IsNullOrWhiteSpace(mo2Path))
        {
            var info = LoadOrderFiles.ReadMo2Instance(mo2Path);
            string resolvedProfile = string.IsNullOrWhiteSpace(profile) ? info.SelectedProfile : profile;
            return new ConvertSourceSpec(mo2Path, resolvedProfile, info.DataDir);
        }
        if (!string.IsNullOrWhiteSpace(dataFolder))
            return new ConvertSourceSpec(null, null, dataFolder);
        return fallout4Root() is { } root ? new ConvertSourceSpec(null, null, Path.Combine(root, "Data")) : null;
    }

    public static List<string> Mo2DataRoots(string instancePath, string profile, string? gameDataFolder = null)
    {
        var roots = LoadOrderFiles.ReadMo2AssetRoots(instancePath, profile).ToList();
        if (string.IsNullOrWhiteSpace(gameDataFolder) || !Directory.Exists(gameDataFolder)) return roots;
        if (SameFolder(LoadOrderFiles.ReadMo2Instance(instancePath).DataDir, gameDataFolder)) return roots;
        return roots.Prepend(gameDataFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<string> DataRoots(ConvertSourceSpec source) =>
        source.IsMo2
            ? Mo2DataRoots(source.Mo2Path!, source.Profile!, source.DataFolder)
            : [source.DataFolder];

    public static Fo4ArchiveConfig ActiveVfsConfig(string? mo2Instance = null, string? profile = null)
    {
        Fo4ArchiveConfig user;
        try { user = Fo4VfsConfig.LoadUserConfig(); }
        catch { user = Fo4VfsConfig.Default; }
        if (string.IsNullOrWhiteSpace(mo2Instance)) return user;
        try
        {
            var listed = AssetResolver.IniArchiveList(mo2Instance, profile).ToList();
            return listed.Count == 0 ? user : Fo4VfsConfig.FromListed(listed, user.InvalidateOlderFiles);
        }
        catch (RadicleException ex)
        {
            DebugLog.Warn("ArchiveConfig", $"MO2 instance '{mo2Instance}' profile '{profile}': {ex.Message}; using the user archive lists");
            return user;
        }
    }

    public static List<string> ArchiveOrder(IReadOnlyList<string> roots, List<string> plugins, Fo4ArchiveConfig config)
    {
        var winners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            foreach (var path in AssetResolver.ArchiveLoadOrder(root, config.IniArchives, plugins))
                winners[Path.GetFileName(path)] = path;
        var discovered = winners.Keys.ToList();
        return Fo4VfsConfig.OrderedArchiveNames(discovered, plugins, config.IniArchives)
            .Select(name => winners[name]).ToList();
    }

    public static IReadOnlyList<string> PluginPaths(ConvertSourceSpec source, string? pluginsTxt = null, Action<string>? loadOrderWarn = null) =>
        LoadOrderResolver.ResolvePluginPaths(
            source.IsMo2,
            source.Mo2Path,
            source.Profile,
            source.DataFolder,
            pluginsTxt ?? LoadOrderResolver.DefaultPluginsTxt(),
            loadOrderWarn);

    public static ConvertExpectation Expect(ConvertSourceSpec? source, ConvertStampPin pin, ConvertExpectationOptions? options = null)
    {
        var opts = options ?? new ConvertExpectationOptions();
        if (source is null)
            return new ConvertExpectation(null, null, null, null, null, null);

        var (records, mesh) = ComputeHashes(source, pin, opts);
        var scriptsStamp = records is null ? null : Stamp(pin, records);
        var hairStamp = mesh is null || opts.MeshFormat is null ? null : HairBakeStamp.Stamp(mesh, opts.MeshFormat);
        var dataRoots = TryExistingDataRoots(source, opts.Warn);
        var archives = TryArchives(source, opts);
        return new ConvertExpectation(records, mesh, scriptsStamp, dataRoots, hairStamp, archives);
    }

    private static (string? Records, string? Mesh) ComputeHashes(ConvertSourceSpec source, ConvertStampPin pin, ConvertExpectationOptions opts)
    {
        try
        {
            var paths = PluginPaths(source, opts.PluginsTxt, opts.LoadOrderWarn);
            var stats = paths.Select(path => PluginStamp.Stat(Path.GetFileName(path), path)).ToList();
            string records = PluginStamp.LoadOrderHash(pin.RadicleCommit, pin.AbiVersion, PluginStamp.ConverterFormat, stats);
            return (records, MeshStamp(pin, stats, ActiveVfsConfig(source.Mo2Path, source.Profile)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or RadicleException)
        {
            opts.Warn?.Invoke("the load order fingerprint could not be computed", e.Message);
            return (null, null);
        }
    }

    private static IReadOnlyList<string>? TryExistingDataRoots(ConvertSourceSpec source, Action<string, string>? warn)
    {
        try { return DataRoots(source).Where(Directory.Exists).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or RadicleException)
        {
            warn?.Invoke("the data roots could not be resolved", e.Message);
            return null;
        }
    }

    private static IReadOnlyList<string>? TryArchives(ConvertSourceSpec source, ConvertExpectationOptions opts)
    {
        try
        {
            var config = ActiveVfsConfig(source.Mo2Path, source.Profile);
            if (!source.IsMo2)
            {
                var vanillaPlugins = LoadOrderResolver.VanillaLoadOrder(
                    source.DataFolder,
                    opts.PluginsTxt ?? LoadOrderResolver.DefaultPluginsTxt(),
                    opts.LoadOrderWarn);
                return ArchiveOrder([source.DataFolder], vanillaPlugins, config);
            }
            var pluginNames = PluginPaths(source, opts.PluginsTxt, opts.LoadOrderWarn).Select(Path.GetFileName).ToList();
            return ArchiveOrder(DataRoots(source), pluginNames!, config);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or RadicleException)
        {
            opts.Warn?.Invoke("the archive list could not be resolved", e.Message);
            return null;
        }
    }

    private static bool SameFolder(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left.TrimEnd('\\', '/'), right.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
    }
}
