using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Quest;

namespace OpenCommonwealth.Services.Papyrus;

public static class QuestCacheStore
{
    public const int KeepFingerprintDirs = 4;
    public const int ManifestFormatVersion = 1;
    public const string QuestOwnersFileName = "quest_owners.txt";
    private const string QuestOwnersHeader = "questowners 1";

    public readonly record struct RecordCacheArtifact(string Name, string Sha256, long Bytes);

    public static IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> PluginStats(IReadOnlyList<string> pluginPaths)
    {
        foreach (var path in pluginPaths)
            yield return PluginStamp.Stat(Path.GetFileName(path), path);
    }

    public static string RecordsFingerprint(IReadOnlyList<string> pluginPaths) =>
        PluginStamp.LoadOrderHash(RadiclePin.Commit, RadiclePin.AbiVersion, PluginStamp.ConverterFormat, PluginStats(pluginPaths));

    public static string RecordsPath(string cacheRoot, string fingerprint) =>
        Path.Combine(cacheRoot, "records", fingerprint);

    public static string BakeQuestStartup(
        IReadOnlyList<string> pluginPaths,
        IReadOnlyList<string> questOwners,
        IReadOnlyList<QuestStartupInput> startupInputs,
        string assetCacheRoot,
        string? requiredSha)
    {
        ArgumentNullException.ThrowIfNull(pluginPaths);
        ArgumentNullException.ThrowIfNull(questOwners);
        ArgumentNullException.ThrowIfNull(startupInputs);
        var questBytes = QuestStartupDatabase.ToBytes(startupInputs);
        var sha = ScriptCacheBuilder.Fingerprint(questBytes);
        if (!string.Equals(sha, requiredSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"the quest start data hash {sha} does not match the script cache manifest ({requiredSha ?? "no manifest"})");
        var recordsDir = RecordsPath(assetCacheRoot, RecordsFingerprint(pluginPaths));
        WriteCacheBytes(recordsDir, ScriptCacheLayout.QuestStartupFileName, questBytes, pluginPaths);
        BakeQuestOwners(pluginPaths, questOwners, assetCacheRoot);
        return sha;
    }

    public static void BakeQuestOwners(
        IReadOnlyList<string> pluginPaths,
        IReadOnlyList<string> questOwners,
        string assetCacheRoot)
    {
        ArgumentNullException.ThrowIfNull(pluginPaths);
        ArgumentNullException.ThrowIfNull(questOwners);
        var recordsDir = RecordsPath(assetCacheRoot, RecordsFingerprint(pluginPaths));
        WriteCacheBytes(recordsDir, QuestOwnersFileName, EncodeQuestOwners(questOwners), pluginPaths);
    }

    public static byte[] EncodeQuestOwners(IReadOnlyList<string> owners) =>
        Encoding.UTF8.GetBytes(QuestOwnersHeader + "\n" + string.Concat(owners.Select(owner => owner + "\n")) + "end " + owners.Count + "\n");

    public static IReadOnlyList<string>? DecodeQuestOwners(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines[0] != QuestOwnersHeader || lines[^1] != "end " + (lines.Length - 2)) return null;
        return lines[1..^1];
    }

    public static void WriteCacheBytes(
        string fingerprintDir,
        string fileName,
        ReadOnlySpan<byte> bytes,
        IReadOnlyList<string>? pluginPaths = null)
    {
        Directory.CreateDirectory(fingerprintDir);
        var path = Path.Combine(fingerprintDir, fileName);
        File.WriteAllBytes(path, bytes);
        if (pluginPaths is null) return;
        WriteManifest(
            fingerprintDir,
            RecordsFingerprint(pluginPaths),
            PluginStamp.ConverterFormat,
            pluginPaths,
            [new RecordCacheArtifact(fileName, Sha256Hex.Of(bytes), bytes.Length)]);
        var recordsRoot = Directory.GetParent(fingerprintDir)?.FullName;
        if (recordsRoot is not null) PruneFingerprintDirs(recordsRoot, fingerprintDir);
    }

    public static void WriteManifest(
        string fingerprintDir,
        string fingerprint,
        int converterFormat,
        IReadOnlyList<string> pluginPaths,
        IReadOnlyList<RecordCacheArtifact> artifacts)
    {
        var path = Path.Combine(fingerprintDir, "manifest.json");
        var kept = KeptArtifacts(path, fingerprint, artifacts);
        var manifest = new
        {
            format = ManifestFormatVersion,
            fingerprint,
            radicle_commit = RadiclePin.Commit,
            radicle_abi = RadiclePin.AbiVersion,
            converter = converterFormat,
            plugins = PluginStats(pluginPaths).Select(PluginStamp.Line).ToArray(),
            artifacts = kept.Concat(artifacts).Select(artifact => new
            {
                name = artifact.Name,
                sha256 = artifact.Sha256,
                bytes = artifact.Bytes,
            }).ToArray(),
        };
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"QuestCacheStore cleanup failed for '{temp}': {e.Message}");
            }
        }
    }

    public static List<RecordCacheArtifact> KeptArtifacts(
        string manifestPath,
        string fingerprint,
        IReadOnlyList<RecordCacheArtifact> written)
    {
        var kept = new List<RecordCacheArtifact>();
        try
        {
            if (!File.Exists(manifestPath)) return kept;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("fingerprint", out var recorded) || recorded.GetString() != fingerprint) return kept;
            if (!root.TryGetProperty("artifacts", out var list)) return kept;
            foreach (var item in list.EnumerateArray())
            {
                var name = item.GetProperty("name").GetString();
                if (name is null || written.Any(artifact => artifact.Name == name)) continue;
                kept.Add(new RecordCacheArtifact(name, item.GetProperty("sha256").GetString() ?? "",
                    item.GetProperty("bytes").GetInt64()));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                      or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            kept.Clear();
        }
        return kept;
    }

    public static void PruneFingerprintDirs(string recordsRoot, string keepFingerprintDir)
    {
        if (!string.Equals(Path.GetFileName(recordsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                "records", StringComparison.OrdinalIgnoreCase))
            return;
        if (!Directory.Exists(recordsRoot)) return;
        var keepFull = Path.GetFullPath(keepFingerprintDir);
        var dirs = new List<(string Dir, DateTime Written)>();
        foreach (var dir in Directory.EnumerateDirectories(recordsRoot))
        {
            try { dirs.Add((dir, Directory.GetLastWriteTimeUtc(dir))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"QuestCacheStore stat failed for '{dir}': {e.Message}");
            }
        }

        foreach (var (dir, _) in dirs
                 .OrderByDescending(d => string.Equals(Path.GetFullPath(d.Dir), keepFull, StringComparison.OrdinalIgnoreCase))
                 .ThenByDescending(d => d.Written)
                 .Skip(KeepFingerprintDirs))
        {
            try { Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"QuestCacheStore prune failed for '{dir}': {e.Message}");
            }
        }
    }
}
