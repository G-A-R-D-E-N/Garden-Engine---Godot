using OpenCommonwealth.Services.Compression;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record GpakArchiveSummary(
    int Version,
    uint ChunkIndex,
    bool IsDelta,
    string MountPrefix,
    long EntryCount,
    long BlobCount,
    long TotalUncompressedBytes,
    long TotalCompressedBytes);

public static class GpakCacheDiscovery
{
    public const string Extension = ".gpak";
    public const string PacksSubdir = "packs";
    public const string ModsSubdir = "mods";
    public const string VanillaPrefix = "Fallout4 - ";
    public const int MeshFormatVersion = 63;

    public static int? MeshFormatOnDisk(string cacheRoot)
    {
        try
        {
            string marker = File.ReadAllText(Path.Combine(cacheRoot, ".convert_format")).Trim();
            return int.TryParse(marker.Split('-')[0], out int version) ? version : 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Mesh format marker unreadable in {cacheRoot}: {ex.Message}");
            return null;
        }
    }

    private static readonly StringComparer PathNameOrder = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<string> DiscoverPacks(string? cacheRootAbs, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRootAbs) || !Directory.Exists(cacheRootAbs))
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        string[] baseDirs = [cacheRootAbs, Path.Combine(cacheRootAbs, PacksSubdir)];
        string[] modDirs = [Path.Combine(cacheRootAbs, ModsSubdir), Path.Combine(cacheRootAbs, PacksSubdir, ModsSubdir)];

        AppendSortedPacks(baseDirs, seen, ordered, warn);
        AppendSortedPacks(modDirs, seen, ordered, warn);
        return ordered;
    }

    public static IReadOnlyList<string> DiscoverStagePacks(string? cacheRootAbs, string stagePrefix, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(stagePrefix))
            return [];

        var all = DiscoverPacks(cacheRootAbs, warn);
        if (all.Count == 0)
            return [];

        string gardenPrefix = "garden_" + stagePrefix;
        string vanillaPrefix = VanillaPrefix + stagePrefix;
        var matched = new List<string>();
        for (int i = 0; i < all.Count; i++)
        {
            string fileName = Path.GetFileName(all[i]);
            if (MatchesStageFileName(fileName, stagePrefix)
                || MatchesStageFileName(fileName, gardenPrefix)
                || MatchesStageFileName(fileName, vanillaPrefix))
                matched.Add(all[i]);
        }
        return matched;
    }

    public static IReadOnlyList<string> DiscoverWorldspacePacks(string? cacheRootAbs, string worldspaceName, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(worldspaceName))
            return [];
        return DiscoverStagePacks(cacheRootAbs, "world_" + worldspaceName.Trim(), warn);
    }

    public static IReadOnlyList<string> PackFamily(string dirAbs, string packFileName)
    {
        if (!Directory.Exists(dirAbs)) return [];
        string stem = Path.GetFileNameWithoutExtension(packFileName);
        return Directory.EnumerateFiles(dirAbs, "*" + Extension).Where(p => PackGeneration(stem, Path.GetFileName(p)) >= 0).ToList();
    }

    public static string NextPackName(string packFileName, IEnumerable<string> existingPacks)
    {
        string stem = Path.GetFileNameWithoutExtension(packFileName);
        int highest = existingPacks.Select(p => PackGeneration(stem, Path.GetFileName(p))).DefaultIfEmpty(-1).Max();
        return highest < 0 ? packFileName : $"{stem}_r{highest + 1:D4}{Extension}";
    }

    public static IEnumerable<string> Replaced(IEnumerable<string> packs, IEnumerable<string> written, Func<string, IEnumerable<string>?> entries)
    {
        var rewritten = written.SelectMany(p => entries(p) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return packs.Where(p => entries(p) is not { } held || held.All(rewritten.Contains));
    }

    public static bool DeleteAllBut(IEnumerable<string> packs, IEnumerable<string> keep, Action<string>? warn = null)
    {
        var kept = keep.Where(k => !string.IsNullOrWhiteSpace(k)).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (kept.Count == 0) return true;
        bool removedAll = true;
        foreach (string pack in packs)
        {
            if (kept.Contains(Path.GetFullPath(pack))) continue;
            try { File.Delete(pack); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                removedAll = false;
                warn?.Invoke($"could not remove replaced pack '{pack}': {ex.Message}");
            }
        }
        return removedAll;
    }

    private static int PackGeneration(string stem, string fileName)
    {
        var match = Regex.Match(fileName, $@"^{Regex.Escape(stem)}(?:_r(\d{{4}}))?(?:_\d+)?\.gpak$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return -1;
        return match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    private static bool MatchesStageFileName(string fileName, string prefix)
    {
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        if (fileName.Length == prefix.Length + Extension.Length)
            return fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
        char next = fileName[prefix.Length];
        return next is '_' or '-' or '.';
    }

    private static void AppendSortedPacks(string[] directories, HashSet<string> seen, List<string> target, Action<string>? warn)
    {
        var tier = new List<string>();
        for (int i = 0; i < directories.Length; i++)
        {
            string dir = directories[i];
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.gpak", SearchOption.TopDirectoryOnly))
                {
                    if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string full = Path.GetFullPath(file);
                    if (seen.Add(full))
                        tier.Add(full);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn?.Invoke($"Could not enumerate .gpak directory '{dir}': {ex.Message}");
            }
        }

        tier.Sort(ComparePackPaths);
        target.AddRange(tier);
    }

    private static int ComparePackPaths(string left, string right)
    {
        int byName = PathNameOrder.Compare(Path.GetFileName(left), Path.GetFileName(right));
        if (byName != 0) return byName;
        int byNameOrdinal = string.CompareOrdinal(Path.GetFileName(left), Path.GetFileName(right));
        if (byNameOrdinal != 0) return byNameOrdinal;
        return string.CompareOrdinal(left, right);
    }
}

public static class GpakArchiveInspector
{
    public const uint HeaderMagic = GpakArchiveFile.HeaderMagic;
    public const uint FooterMagic = GpakArchiveFile.FooterMagic;
    public const ushort FormatVersionV1 = GpakArchiveFile.FormatVersionV1;
    public const ushort HeaderSize = GpakArchiveFile.HeaderSize;
    public const int FooterSize = GpakArchiveFile.FooterSize;
    public const uint HeaderFlagFinalized = GpakArchiveFile.HeaderFlagFinalized;
    public const uint HeaderFlagDelta = GpakArchiveFile.HeaderFlagDelta;

    public static Func<string, bool, bool>? VerifyHook { get; set; }

    public static Func<string, GpakArchiveSummary?>? InspectHook { get; set; }

    public static bool Verify(string path, bool verifyBlobs = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (VerifyHook is { } hook)
            return hook(path, verifyBlobs);
        return InspectBinaryHeaderAndFooter(path) is not null;
    }

    public static GpakArchiveSummary? Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (InspectHook is { } hook)
            return hook(path);
        return InspectBinaryHeaderAndFooter(path);
    }

    public static GpakArchiveSummary? InspectBinaryHeaderAndFooter(string path)
    {
        if (!GpakArchiveFile.TryInspectHeaderAndFooter(path, out GpakHeaderInfo header, out _))
            return null;

        return new GpakArchiveSummary(
            Version: header.Version,
            ChunkIndex: header.ChunkIndex,
            IsDelta: (header.Flags & HeaderFlagDelta) != 0,
            MountPrefix: "",
            EntryCount: (long)header.EntryCount,
            BlobCount: (long)header.BlobCount,
            TotalUncompressedBytes: 0,
            TotalCompressedBytes: (long)(header.TocOffset - HeaderSize));
    }

    public static byte[]? TryReadRawEntry(string path, string virtualPath) =>
        GpakArchiveFile.TryReadEntryBytes(path, virtualPath, decompressZstd: null);

    public static byte[]? TryReadEntry(string path, string virtualPath, Func<byte[], int, byte[]>? decompressZstd) =>
        GpakArchiveFile.TryReadEntryBytes(path, virtualPath, decompressZstd);

    public static bool HasEntry(string path, string virtualPath) =>
        GpakArchiveFile.HasEntry(path, virtualPath);

    public static bool? ProbeEntry(string path, string virtualPath) =>
        GpakArchiveFile.ProbeEntry(path, virtualPath, out _);

    public static IReadOnlyList<string> ListEntries(string path) =>
        GpakArchiveFile.ListEntries(path);

    public static string LegacyChunkPath(string packAbs) => Path.ChangeExtension(packAbs, null) + "_01.gpak";

    public static bool LegacyChunkCleared(string packAbs, params string[] entries)
    {
        string legacy = LegacyChunkPath(packAbs);
        if (!File.Exists(legacy)) return true;
        foreach (string entry in entries)
            if (ProbeEntry(legacy, entry) != false) return false;
        return true;
    }

    public static ulong Fnv1a64(ReadOnlySpan<byte> data) => GpakArchiveFile.Fnv1a64(data);

    public static uint ComputeCrc32(ReadOnlySpan<byte> data) => GpakArchiveFile.ComputeCrc32(data);
}
