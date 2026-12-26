using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AssetResolver = Radicle.Interop.AssetResolver;

namespace OpenCommonwealth.Services;

public sealed record Ba2DataFile(string Source, Func<byte[]> Read, long Length)
{
    public long? LastWriteTicks { get; init; }
}

public readonly record struct Ba2NifOrigin(string Path, bool FromArchive);

public readonly record struct Ba2DdsHit(string Path, Ba2LooseHit? Loose = null, Ba2ArchiveAsset? Archive = null);

public readonly record struct Ba2ArchiveAsset(
    string ArchivePath,
    int ArchiveIndex,
    int EntryIndex,
    string Key,
    long Length,
    bool? PartialMipChain);

public readonly record struct Ba2LooseHit(string Path, string Key, AssetResolver Resolver);

public readonly record struct Ba2AssetHit(
    string Path,
    Ba2ArchiveAsset? Archive,
    long Length,
    string? LooseKey = null,
    AssetResolver? LooseResolver = null)
{
    public string? ArchiveKey => Archive?.Key;
}

public sealed class Ba2PreparedSessionRoots : IDisposable
{
    private AssetResolver? _resolver;
    private AssetResolver? _loose;
    private long _looseCacheSessionId;

    internal string[] Roots { get; }
    internal string[]? Archives { get; }
    internal AssetResolver? Resolver => _resolver;
    internal AssetResolver? Loose => _loose;
    public long LooseCacheSessionId => Volatile.Read(ref _looseCacheSessionId);
    internal List<string> Failures { get; }
    internal bool LooseFirst { get; }

    internal Ba2PreparedSessionRoots(
        string[] roots,
        string[]? archives,
        (AssetResolver? Resolver, AssetResolver? Loose, long SessionId) handles,
        List<string> failures,
        bool looseFirst = true)
    {
        Roots = roots;
        Archives = archives;
        _resolver = handles.Resolver;
        _loose = handles.Loose;
        _looseCacheSessionId = handles.SessionId;
        Failures = failures;
        LooseFirst = looseFirst;
    }

    internal (AssetResolver? Resolver, AssetResolver? Loose, long LooseCacheSessionId) Detach()
    {
        var resolver = Interlocked.Exchange(ref _resolver, null);
        var loose = Interlocked.Exchange(ref _loose, null);
        var sessionId = Interlocked.Exchange(ref _looseCacheSessionId, 0);
        return (resolver, loose, sessionId);
    }

    public void Dispose()
    {
        var (resolver, loose, sessionId) = Detach();
        Ba2SessionLoader.SafeTeardown(() => resolver?.Dispose());
        Ba2SessionLoader.SafeTeardown(() => loose?.Dispose());
        if (sessionId > 0)
            Ba2SessionLoader.SafeTeardown(() => Ba2AssetResolver.CloseLooseCacheSessionAction?.Invoke(sessionId));
    }
}

public static class Ba2SessionLoader
{
    private static readonly Regex DriveLetterPrefix = new(@"^[A-Za-z]:[\\/]", RegexOptions.Compiled);

    public static bool HasFullMipChain(int stored, int width, int height) =>
        stored >= BitOperations.Log2((uint)Math.Max(width, height)) + 1;

    public static bool HasPartialMipChain(int stored, int width, int height) =>
        stored > 1 && !HasFullMipChain(stored, width, height);

    public static string Norm(string p) => Fo4VfsConfig.Normalize(p).Replace('/', '\\');

    public static bool IsAbsoluteOnAnyHost(string p) =>
        Path.IsPathRooted(p) || DriveLetterPrefix.IsMatch(p);

    public static string StripDevAbsolutePrefix(string rel)
    {
        if (rel.StartsWith("data\\", StringComparison.OrdinalIgnoreCase)) rel = rel[5..];
        if (!IsAbsoluteOnAnyHost(rel)) return rel;
        foreach (var marker in new[] { "materials\\", "textures\\", "meshes\\" })
        {
            var idx = rel.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return rel[idx..];
        }
        return rel;
    }

    public static List<string> LookupKeys(string rel) => LookupKeys(rel, "textures");

    public static List<string> LookupKeys(string rel, string topFolder)
    {
        var norm = Norm(rel);
        var keys = new List<string> { norm };
        var prefix = topFolder + "\\";
        if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) keys.Add(prefix + norm);
        return keys;
    }

    public static string HashKey(string s) => Sha256Hex.Hex(SHA1.HashData(Encoding.UTF8.GetBytes(s)), 8);

    internal readonly record struct FallbackSpec(string PrefixFolder, string SubfolderName, bool IncludeFileName);

    internal static string? ResolveFallbackFile(
        (string NifPath, string Rel, string TextureRoot) paths,
        bool hasActiveSession,
        string texCacheDir,
        in FallbackSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(paths.TextureRoot) && HostPath.DirExists(paths.TextureRoot))
        {
            if (HostPath.ResolveFile(Path.Combine(paths.TextureRoot, paths.Rel)) is { } direct) return direct;
            var prefix = spec.PrefixFolder + "\\";
            if (paths.Rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && HostPath.ResolveFile(Path.Combine(paths.TextureRoot, paths.Rel[prefix.Length..])) is { } stripped)
                return stripped;
            if (HostPath.ResolveFile(Path.Combine(paths.TextureRoot, spec.SubfolderName, paths.Rel)) is { } nested) return nested;
            if (spec.IncludeFileName && HostPath.ResolveFile(Path.Combine(paths.TextureRoot, Path.GetFileName(paths.Rel))) is { } flat) return flat;
        }
        return hasActiveSession ? null : SearchNifAncestors(paths.NifPath, paths.Rel, texCacheDir, spec);
    }

    private static string? SearchNifAncestors(string nifPath, string rel, string texCacheDir, in FallbackSpec spec)
    {
        string? nifDir = null;
        try { nifDir = Path.GetDirectoryName(Path.GetFullPath(nifPath)); }
        catch (Exception ex) { DebugLog.Exception("Texture.Fallback", ex); }
        if (nifDir == null || nifDir.StartsWith(texCacheDir, StringComparison.OrdinalIgnoreCase)) return null;
        for (var dir = nifDir; dir != null; dir = Path.GetDirectoryName(dir))
        {
            if (HostPath.ResolveFile(Path.Combine(dir, rel)) is { } hit) return hit;
            if (HostPath.ResolveFile(Path.Combine(dir, spec.SubfolderName, rel)) is { } nestedHit) return nestedHit;
        }
        return spec.IncludeFileName ? HostPath.ResolveFile(Path.Combine(nifDir, Path.GetFileName(rel))) : null;
    }

    internal static (string Key, string Path) ExtractedName(string archivePath, string innerKey, string texCacheDir)
    {
        long stamp = 0;
        try { stamp = File.GetLastWriteTimeUtc(archivePath).Ticks; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { stamp = 0; }
        var key = HashKey(archivePath.ToLowerInvariant() + "|" + stamp + "|" + innerKey);
        var ext = Path.GetExtension(innerKey);
        return (key, Path.Combine(texCacheDir, "ba2_" + key + (string.IsNullOrEmpty(ext) ? ".dds" : ext)));
    }

    internal static string ExtractLocked(string texCacheDir, string outPath, object keyLock, Func<byte[]> readArchive)
    {
        lock (keyLock)
        {
            if (File.Exists(outPath)) return outPath;
            ProcessTemp.SweepDeadInOnce(texCacheDir);
            var tmp = ProcessTemp.PathFor(outPath);
            File.WriteAllBytes(tmp, readArchive());
            ProcessTemp.MoveWithRetry(tmp, outPath);
            return outPath;
        }
    }

    public static void SafeTeardown(Action action)
    {
        try { action(); }
        catch (Exception ex) { DebugLog.Exception("Texture.Shutdown", ex); }
    }

    internal static AssetResolver? OpenLooseResolver(string[] roots, List<string> failures)
    {
        if (roots.Length == 0) return null;
        try { return AssetResolver.OpenRoots(roots, Array.Empty<string>()); }
        catch (Exception ex) { failures.Add($"loose roots: {ex.Message}"); return null; }
    }

    internal static (AssetResolver? Resolver, string[]? Archives) OpenResolver(string[]? archives, List<string> failures)
    {
        if (archives == null) return (null, null);
        if (archives.Length == 0) return (null, archives);
        try { return (AssetResolver.OpenRoots(Array.Empty<string>(), archives), archives); }
        catch (Exception ex)
        {
            DebugLog.Exception("Texture.AssetResolver", ex);
            return RetryOpenArchives(archives, ex, failures);
        }
    }

    private static (AssetResolver? Resolver, string[]? Archives) RetryOpenArchives(
        string[] archives,
        Exception initialError,
        List<string> failures)
    {
        var readable = new List<string>();
        foreach (var archive in archives)
        {
            try { using var probe = AssetResolver.OpenRoots(Array.Empty<string>(), [archive]); readable.Add(archive); }
            catch (Exception one) { failures.Add($"archive {archive}: {one.Message}"); }
        }
        if (readable.Count == archives.Length) { failures.Add($"asset roots: {initialError.Message}"); return (null, null); }
        if (readable.Count == 0) return (null, Array.Empty<string>());
        try
        {
            var kept = readable.ToArray();
            return (AssetResolver.OpenRoots(Array.Empty<string>(), kept), kept);
        }
        catch (Exception retry) { failures.Add($"asset roots: {retry.Message}"); return (null, null); }
    }
}
