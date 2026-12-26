using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services;

public static class PluginStamp
{
    public const int ConverterFormat = 10;

    public static string Line((string Name, long Size, long LastWriteUtcTicks) plugin) =>
        $"{plugin.Name.ToLowerInvariant()}|{plugin.Size}|{plugin.LastWriteUtcTicks}";

    public static void AppendLines(IncrementalHash hash, IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins)
    {
        foreach (var plugin in plugins)
            hash.AppendData(Encoding.UTF8.GetBytes(Line(plugin) + "\n"));
    }

    public static string LoadOrderHash(
        string radicleCommit,
        int abiVersion,
        int converterFormat,
        IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"radicle {radicleCommit}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"abi {abiVersion}\n"));
        hash.AppendData(Encoding.UTF8.GetBytes($"converter {converterFormat}\n"));
        AppendLines(hash, plugins);
        return Sha256Hex.Hex(hash.GetHashAndReset());
    }

    public static (long Size, long Ticks) Of(FileInfo info) => (info.Length, info.LastWriteTimeUtc.Ticks);

    public static (string Name, long Size, long LastWriteUtcTicks) Stat(string name, string? path)
    {
        var info = string.IsNullOrEmpty(path) ? null : new FileInfo(path);
        var (size, ticks) = info is { Exists: true } ? Of(info) : (-1L, 0L);
        return (name, size, ticks);
    }

    public static string SourceHash(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins, string header)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(header));
        AppendLines(hash, plugins);
        return Sha256Hex.Hex(hash.GetHashAndReset(), 8);
    }

    public static string PluginsHash(IEnumerable<(string Name, long Size, long LastWriteUtcTicks)> plugins)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendLines(hash, plugins);
        return Sha256Hex.Hex(hash.GetHashAndReset());
    }

    // Invariant: an uncomputable current stamp must read as stale; only a missing recorded stamp has no opinion.
    public static bool Mismatch(string? recorded, string? current) =>
        string.IsNullOrEmpty(current)
        || (!string.IsNullOrEmpty(recorded) && !string.Equals(recorded, current, StringComparison.OrdinalIgnoreCase));
}

public sealed class SettledReads<TKey, TValue> where TKey : notnull
{
    private readonly Dictionary<TKey, (TValue? Value, ExceptionDispatchInfo? Failure)> _reads = new();
    private readonly Func<Exception, bool> _settles;

    public SettledReads(Func<Exception, bool> settles) => _settles = settles;

    public TValue Get(TKey key, Func<TKey, TValue> read)
    {
        lock (_reads) if (_reads.TryGetValue(key, out var known)) return Settled(known);
        (TValue?, ExceptionDispatchInfo?) result;
        try { result = (read(key), null); }
        catch (Exception e) when (_settles(e)) { result = (default, ExceptionDispatchInfo.Capture(e)); }
        lock (_reads) _reads[key] = result;
        return Settled(result);
    }

    public void ForgetFailures()
    {
        lock (_reads)
            foreach (var key in _reads.Where(read => read.Value.Failure != null).Select(read => read.Key).ToList()) _reads.Remove(key);
    }

    private static TValue Settled((TValue? Value, ExceptionDispatchInfo? Failure) read)
    {
        read.Failure?.Throw();
        return read.Value!;
    }
}

public sealed class CellPluginStamp
{
    private const char NamesSeparator = '@';
    private const char NameSeparator = '|';
    private const int DigestHexLength = 64;

    private readonly IReadOnlyList<(string Name, long Size, long LastWriteUtcTicks)> _plugins;
    private readonly Dictionary<string, int> _indexByName = new(StringComparer.OrdinalIgnoreCase);
    private string? _wholeSet;

    // Constraint: at least the widest source radius a cell build reads from its neighbours (the ground occlusion bake).
    public const int NeighbourRadius = 2;

    public string Shared { get; }

    public CellPluginStamp(IReadOnlyList<(string Name, long Size, long LastWriteUtcTicks)> plugins, IEnumerable<int> sharedIndices)
    {
        _plugins = plugins;
        for (var i = 0; i < plugins.Count; i++) _indexByName.TryAdd(plugins[i].Name, i);
        Shared = PluginStamp.PluginsHash(Pick(sharedIndices).Select(i => plugins[i]));
    }

    public string For(IEnumerable<int> cellIndices)
    {
        var picked = Pick(cellIndices);
        var cell = PluginStamp.PluginsHash(picked.Select(i => _plugins[i]));
        return Sha256Hex.OfText($"{Shared}\n{cell}") + NamesSeparator + string.Join(NameSeparator, picked.Select(i => _plugins[i].Name.ToLowerInvariant()));
    }

    public static bool IsPerCell(string? recorded) => recorded?.Contains(NamesSeparator) == true;

    public static bool IsValidPerCell(string? recorded)
    {
        if (string.IsNullOrEmpty(recorded)) return false;
        var at = recorded.IndexOf(NamesSeparator);
        if (at != DigestHexLength || at >= recorded.Length - 1) return false;
        for (var i = 0; i < at; i++)
            if (!char.IsAsciiHexDigit(recorded[i])) return false;
        foreach (var name in recorded[(at + 1)..].Split(NameSeparator))
            if (string.IsNullOrWhiteSpace(name)) return false;
        return true;
    }

    public static string? SelectStamp(int manifestVersion, string? cellPlugins, string? wholeSetPlugins) =>
        manifestVersion is >= ManifestCellStamp.LegacyFormatVersion and <= ManifestCellStamp.CurrentFormatVersion && IsValidPerCell(cellPlugins)
            ? cellPlugins
            : wholeSetPlugins;

    // A value without a name list is a whole-set hash from before per-cell stamps.
    public string? Current(string? recorded) => Current(recorded, []);

    // required: plugins that contribute to the cell now; one outside the recorded list changes the result.
    public string? Current(string? recorded, IEnumerable<int> required)
    {
        var at = recorded?.IndexOf(NamesSeparator) ?? -1;
        if (at < 0) return _wholeSet ??= PluginStamp.PluginsHash(_plugins);
        var indices = new List<int>();
        foreach (var name in recorded![(at + 1)..].Split(NameSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!_indexByName.TryGetValue(name, out var index)) return null;
            indices.Add(index);
        }
        indices.AddRange(required);
        return For(indices);
    }

    public static IEnumerable<int> Around(int x, int y, int radius, Func<int, int, IEnumerable<int>?> pluginsOfCell)
    {
        for (var dy = -radius; dy <= radius; dy++)
            for (var dx = -radius; dx <= radius; dx++)
                if (pluginsOfCell(x + dx, y + dy) is { } plugins)
                    foreach (var plugin in plugins) yield return plugin;
    }

    private static List<int> Pick(IEnumerable<int> indices) => indices.Distinct().Order().ToList();
}
