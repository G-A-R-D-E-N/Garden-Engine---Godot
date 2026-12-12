namespace OpenCommonwealth.Services.Papyrus
{
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

public static class ScriptCacheLayout
{
    public const string CurrentDirectoryName = "current";
    public const string IncomingDirectoryName = "incoming";
    public const string ObsoleteDirectoryName = "obsolete";
    public const string MarkerFileName = "swap.marker";
    public const string ManifestFileName = "manifest.json";
    public const string QuestStartupFileName = "quests.json";
    public const string ScriptsDirectoryName = "scripts";
    public const string PexExtension = ".pex";

    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GardenEngine",
        "script-cache");

    public static string CurrentDirectory(string root) => Path.Combine(root, CurrentDirectoryName);

    public static string IncomingDirectory(string root) => Path.Combine(root, IncomingDirectoryName);

    public static string ObsoleteDirectory(string root) => Path.Combine(root, ObsoleteDirectoryName);

    public static string MarkerPath(string root) => Path.Combine(root, MarkerFileName);

    public static string ManifestPath(string root) =>
        Path.Combine(CurrentDirectory(root), ManifestFileName);

    public static string QuestStartupPath(string root) =>
        Path.Combine(CurrentDirectory(root), QuestStartupFileName);

    public static string ScriptsDirectoryIn(string cacheDirectory) =>
        Path.Combine(cacheDirectory, ScriptsDirectoryName);

    public static string PexRelativePath(string name) => ScriptsDirectoryName + "/" + SafeName(name) + PexExtension;

    public static string PexPath(string root, string name) => PexPathIn(CurrentDirectory(root), name);

    public static string PexPathIn(string cacheDirectory, string name) =>
        Path.Combine(ScriptsDirectoryIn(cacheDirectory), SafeName(name).Replace('/', Path.DirectorySeparatorChar) + PexExtension);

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
    public const int CurrentFormatVersion = 9;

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

    public bool MatchesSourceStats(IReadOnlyList<string> roots) =>
        ScriptSourceStats.Match(LoadOrderSourceStats, ScriptCacheLayout.NormalizeRoots(roots));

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
