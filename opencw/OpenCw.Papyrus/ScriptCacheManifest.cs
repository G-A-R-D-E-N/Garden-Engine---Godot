namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Compression;

public sealed record ScriptCacheFile(string Entry, byte[] Bytes, bool Compress);

public interface IScriptCacheStore
{
    string Location { get; }

    byte[]? Read(string entry);

    byte[]?[] ReadMany(IReadOnlyList<string> entries)
    {
        var results = new byte[]?[entries.Count];
        for (int i = 0; i < entries.Count; i++)
            results[i] = Read(entries[i]);
        return results;
    }

    void Commit(IReadOnlyList<ScriptCacheFile> files);
}

/// <summary>
/// Pure-C# <see cref="IScriptCacheStore"/> backed directly by <see cref="GpakArchiveFile"/> (zero GodotSharp dependency).
/// Writes GPAK v1 archives byte-compatible with Godot's GpakWriter/GpakArchive.
/// </summary>
public sealed class FileGpakScriptCacheStore : IScriptCacheStore
{
    private readonly string _packPath;
    private readonly string _mountPrefix;
    private readonly Func<byte[], int, byte[]>? _decompressZstd;
    private readonly Func<ReadOnlyMemory<byte>, byte[]?>? _compressZstd;
    private readonly object _indexLock = new();
    private GpakArchiveIndex? _cachedIndex;

    public FileGpakScriptCacheStore(
        string cacheRootAbs,
        string mountPrefix = ScriptCacheLayout.MountPrefix,
        Func<byte[], int, byte[]>? decompressZstd = null,
        Func<ReadOnlyMemory<byte>, byte[]?>? compressZstd = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootAbs);
        if (compressZstd is not null && decompressZstd is null)
            throw new ArgumentException("A Zstd decoder must be provided when a Zstd encoder is configured.", nameof(decompressZstd));
        _packPath = ScriptCacheLayout.PackPath(Path.GetFullPath(cacheRootAbs));
        _mountPrefix = string.IsNullOrWhiteSpace(mountPrefix)
            ? string.Empty
            : mountPrefix.Replace('\\', '/').TrimEnd('/') + "/";
        _decompressZstd = decompressZstd;
        _compressZstd = compressZstd;
    }

    public string Location => _packPath;

    internal GpakArchiveIndex? CachedIndex
    {
        get
        {
            lock (_indexLock)
                return _cachedIndex;
        }
    }

    public byte[]? Read(string entry)
    {
        GpakArchiveIndex? index = GetOrOpenIndex();
        if (index is null)
            return null;
        byte[]? bytes = index.TryReadEntryBytes(entry, _decompressZstd, out bool stale);
        if (bytes is not null || !stale)
            return bytes;
        InvalidateIfSame(index);
        GpakArchiveIndex? refreshed = GetOrOpenIndex();
        return refreshed is null || ReferenceEquals(refreshed, index)
            ? null
            : refreshed.TryReadEntryBytes(entry, _decompressZstd, out _);
    }

    public byte[]?[] ReadMany(IReadOnlyList<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            return Array.Empty<byte[]?>();
        GpakArchiveIndex? index = GetOrOpenIndex();
        if (index is null)
            return new byte[]?[entries.Count];
        byte[]?[]? batch = index.TryReadEntriesBatch(entries, _decompressZstd, out bool stale);
        if (batch is not null || !stale)
            return batch ?? new byte[]?[entries.Count];
        InvalidateIfSame(index);
        GpakArchiveIndex? refreshed = GetOrOpenIndex();
        if (refreshed is null || ReferenceEquals(refreshed, index))
            return new byte[]?[entries.Count];
        return refreshed.TryReadEntriesBatch(entries, _decompressZstd, out _) ?? new byte[]?[entries.Count];
    }

    public IReadOnlyList<string> ListEntries() =>
        GetOrOpenIndex()?.ListEntries() ?? Array.Empty<string>();

    public void Commit(IReadOnlyList<ScriptCacheFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var entries = new GpakWriteEntry[files.Count];
        for (int i = 0; i < files.Count; i++)
        {
            bool compress = files[i].Compress
                && !string.Equals(files[i].Entry, ScriptCacheLayout.ManifestEntry, StringComparison.Ordinal);
            entries[i] = new GpakWriteEntry(files[i].Entry, files[i].Bytes, compress);
        }
        GpakArchiveWriter.Write(_packPath, entries, _mountPrefix, compressZstd: _compressZstd);
        InvalidateIndex();
    }

    private GpakArchiveIndex? GetOrOpenIndex()
    {
        lock (_indexLock)
        {
            if (_cachedIndex is not null && _cachedIndex.IsCurrent(_packPath))
                return _cachedIndex;
            _cachedIndex = GpakArchiveFile.TryOpenIndex(_packPath, out GpakArchiveIndex? opened) ? opened : null;
            return _cachedIndex;
        }
    }

    private void InvalidateIndex()
    {
        lock (_indexLock)
            _cachedIndex = null;
    }

    private void InvalidateIfSame(GpakArchiveIndex expected)
    {
        lock (_indexLock)
        {
            if (ReferenceEquals(_cachedIndex, expected))
                _cachedIndex = null;
        }
    }

    public static ScriptCacheManifest? TryReadManifest(string cacheRootAbs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRootAbs);
        string packPath = ScriptCacheLayout.PackPath(Path.GetFullPath(cacheRootAbs));
        byte[]? bytes = GpakArchiveFile.TryReadEntryBytes(packPath, ScriptCacheLayout.ManifestEntry);
        if (bytes is null)
            return null;
        try
        {
            return ScriptCacheManifest.FromJson(System.Text.Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning($"Failed to parse script cache manifest in '{packPath}': {ex.Message}");
            return null;
        }
    }
}

public static class ScriptCacheLayout
{
    public const string PackFileName = "garden_scripts.gpak";
    public const string MountPrefix = "user://garden/cache/";
    public const string ManifestFileName = "manifest.json";
    public const string QuestStartupFileName = "quests.json";
    public const string ScriptsDirectoryName = "scripts";
    public const string PexExtension = ".pex";
    public const string ManifestEntry = ScriptsDirectoryName + "/" + ManifestFileName;
    public const string QuestStartupEntry = ScriptsDirectoryName + "/" + QuestStartupFileName;
    public const string QuestStartupBinaryEntry = ScriptsDirectoryName + "/" + Quest.QuestStartupBinaryCodec.BinaryFileName;

    public static string PackPath(string cacheRoot) => Path.Combine(cacheRoot, PackFileName);

    public static string PexRelativePath(string name) => ScriptsDirectoryName + "/" + SafeName(name).ToLowerInvariant() + PexExtension;

    internal static string SafeName(string name)
    {
        var normalized = name.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith('/')
            || normalized.Contains(':') || normalized.IndexOfAny(new[] { '\0', '<', '>', '"', '|', '?', '*' }) >= 0
            || Array.Exists(normalized.Split('/'), part => part.Length == 0 || part is "." or ".."
                || part.EndsWith('.') || part.EndsWith(' ')))
            throw new ArgumentException("a script name must be a safe relative path", nameof(name));
        return normalized;
    }
    public static IReadOnlyList<string> NormalizeRoots(IReadOnlyList<string>? roots) =>
        (roots ?? Array.Empty<string>())
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static IReadOnlyList<string> NormalizePlugins(IReadOnlyList<string>? plugins) =>
        (plugins ?? Array.Empty<string>())
            .Where(plugin => !string.IsNullOrWhiteSpace(plugin))
            .Select(plugin => Path.GetFileName(plugin.Trim()))
            .ToList();

    public static IReadOnlyList<string> PluginStatLines(IReadOnlyList<string>? plugins) =>
        (plugins ?? Array.Empty<string>())
            .Where(plugin => !string.IsNullOrWhiteSpace(plugin))
            .Select(plugin =>
            {
                var path = plugin.Trim();
                var info = new FileInfo(path);
                var exists = info.Exists;
                return $"{Path.GetFileName(path).ToLowerInvariant()}|{(exists ? info.Length : -1)}|{(exists ? info.LastWriteTimeUtc.Ticks : 0)}";
            })
            .ToList();
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

public sealed record ScriptCacheEntry(
    string Name,
    string Kind,
    string ContainerPath,
    int LoadIndex,
    long ByteSize,
    string Sha256,
    string PexFile = "",
    string PexSha256 = "");

public sealed record ScriptCacheManifest(
    int FormatVersion,
    string RadicleRepository,
    string RadicleCommit,
    int RadicleAbiVersion,
    string DataFolder,
    int ScriptCount,
    int LooseCount,
    int ArchiveCount,
    int ReplacedCount,
    IReadOnlyList<string> Unsupported,
    IReadOnlyList<ScriptCacheEntry> Entries,
    string QuestStartupSha256 = "",
    int QuestStartupCount = 0,
    IReadOnlyList<string>? LoadOrderRoots = null,
    string SourceSetSha256 = "",
    IReadOnlyList<string>? LoadOrderPlugins = null,
    IReadOnlyList<string>? LoadOrderPluginStats = null,
    IReadOnlyList<string>? LoadOrderSourceStats = null)
{
    public const int CurrentFormatVersion = 11;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static ScriptCacheManifest FromJson(string json) =>
        JsonSerializer.Deserialize<ScriptCacheManifest>(json, Options)
        ?? throw new InvalidOperationException("the script cache manifest was empty");

    public ScriptCacheEntry? Find(string name) =>
        Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));

    public bool MatchesLoadOrder(IReadOnlyList<string> roots) => SameNames(LoadOrderRoots, roots);

    public bool MatchesPluginOrder(IReadOnlyList<string> plugins) => SameNames(LoadOrderPlugins, ScriptCacheLayout.NormalizePlugins(plugins));

    public bool MatchesPluginStats(IReadOnlyList<string> plugins)
    {
        var expected = ScriptCacheLayout.PluginStatLines(plugins);
        return LoadOrderPluginStats is { } recorded && recorded.SequenceEqual(expected, StringComparer.Ordinal);
    }

    public bool MatchesSourceStats(IReadOnlyList<string> roots, IReadOnlyList<string>? archives = null) =>
        ScriptSourceStats.Match(LoadOrderSourceStats, ScriptCacheLayout.NormalizeRoots(roots), archives);

    private static bool SameNames(IReadOnlyList<string>? recorded, IReadOnlyList<string> expected) =>
        recorded is not null && recorded.Count == expected.Count
        && recorded.Zip(expected, (left, right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase)).All(equal => equal);

    public bool MatchesRadiclePin() =>
        RadicleRepository == RadiclePin.Repository
        && RadicleCommit == RadiclePin.Commit
        && RadicleAbiVersion == RadiclePin.AbiVersion;

    public string? DescribeMismatch()
    {
        var parts = new List<string>();
        if (FormatVersion != CurrentFormatVersion)
            parts.Add($"format {FormatVersion} (expected {CurrentFormatVersion})");
        if (ScriptCount != Entries.Count)
            parts.Add($"count {ScriptCount} (entries {Entries.Count})");
        if (RadicleRepository != RadiclePin.Repository)
            parts.Add($"repository {RadicleRepository} (pin {RadiclePin.Repository})");
        if (RadicleAbiVersion != RadiclePin.AbiVersion)
            parts.Add($"ABI {RadicleAbiVersion} (pin {RadiclePin.AbiVersion})");
        if (RadicleCommit != RadiclePin.Commit)
            parts.Add($"commit {RadicleCommit} (pin {RadiclePin.Commit})");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.Collections.Generic;
using System.Linq;
using InteropScriptSelection = Radicle.Interop.ScriptSelection;

public static class ScriptNames
{
    public static string NormalizeName(string relativePath) => Radicle.Interop.ScriptNames.Normalize(relativePath);
}

public static class ScriptSelection
{
    public static IReadOnlyList<(string Name, ScriptSourceCandidate Winner, int Replaced)> ResolveCandidates(
        IReadOnlyList<ScriptSourceCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var rows = candidates.Select(candidate => new Radicle.Interop.ScriptCandidateRow(
            candidate.Name,
            candidate.Kind == ScriptSourceKind.Loose
                ? Radicle.Interop.ScriptCandidateKind.Loose
                : Radicle.Interop.ScriptCandidateKind.Archive,
            candidate.ContainerPath, candidate.LoadIndex, candidate.ByteSize)).ToList();
        return InteropScriptSelection.Resolve(rows)
            .Select(winner => (winner.Name, candidates[winner.CandidateIndex], winner.Replaced))
            .ToList();
    }
}
}
