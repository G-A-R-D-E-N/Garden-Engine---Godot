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

public interface IReliefBakeHost
{
    ReliefBakery.Source? FindSource(string normal);
    float[]? Solve(byte[] bytes, string provenance);
    void Log(string message);
    void Move(string source, string destination);
}

public sealed class ReliefBakery
{
    public const int Size = 256;

    public sealed record Source(string Provenance, byte[] Bytes);

    private readonly string _dirAbs;
    private readonly IReliefBakeHost _host;
    private readonly string _settings;
    private readonly Dictionary<string, string?> _done = new(StringComparer.Ordinal);
    private readonly HashSet<string> _forced = new(StringComparer.Ordinal);

    public int Generated { get; private set; }
    public int Reused { get; private set; }

    public ReliefBakery(string dirAbs, IReliefBakeHost host, string settings)
    {
        _dirAbs = dirAbs;
        _host = host;
        _settings = settings;
    }

    public static string Key(string normal) =>
        Path.ChangeExtension(normal.Replace('\\', '/').TrimStart('/').ToLowerInvariant(), null);

    public string? AbsPath(string key)
    {
        var path = Path.Combine(_dirAbs, key.Replace('/', Path.DirectorySeparatorChar) + ".bin");
        return PathContainment.IsInside(_dirAbs, path) ? path : null;
    }

    public string? Bake(string normal, bool force)
    {
        var key = Key(normal);
        bool forceNow = force && !_forced.Contains(key);
        if (!forceNow && _done.TryGetValue(key, out var done)) return done;
        if (force) _forced.Add(key);
        _done[key] = null;

        var abs = AbsPath(key);
        if (abs == null) { _host.Log($"  relief {key}: path escapes the relief cache; no relief."); return null; }

        Source? source;
        try { source = _host.FindSource(normal); }
        catch (Exception ex) { _host.Log($"  relief {key}: reading the normal map failed ({ex.Message}); no relief."); return null; }
        if (source == null) { _host.Log($"  relief {key}: normal map not found; no relief."); return null; }

        var fingerprint = ReliefCache.Fingerprint(source.Bytes, Size, _settings);
        if (!forceNow && ReliefCache.IsCurrent(abs, fingerprint, Size))
        {
            Reused++;
            return _done[key] = key;
        }

        var sw = Stopwatch.StartNew();
        float[]? heights;
        try { heights = _host.Solve(source.Bytes, source.Provenance); }
        catch (Exception ex) { _host.Log($"  relief {key}: solving {source.Provenance} failed ({ex.Message}); no relief."); return null; }
        if (heights == null || heights.Length != Size * Size)
        {
            _host.Log($"  relief {key}: couldn't decode {source.Provenance}; no relief.");
            return null;
        }
        try { ReliefCache.Publish(abs, new ReliefMap { Size = Size, Heights = heights }, source.Provenance, fingerprint, _host.Move); }
        catch (Exception ex) { _host.Log($"  relief {key}: saving failed ({ex.Message}); no relief."); return null; }

        Generated++;
        _host.Log($"  relief {key}: built from {source.Provenance} in {sw.Elapsed.TotalMilliseconds:F0} ms{(forceNow ? " (forced)" : "")}.");
        return _done[key] = key;
    }
}

public static class ReliefCache
{
    public const int GenerationVersion = 2;

    public sealed record Meta(int Version, int Size, string Source, string Fingerprint, string Relief);

    public static string MetaPath(string reliefPath) => reliefPath + ".json";

    public static string Fingerprint(ReadOnlySpan<byte> source, int size, string settings)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"relief v{GenerationVersion} size {size} {settings}\n"));
        hash.AppendData(source);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static Meta? ReadMeta(string reliefPath)
    {
        try { return JsonSerializer.Deserialize<Meta>(File.ReadAllBytes(MetaPath(reliefPath))); }
        catch (Exception) { return null; }
    }

    public static bool IsCurrent(string reliefPath, string fingerprint, int size)
    {
        if (ReadMeta(reliefPath) is not { } meta || meta.Version != GenerationVersion || meta.Size != size
            || meta.Fingerprint != fingerprint)
            return false;
        try
        {
            if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(reliefPath))) != meta.Relief) return false;
            return ReliefMap.Load(reliefPath).Size == size;
        }
        catch (Exception) { return false; }
    }

    public static void Publish(string reliefPath, ReliefMap relief, string source, string fingerprint,
                               Action<string, string>? move = null)
    {
        move ??= (from, to) => ProcessTemp.MoveWithRetry(from, to);
        Directory.CreateDirectory(Path.GetDirectoryName(reliefPath)!);
        var metaPath = MetaPath(reliefPath);
        ProcessTemp.SweepDeadInOnce(Path.GetDirectoryName(reliefPath)!, ".tmp", unparsedIsLegacy: true);
        var tmp = ProcessTemp.PathFor(reliefPath);
        var metaTmp = ProcessTemp.PathFor(metaPath);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) relief.Write(fs);
            var written = ReliefMap.Load(tmp);
            if (written.Size != relief.Size
                || !MemoryMarshal.AsBytes(written.Heights.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(relief.Heights.AsSpan())))
                throw new InvalidDataException("the relief did not read back as written");
            var meta = new Meta(GenerationVersion, relief.Size, source, fingerprint,
                                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tmp))));
            File.WriteAllBytes(metaTmp, JsonSerializer.SerializeToUtf8Bytes(meta));
            File.Delete(metaPath);
            move(tmp, reliefPath);
            move(metaTmp, metaPath);
        }
        finally
        {
            TryDelete(tmp);
            TryDelete(metaTmp);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class ReliefMap
{
    public const uint Magic = 0x4852434F;
    public const int Version = 1;

    public required int Size { get; init; }
    public required float[] Heights { get; init; }

    public void Write(Stream stream)
    {
        if (Size < 1 || Heights.Length != Size * Size) throw new InvalidDataException("relief heights must be Size x Size");
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(Size);
        w.Write(MemoryMarshal.AsBytes(Heights.AsSpan()));
    }

    public static ReliefMap Load(string path)
    {
        using var r = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), System.Text.Encoding.UTF8);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("not a relief map");
        int version = r.ReadInt32();
        if (version != Version) throw new InvalidDataException($"relief map version {version}, expected {Version}");
        int size = r.ReadInt32();
        if (size < 1 || size > 8192) throw new InvalidDataException($"bad relief map size {size}");
        var heights = new float[size * size];
        r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(heights.AsSpan()));
        return new ReliefMap { Size = size, Heights = heights };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProcessTemp.SweepDead(path);
        var tmp = ProcessTemp.PathFor(path);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) Write(fs);
        ProcessTemp.MoveWithRetry(tmp, path);
    }
}
