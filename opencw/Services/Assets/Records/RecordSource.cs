namespace OpenCommonwealth.Services
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;


public static class RecordFingerprint
{
    public const int KeepFingerprintDirs = 4;
    public const int ManifestFormatVersion = 1;
    public const int ConverterFormat = 8;

    public readonly record struct RecordCacheArtifact(string Name, string Sha256, long Bytes);

    public static IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> PluginStats(RadicleEnvironment env)
    {
        foreach (var plugin in env.Plugins)
            yield return PluginStamp.Stat(Path.GetFileName(plugin.Path), plugin.Path);
    }

    public static string PluginsHash(RadicleEnvironment env) => PluginStamp.PluginsHash(PluginStats(env));

    private static readonly object PluginsCacheGate = new();
    private static (object Env, string Hash)? _pluginsCache;
    private static bool _pluginsFailureLogged;

    public static string? PluginsHashOrNull(RadicleEnvironment? env)
    {
        if (env is not { } radicle) return Uncomputable("no Radicle environment is loaded");
        lock (PluginsCacheGate)
        {
            if (_pluginsCache is { } hit && ReferenceEquals(hit.Env, radicle)) return hit.Hash;
            try
            {
                var hash = PluginsHash(radicle);
                _pluginsCache = (radicle, hash);
                return hash;
            }
            catch (Exception e) { return Uncomputable(e.Message); }
        }
    }

    private static string? Uncomputable(string reason)
    {
        if (!_pluginsFailureLogged)
        {
            _pluginsFailureLogged = true;
            Godot.GD.PushWarning($"[Stamp] the plugin set hash could not be computed ({reason}); compiled scenes and navmeshes " +
                                 "cannot be checked for staleness and are treated as stale.");
        }
        return null;
    }

    public static IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> PluginStats(IEnumerable<string> pluginPaths) =>
        pluginPaths.Select(path => PluginStamp.Stat(Path.GetFileName(path), path));

    public static string LoadOrderHash(RadicleEnvironment env, int converterFormat = 0) =>
        LoadOrderHash(PluginStats(env), converterFormat);

    public static string LoadOrderHash(IEnumerable<string> pluginPaths, int converterFormat = 0) =>
        LoadOrderHash(PluginStats(pluginPaths), converterFormat);

    private static string LoadOrderHash(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, int converterFormat)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"radicle {RadiclePin.Commit}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"abi {RadiclePin.AbiVersion}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"converter {converterFormat}\n"));
        PluginStamp.AppendLines(hash, plugins);
        return Sha256Hex.Hex(hash.GetHashAndReset());
    }

    public static string RecordsPath(string cacheRoot, string fingerprint) =>
        Path.Combine(cacheRoot, "records", fingerprint);

    public static string CacheDir(string cacheRoot, string fingerprint, string name) =>
        Path.Combine(RecordsPath(cacheRoot, fingerprint), name);

    public static string ContentSha256(ReadOnlySpan<byte> bytes) => Sha256Hex.Of(bytes);

    public static void WriteManifest(string fingerprintDir, string fingerprint, int converterFormat,
        RadicleEnvironment env, IReadOnlyList<RecordCacheArtifact> artifacts)
    {
        var kept = KeptArtifacts(Path.Combine(fingerprintDir, "manifest.json"), fingerprint, artifacts);
        var manifest = new
        {
            format = ManifestFormatVersion,
            fingerprint,
            radicle_commit = RadiclePin.Commit,
            radicle_abi = RadiclePin.AbiVersion,
            converter = converterFormat,
            plugins = PluginStats(env).Select(plugin => PluginStamp.Line(plugin)).ToArray(),
            artifacts = kept.Concat(artifacts).Select(artifact => new
            {
                name = artifact.Name,
                sha256 = artifact.Sha256,
                bytes = artifact.Bytes,
            }).ToArray(),
        };
        var path = Path.Combine(fingerprintDir, "manifest.json");
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint cleanup failed for '{temp}': {e.Message}"); }
        }
    }

    public static List<RecordCacheArtifact> KeptArtifacts(string manifestPath, string fingerprint,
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

    public static void WriteCacheBytes(string fingerprintDir, string fileName, ReadOnlySpan<byte> bytes,
        RecordSource? records = null)
    {
        Directory.CreateDirectory(fingerprintDir);
        var path = Path.Combine(fingerprintDir, fileName);
        File.WriteAllBytes(path, bytes);
        if (records is not null)
        {
            WriteManifest(fingerprintDir, records.RecordsFingerprint(), ConverterFormat,
                records.Environment,
                [new RecordCacheArtifact(fileName, ContentSha256(bytes), bytes.Length)]);
        }

        if (records is not null)
        {
            var recordsRoot = Directory.GetParent(fingerprintDir)?.FullName;
            if (recordsRoot is not null) PruneFingerprintDirs(recordsRoot, fingerprintDir);
        }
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
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint stat failed for '{dir}': {e.Message}"); }
        }

        foreach (var (dir, _) in dirs
                 .OrderByDescending(d => string.Equals(Path.GetFullPath(d.Dir), keepFull, StringComparison.OrdinalIgnoreCase))
                 .ThenByDescending(d => d.Written)
                 .Skip(KeepFingerprintDirs))
        {
            try { Directory.Delete(dir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning($"RecordFingerprint prune failed for '{dir}': {e.Message}"); }
        }
    }
}
}

namespace OpenCommonwealth.Services
{
using Radicle.Interop;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using StringTables = Radicle.Interop.StringTables;


public sealed class RecordSource : Ui.Records.IRecordSource
{
    private const int MaxUnsizedListLength = 1 << 16;

    private readonly Func<StringTables> _strings;
    private readonly Func<AssetResolver>? _archives;

    public RadicleEnvironment Environment { get; }

    public StringTables Strings => _strings();

    public RecordSource(RadicleEnvironment environment, Func<StringTables> strings, Func<AssetResolver>? archives = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(strings);
        Environment = environment;
        _strings = strings;
        _archives = archives;
    }

    public RecordSource(RadicleEnvironment environment, StringTables strings)
        : this(environment, () => strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
    }

    public string LoadOrderFingerprint(int converterFormat = 0) =>
        RecordFingerprint.LoadOrderHash(Environment, converterFormat);

    public string RecordsFingerprint() => LoadOrderFingerprint(RecordFingerprint.ConverterFormat);

    public string RecordsDirectory(string cacheRoot) => RecordFingerprint.RecordsPath(cacheRoot, RecordsFingerprint());

    public Record? Winner(FormKey key) => Environment.Winner(key);

    public string? GetField(Record record, string path, int index = 0) => Environment.GetField(record, path, index);

    public bool TryListSize(Record record, string path, out int size) => Environment.TryListSize(record, path, out size);

    public RecordInfo Info(Record record) => Environment.Info(record);

    public Record? FindEditorId(string editorId, string? signature = null) => Environment.FindEditorId(editorId, signature);

    public IReadOnlyList<Record> WinnersOf(string signature) => Environment.WinnersOf(signature);

    public IReadOnlyList<FormKey> Keywords(Record record) => Environment.RecordKeywords(record);

    public FormKey? LinkKey(Record record, string path, int index = 0) =>
        Environment.GetField(record, path, index) is { Length: > 0 } text && GameLoader.TryParseKey(text, out var key) ? key : null;

    public Record? Link(Record record, string path, int index = 0) => LinkKey(record, path, index) is { } key ? Winner(key) : null;

    public IReadOnlyList<FormKey> LinkKeys(Record record, string listPath)
    {
        var keys = new List<FormKey>();
        if (TryListSize(record, listPath, out var size))
        {
            for (var i = 0; i < size; i++) if (LinkKey(record, listPath, i) is { } key) keys.Add(key);
            return keys;
        }
        for (var i = 0; i < MaxUnsizedListLength && Environment.GetField(record, listPath, i) is { } text; i++)
            if (text.Length > 0 && GameLoader.TryParseKey(text, out var key)) keys.Add(key);
        return keys;
    }

    public AssetLocation? Locate(string path) => Archives.Locate(path);

    public byte[]? ReadArchive(string path) => Archives.Read(path);

    public SoundAsset? ReadSound(string name) => SoundAudio.Read(Archives, name);

    private AssetResolver Archives => _archives?.Invoke() ?? throw new InvalidOperationException("This record source has no archives.");
}
}
