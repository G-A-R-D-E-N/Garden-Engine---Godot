using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading.Tasks;
using System;
using OpenCommonwealth.Services.Terrain.Horizon;

namespace OpenCommonwealth.Services.Terrain;

public sealed class TerrainPageResidency
{
    private sealed class Entry
    {
        public int Layer;
        public long LastUsed;
        public int ResidentChildren;
        public bool Pinned;
    }

    private readonly int _rootLevel;
    private readonly Dictionary<TerrainNodeId, Entry> _entries = new();
    private readonly Stack<int> _freeLayers = new();

    public int Capacity { get; }
    public int Count => _entries.Count;

    public TerrainPageResidency(int capacity, int rootLevel)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        _rootLevel = rootLevel;
        for (int layer = capacity - 1; layer >= 0; layer--) _freeLayers.Push(layer);
    }

    public bool IsResident(TerrainNodeId id) => _entries.ContainsKey(id);

    public bool TryGetLayer(TerrainNodeId id, out int layer)
    {
        if (_entries.TryGetValue(id, out var e)) { layer = e.Layer; return true; }
        layer = -1;
        return false;
    }

    public void Touch(TerrainNodeId id, long frame)
    {
        for (var n = id; n.Level <= _rootLevel; n = n.Parent)
        {
            if (!_entries.TryGetValue(n, out var e)) continue;
            if (e.LastUsed == frame) break;
            e.LastUsed = frame;
        }
    }

    public int Admit(TerrainNodeId id, long frame, bool pin = false)
    {
        if (_entries.TryGetValue(id, out var existing))
        {
            existing.LastUsed = frame;
            existing.Pinned |= pin;
            return existing.Layer;
        }
        if (id.Level < _rootLevel && !_entries.ContainsKey(id.Parent)) return -1;

        if (_freeLayers.Count == 0)
        {
            if (id.Level < _rootLevel) Touch(id.Parent, frame);
            if (PickVictim(frame) is not { } victim) return -1;
            Remove(victim);
        }

        var entry = new Entry { Layer = _freeLayers.Pop(), LastUsed = frame, Pinned = pin };
        _entries[id] = entry;
        if (id.Level < _rootLevel && _entries.TryGetValue(id.Parent, out var parent)) parent.ResidentChildren++;
        return entry.Layer;
    }

    public int RemoveWhere(Func<TerrainNodeId, bool> match)
    {
        var doomed = _entries.Keys.Where(match).ToList();
        doomed.Sort((a, b) => a.Level.CompareTo(b.Level));
        foreach (var id in doomed) Remove(id);
        return doomed.Count;
    }

    private TerrainNodeId? PickVictim(long frame)
    {
        TerrainNodeId? best = null;
        Entry? bestEntry = null;
        foreach (var (id, e) in _entries)
        {
            if (e.Pinned || e.ResidentChildren > 0 || e.LastUsed == frame) continue;
            if (bestEntry == null || e.LastUsed < bestEntry.LastUsed ||
                (e.LastUsed == bestEntry.LastUsed && id.Level < best!.Value.Level))
            {
                best = id;
                bestEntry = e;
            }
        }
        return best;
    }

    private void Remove(TerrainNodeId id)
    {
        _entries.Remove(id, out var e);
        _freeLayers.Push(e!.Layer);
        if (id.Level < _rootLevel && _entries.TryGetValue(id.Parent, out var parent)) parent.ResidentChildren--;
    }
}

public interface ITextureBakeOperation
{
    byte[]? ReadSource();
    bool OutputIntact();
    bool Bake();
}

public sealed class TextureBakeCache
{
    public const int Version = 3;

    private sealed record Manifest(int Version, Dictionary<string, string> Textures);

    private readonly string _manifestPath;
    private readonly Dictionary<string, string> _stamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _done = new(StringComparer.Ordinal);
    private readonly HashSet<string> _forced = new(StringComparer.Ordinal);

    public int Baked { get; private set; }
    public int Reused { get; private set; }

    public TextureBakeCache(string manifestPath)
    {
        _manifestPath = manifestPath;
        try
        {
            ProcessTemp.SweepDead(manifestPath);
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(manifestPath));
            if (manifest is { Textures: { } textures } && manifest.Version == Version)
                foreach (var (key, stamp) in textures) _stamps[key] = stamp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                    or NotSupportedException)
        {
            _stamps.Clear();
        }
    }

    public static string Key(string texturePath) =>
        Path.ChangeExtension(texturePath.Replace('\\', '/').TrimStart('/').ToLowerInvariant(), null);

    public static string Stamp(ReadOnlySpan<byte> source) => Convert.ToHexString(SHA256.HashData(source));

    public bool Ensure(string key, bool force, ITextureBakeOperation operation)
    {
        bool forceNow = force && _forced.Add(key);
        if (!forceNow && _done.TryGetValue(key, out var done)) return done;
        _done[key] = false;

        var source = operation.ReadSource();
        if (source == null) return false;

        var stamp = Stamp(source);
        if (!forceNow && _stamps.TryGetValue(key, out var have) && have == stamp && operation.OutputIntact())
        {
            Reused++;
            return _done[key] = true;
        }

        if (!operation.Bake()) return false;

        _stamps[key] = stamp;
        Save();
        Baked++;
        return _done[key] = true;
    }

    private void Save()
    {
        var tmp = ProcessTemp.PathFor(_manifestPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_manifestPath)!);
            var sorted = _stamps.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value);
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(new Manifest(Version, sorted)));
            ProcessTemp.MoveWithRetry(tmp, _manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
        }
    }
}

public sealed class DiffuseColourCache
{
    public const int Version = 2;

    private readonly string _path;
    private readonly Dictionary<string, (string Stamp, Vector3? Colour)> _entries = new(StringComparer.Ordinal);
    private bool _dirty;

    public DiffuseColourCache(string path, bool useCache)
    {
        _path = path;
        if (useCache) Load();
    }

    public static float Round3(double v) => float.Parse(Text(v), CultureInfo.InvariantCulture);

    public Vector3? Resolve(string key, byte[]? source, Func<byte[], Vector3?> decode, out bool fromCache)
    {
        fromCache = false;
        if (source == null) return null;
        var stamp = TextureBakeCache.Stamp(source);
        if (_entries.TryGetValue(key, out var entry) && entry.Stamp == stamp)
        {
            fromCache = true;
            return entry.Colour;
        }
        var colour = decode(source);
        _entries[key] = (stamp, colour);
        _dirty = true;
        return colour;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(_path));
            var root = doc.RootElement;
            if (root.GetProperty("version").GetInt32() != Version) return;
            foreach (var t in root.GetProperty("textures").EnumerateObject())
            {
                var colour = t.Value.GetProperty("colour");
                _entries[t.Name] = (t.Value.GetProperty("stamp").GetString() ?? throw new FormatException("stamp"),
                    colour.ValueKind == JsonValueKind.Null
                        ? null
                        : new Vector3(colour[0].GetSingle(), colour[1].GetSingle(), colour[2].GetSingle()));
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                    or IndexOutOfRangeException or FormatException or IOException)
        {
            _entries.Clear();
        }
    }

    public void Save()
    {
        if (!_dirty) return;
        var lines = _entries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
            $"    \"{JsonEncodedText.Encode(kv.Key).Value}\": {{\"stamp\": \"{kv.Value.Stamp}\", \"colour\": " +
            (kv.Value.Colour is { } m ? $"[{Text(m.X)}, {Text(m.Y)}, {Text(m.Z)}]" : "null") + "}");

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        ProcessTemp.SweepDead(_path);
        var tmp = ProcessTemp.PathFor(_path);
        File.WriteAllText(tmp, $"{{\n  \"version\": {Version},\n  \"textures\": {{\n{string.Join(",\n", lines)}\n  }}\n}}\n");
        ProcessTemp.MoveWithRetry(tmp, _path);
        _dirty = false;
    }

    private static string Text(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
}
