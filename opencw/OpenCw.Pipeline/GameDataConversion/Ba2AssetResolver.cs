using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using AssetResolver = Radicle.Interop.AssetResolver;

namespace OpenCommonwealth.Services;

public static class Ba2AssetResolver
{
    public const long MaxDdsFileBytes = 1L << 29;
    public static readonly string TexCacheDir = Path.Combine(Path.GetTempPath(), "OpenCommonwealth_Tex");

    public static Func<byte[], object?>? MaterialParser { get; set; }
    public static Func<object?, string?>? MaterialDiffuseSelector { get; set; }
    public static Func<string, byte[]>? ReadLooseFileAction { get; set; }
    public static Func<long, string?, bool> WithinDdsCapFunc { get; set; } = static (len, _) => len >= 0 && len <= MaxDdsFileBytes;
    public static Func<string[], long>? OpenLooseCacheSessionAction { get; set; }
    public static Action<long>? CloseLooseCacheSessionAction { get; set; }
    public static Func<long, string[], string?>? LocateLooseCachedFunc { get; set; }
    public static Action? OnReleaseCaches { get; set; }

    private static readonly object _lock = new();
    private static readonly ConcurrentDictionary<string, object> _keyLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string?> _looseCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ReaderWriterLockSlim _archiveLife = new();
    private static readonly EventHandler ProcessExitHandler = static (_, _) => Shutdown();
    private static readonly List<string> _indexFailures = new();

    private static string[]? _sessionRoots;
    private static string[]? _sessionArchives;
    private static AssetResolver? _sessionResolver;
    private static AssetResolver? _looseResolver;
    private static long _looseCacheSessionId;
    private static int _processExitRegistered;
    private static int _noSessionWarned;

    public static bool SessionLooseFirst = true;
    public static bool LooseFirst => SessionLooseFirst;
    public static bool HasSessionRoots => _sessionRoots != null;
    public static bool IsProcessExitRegistered => Volatile.Read(ref _processExitRegistered) != 0;
    public static void SetLooseFirst(bool looseFirst) => SessionLooseFirst = looseFirst;
    public static IReadOnlyList<string> IndexFailures { get { lock (_lock) return _indexFailures.ToList(); } }
    public static void NoteIndexFailure(string what) { lock (_lock) { if (!_indexFailures.Contains(what)) _indexFailures.Add(what); } }
    public static string SourceName(string path) => TextureSourceNames.OriginalName(path);
    public static object LockFor(string key) => _keyLocks.GetOrAdd(key, static _ => new object());
    public static bool HasFullMipChain(int stored, int width, int height) => Ba2SessionLoader.HasFullMipChain(stored, width, height);
    public static bool HasPartialMipChain(int stored, int width, int height) => Ba2SessionLoader.HasPartialMipChain(stored, width, height);
    public static string Norm(string p) => Ba2SessionLoader.Norm(p);
    public static bool IsAbsoluteOnAnyHost(string p) => Ba2SessionLoader.IsAbsoluteOnAnyHost(p);
    public static string StripDevAbsolutePrefix(string rel) => Ba2SessionLoader.StripDevAbsolutePrefix(rel);
    public static List<string> LookupKeys(string rel) => Ba2SessionLoader.LookupKeys(rel);
    public static List<string> LookupKeys(string rel, string topFolder) => Ba2SessionLoader.LookupKeys(rel, topFolder);
    public static string HashKey(string s) => Ba2SessionLoader.HashKey(s);

    public static List<string> ListArchiveFiles(string prefix, string extension)
    {
        _archiveLife.EnterReadLock();
        try { return _sessionResolver?.List(prefix, extension).Select(l => l.Path.Replace('\\', '/')).ToList() ?? new List<string>(); }
        finally { _archiveLife.ExitReadLock(); }
    }

    public static List<string> ListSessionFiles(string prefix, string extension)
    {
        _archiveLife.EnterReadLock();
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            if (_looseResolver != null)
                foreach (var entry in _looseResolver.List(prefix, extension))
                {
                    string path = entry.Path.Replace('\\', '/');
                    if (seen.Add(path)) result.Add(path);
                }
            if (_sessionResolver != null)
                foreach (var entry in _sessionResolver.List(prefix, extension))
                {
                    string path = entry.Path.Replace('\\', '/');
                    if (seen.Add(path)) result.Add(path);
                }
            return result;
        }
        finally { _archiveLife.ExitReadLock(); }
    }

    public static bool HasDds(string nifPath, string relTexPath, string textureRoot = "")
        => ResolveDdsDeferredAndRecord(nifPath, relTexPath, textureRoot) != null;

    public static string? ResolveDdsPath(string nifPath, string relTexPath, string textureRoot = "")
        => ResolveDdsAndRecord(nifPath, relTexPath, textureRoot)?.Path;

    public static (string Path, Ba2DataFile File)? ResolveDdsData(string nifPath, string relTexPath, string textureRoot = "")
    {
        if (ResolveDdsDeferredAndRecord(nifPath, relTexPath, textureRoot) is not { } found) return null;
        if (found.Archive is not { } asset)
            return (found.Path, LooseDataFile(found.Path, found.Loose?.Key, found.Loose?.Resolver));
        return (found.Path, File.Exists(found.Path) ? LooseDataFile(found.Path) : ArchiveDataFile(asset));
    }

    public static Ba2DataFile? FindDdsData(string nifPath, string relTexPath, string textureRoot = "")
    {
        var found = ResolveDdsPathCore(nifPath, relTexPath, textureRoot, deferArchiveExtraction: true, computeExtractPath: false, enforceArchiveCap: true);
        if (found is not { } hit) return null;
        return hit.Archive is { } asset
            ? ArchiveDataFile(asset)
            : LooseDataFile(hit.Path, hit.Loose?.Key, hit.Loose?.Resolver);
    }

    public static (string Path, Ba2DataFile? File)? ResolveDdsPrefill(string nifPath, string relTexPath)
    {
        if (ResolveDdsPathCore(nifPath, relTexPath, "", deferArchiveExtraction: true) is not { } found || found.Loose != null) return null;
        if (found.Archive is not { } asset) return (found.Path, LooseDataFile(found.Path));
        if (asset.PartialMipChain == true) return (found.Path, null);
        return asset.PartialMipChain == false && ExtractFromArchive(asset) is { } path ? (path, LooseDataFile(path)) : null;
    }

    public static string? ResolveBgsmDiffuse(string nifPath, string bgsmRelPath, string textureRoot)
    {
        var mat = ResolveMaterial(nifPath, bgsmRelPath, textureRoot);
        return mat != null ? (MaterialDiffuseSelector?.Invoke(mat) ?? "").TrimEnd('\0') : null;
    }

    public static string? ResolveMaterialPath(string nifPath, string materialRelPath, string textureRoot = "")
        => ResolveMaterialHit((nifPath ?? "").Trim().Trim('"'), (materialRelPath ?? "").Trim().Trim('"'), (textureRoot ?? "").Trim().Trim('"'))?.Path;

    public static bool HasMaterial(string nifPath, string materialRelPath)
        => ResolveMaterialHit((nifPath ?? "").Trim().Trim('"'), (materialRelPath ?? "").Trim().Trim('"'), "", deferArchiveExtraction: true) != null
           || LocateArchive(LookupKeys(StripDevAbsolutePrefix(Norm((materialRelPath ?? "").Trim().Trim('"'))), "materials")) != null;

    public static object? ResolveMaterial(string nifPath, string materialRelPath, string textureRoot = "")
    {
        var hit = ResolveMaterialHit((nifPath ?? "").Trim().Trim('"'), (materialRelPath ?? "").Trim().Trim('"'), (textureRoot ?? "").Trim().Trim('"'), deferArchiveExtraction: true);
        if (hit is not { } found) return null;
        try
        {
            var data = found.Loose is { } loose ? ReadLoose(loose.Key, loose.Path, loose.Resolver)
                : found.Archive is { } asset ? ReadArchive(asset)
                : ReadConfiguredLooseFile(found.Path);
            return MaterialParser?.Invoke(data);
        }
        catch (Exception ex) { DebugLog.Exception("Texture.MaterialParse", ex); return null; }
    }

    public static Ba2DataFile? FindDataFile(string rel)
    {
        var key = Norm(rel);
        if (NoSession(rel)) return null;
        if (!SessionLooseFirst && LocateArchive([key]) is { } archivedFirst) return ArchiveDataFile(archivedFirst);
        if (LooseInSession([key]) is { } sessionLoose) return LooseDataFile(sessionLoose.Path, sessionLoose.Key, sessionLoose.Resolver);
        return LocateArchive([key]) is { } asset ? ArchiveDataFile(asset) : null;
    }

    public static Ba2DataFile? FindNifData(string relPath) => NifLookup(relPath, false) is not { } hit ? null
        : hit.Archive is { } asset ? ArchiveDataFile(asset) : LooseDataFile(hit.Path, hit.LooseKey, hit.LooseResolver);

    public static Ba2DataFile? FindTextureData(string relPath)
    {
        relPath = (relPath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        var rel = StripDevAbsolutePrefix(Norm(relPath));
        if (NoSession(rel)) return null;
        return NifHit(LookupKeys(rel), false) is not { } hit ? null
            : hit.Archive is { } asset ? ArchiveDataFile(asset) : LooseDataFile(hit.Path, hit.LooseKey, hit.LooseResolver);
    }

    public static string? ResolveNif(string relPath) => NifLookup(relPath, true)?.Path;

    public static bool TryResolveNif(string relPath, out string? resolved, out string? error)
    {
        resolved = null;
        error = null;
        if (NifLookup(relPath, false) is not { } hit) return false;
        if (hit.Archive is not { } asset) { resolved = hit.Path; return true; }
        resolved = ExtractFromArchive(asset, out error);
        if (resolved != null) return true;
        error ??= $"archive extraction failed for {asset.Key} ({Path.GetFileName(asset.ArchivePath)})";
        return false;
    }

    public static Ba2NifOrigin? NifSource(string relPath)
    {
        if (NifLookup(relPath, false) is not { } hit) return null;
        return hit.ArchiveKey is { } key
            ? new Ba2NifOrigin(Ba2SessionLoader.ExtractedName(hit.Path, key, TexCacheDir).Path, true)
            : new Ba2NifOrigin(hit.Path, false);
    }

    public static Ba2PreparedSessionRoots PrepareSessionRoots(
        IEnumerable<string> roots,
        IEnumerable<string>? archives = null,
        string? orderFailure = null,
        bool looseFirst = true)
    {
        var sessionRoots = roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var sessionArchives = archives?.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var failures = new List<string>();
        var (resolver, used) = Ba2SessionLoader.OpenResolver(sessionArchives, failures);
        var loose = Ba2SessionLoader.OpenLooseResolver(sessionRoots, failures);
        var looseCacheSessionId = loose != null ? OpenLooseCacheSession(sessionRoots) : 0;
        if (!string.IsNullOrWhiteSpace(orderFailure) && !failures.Contains(orderFailure)) failures.Add(orderFailure);
        return new Ba2PreparedSessionRoots(sessionRoots, used, (resolver, loose, looseCacheSessionId), failures, looseFirst);
    }

    public static void ApplyPreparedSessionRoots(Ba2PreparedSessionRoots prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        lock (_lock) _indexFailures.Clear();
        var handles = prepared.Detach();
        _archiveLife.EnterWriteLock();
        try { SwapSessionLocked(prepared, handles); }
        finally { _archiveLife.ExitWriteLock(); }
        lock (_lock)
        {
            foreach (var failure in prepared.Failures)
                if (!_indexFailures.Contains(failure)) _indexFailures.Add(failure);
        }
        ReleaseCaches();
    }

    public static void SetSessionRoots(IEnumerable<string> roots, IEnumerable<string>? archives = null, bool looseFirst = true)
    {
        using var prepared = PrepareSessionRoots(roots, archives, null, looseFirst);
        ApplyPreparedSessionRoots(prepared);
    }

    public static void ReleaseCaches()
    {
        _archiveLife.EnterWriteLock();
        try
        {
            _keyLocks.Clear();
            _looseCache.Clear();
            OnReleaseCaches?.Invoke();
            var previousLooseCacheSession = _looseCacheSessionId;
            _looseCacheSessionId = _looseResolver != null && _sessionRoots != null ? OpenLooseCacheSession(_sessionRoots) : 0;
            if (_looseCacheSessionId > 0) EnsureProcessExitRegistered();
            if (previousLooseCacheSession > 0) CloseLooseCacheSessionAction?.Invoke(previousLooseCacheSession);
            TextureSourceNames.Clear();
        }
        finally { _archiveLife.ExitWriteLock(); }
    }

    public static void Shutdown()
    {
        AssetResolver? resolver;
        AssetResolver? loose;
        long looseCacheSessionId;
        _archiveLife.EnterWriteLock();
        try
        {
            resolver = _sessionResolver;
            loose = _looseResolver;
            looseCacheSessionId = _looseCacheSessionId;
            _sessionRoots = null;
            _sessionArchives = null;
            _sessionResolver = null;
            _looseResolver = null;
            _looseCacheSessionId = 0;
            _looseCache.Clear();
            UnregisterProcessExit();
        }
        finally { _archiveLife.ExitWriteLock(); }
        Ba2SessionLoader.SafeTeardown(() => resolver?.Dispose());
        Ba2SessionLoader.SafeTeardown(() => loose?.Dispose());
        if (looseCacheSessionId > 0) Ba2SessionLoader.SafeTeardown(() => CloseLooseCacheSessionAction?.Invoke(looseCacheSessionId));
    }

    private static void SwapSessionLocked(
        Ba2PreparedSessionRoots prepared,
        (AssetResolver? Resolver, AssetResolver? Loose, long SessionId) handles)
    {
        var previous = _sessionResolver;
        var previousLoose = _looseResolver;
        var previousLooseCacheSession = _looseCacheSessionId;
        _sessionRoots = prepared.Roots;
        _sessionArchives = prepared.Archives;
        _sessionResolver = handles.Resolver;
        _looseResolver = handles.Loose;
        _looseCacheSessionId = handles.SessionId;
        if (handles.SessionId > 0) EnsureProcessExitRegistered();
        _looseCache.Clear();
        SessionLooseFirst = prepared.LooseFirst;
        previous?.Dispose();
        previousLoose?.Dispose();
        if (previousLooseCacheSession > 0) CloseLooseCacheSessionAction?.Invoke(previousLooseCacheSession);
    }

    private readonly record struct MaterialHit(string Path, Ba2LooseHit? Loose = null, Ba2ArchiveAsset? Archive = null);

    private static Ba2DdsHit? ResolveDdsAndRecord(string nifPath, string relTexPath, string textureRoot)
    {
        var found = ResolveDdsPathCore(nifPath, relTexPath, textureRoot);
        DependencyScope.RecordTexture((nifPath ?? "").Trim().Trim('"'), (relTexPath ?? "").Trim().Trim('"'),
            (textureRoot ?? "").Trim().Trim('"'), found?.Path);
        return found;
    }

    private static Ba2DdsHit? ResolveDdsDeferredAndRecord(string nifPath, string relTexPath, string textureRoot)
    {
        var found = ResolveDdsPathCore(nifPath, relTexPath, textureRoot, deferArchiveExtraction: true, enforceArchiveCap: true);
        DependencyScope.RecordTexture((nifPath ?? "").Trim().Trim('"'), (relTexPath ?? "").Trim().Trim('"'),
            (textureRoot ?? "").Trim().Trim('"'), found?.Path);
        return found;
    }

    private static bool WithinArchiveDdsCap(Ba2ArchiveAsset asset, string labelPath)
    {
        TextureSourceNames.Record(labelPath, asset.Key);
        return !asset.Key.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || WithinDdsCapFunc(asset.Length, labelPath);
    }

    private static Ba2DdsHit? ResolveDdsPathCore(string nifPath, string relTexPath, string textureRoot, bool deferArchiveExtraction = false, bool computeExtractPath = true, bool enforceArchiveCap = false)
    {
        try
        {
            nifPath = (nifPath ?? "").Trim().Trim('"');
            relTexPath = (relTexPath ?? "").Trim().Trim('"');
            textureRoot = (textureRoot ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(relTexPath)) return null;
            if (relTexPath.EndsWith(".bgsm", StringComparison.OrdinalIgnoreCase))
            {
                var diffuse = ResolveBgsmDiffuse(nifPath, relTexPath, textureRoot);
                if (string.IsNullOrWhiteSpace(diffuse)) return null;
                relTexPath = diffuse;
            }
            return ResolveDds(nifPath, relTexPath, textureRoot, deferArchiveExtraction, computeExtractPath, enforceArchiveCap);
        }
        catch (Exception ex) { DebugLog.Exception("Texture.ResolveDdsPath", ex); return null; }
    }

    private static bool HasActiveSession => _sessionRoots is { Length: > 0 } || _sessionArchives is { Length: > 0 };

    private static Ba2DdsHit? ResolveDds(string nifPath, string rel, string textureRoot, bool deferArchiveExtraction, bool computeExtractPath = true, bool enforceArchiveCap = false)
    {
        if (IsAbsoluteOnAnyHost(rel) && HostPath.ResolveFile(rel) is { } exact) return new Ba2DdsHit(exact);
        rel = StripDevAbsolutePrefix(Norm(rel));
        bool triedArchive = false;
        if (!SessionLooseFirst && _sessionRoots != null)
        {
            triedArchive = true;
            if (ResolveDdsArchive(rel, deferArchiveExtraction, computeExtractPath, enforceArchiveCap) is { } archived) return archived;
        }
        if (LooseInSession(LookupKeys(rel)) is { } loose) return new Ba2DdsHit(loose.Path, loose);
        var spec = new Ba2SessionLoader.FallbackSpec("textures", "Textures", true);
        if (Ba2SessionLoader.ResolveFallbackFile((nifPath, rel, textureRoot), HasActiveSession, TexCacheDir, spec) is { } hit) return new Ba2DdsHit(hit);
        return triedArchive ? null : ResolveDdsArchive(rel, deferArchiveExtraction, computeExtractPath, enforceArchiveCap);
    }

    private static Ba2DdsHit? ResolveDdsArchive(string rel, bool deferExtraction, bool computeExtractPath = true, bool enforceArchiveCap = false)
    {
        if (!deferExtraction) return ResolveFromArchives(rel, "textures") is { } extracted ? new Ba2DdsHit(extracted) : null;
        if (LocateArchive(LookupKeys(rel)) is not { } asset) return null;
        string path = computeExtractPath
            ? Ba2SessionLoader.ExtractedName(asset.ArchivePath, asset.Key, TexCacheDir).Path
            : asset.Key;
        if (enforceArchiveCap && !WithinArchiveDdsCap(asset, path)) return null;
        return new Ba2DdsHit(path, Archive: asset);
    }

    private static MaterialHit? ResolveMaterialHit(string nifPath, string rel, string textureRoot, bool deferArchiveExtraction = false)
    {
        if (IsAbsoluteOnAnyHost(rel) && HostPath.ResolveFile(rel) is { } exact) return new MaterialHit(exact);
        rel = StripDevAbsolutePrefix(Norm(rel));
        if (!SessionLooseFirst && _sessionRoots != null && ResolveMaterialArchive(rel, deferArchiveExtraction) is { } archived) return archived;
        if (LooseInSession(LookupKeys(rel, "materials")) is { } loose) return new MaterialHit(loose.Path, loose);
        var spec = new Ba2SessionLoader.FallbackSpec("materials", "Materials", false);
        if (Ba2SessionLoader.ResolveFallbackFile((nifPath, rel, textureRoot), HasActiveSession, TexCacheDir, spec) is { } hit) return new MaterialHit(hit);
        return ResolveMaterialArchive(rel, deferArchiveExtraction);
    }

    private static MaterialHit? ResolveMaterialArchive(string rel, bool deferExtraction)
    {
        if (!deferExtraction) return ResolveFromArchives(rel, "materials") is { } extracted ? new MaterialHit(extracted) : null;
        return LocateArchive(LookupKeys(rel, "materials")) is { } asset
            ? new MaterialHit(asset.Key, Archive: asset)
            : null;
    }

    private static string? ResolveFromArchives(string rel, string topFolder)
    {
        try { return LocateArchive(LookupKeys(rel, topFolder)) is { } asset ? ExtractFromArchive(asset) : null; }
        catch (Exception ex) { DebugLog.Exception("Texture.Archive", ex); return null; }
    }

    private static Ba2LooseHit? LooseInSession(List<string> keys)
    {
        _archiveLife.EnterReadLock();
        try { return ProbeLooseLocked(keys); }
        finally { _archiveLife.ExitReadLock(); }
    }

    private static Ba2LooseHit? ProbeLooseLocked(List<string> keys)
    {
        var resolver = _looseResolver;
        if (_sessionRoots == null || resolver == null) return null;
        foreach (var key in keys)
        {
            if (key.Contains(':') || key.EndsWith('\\')) continue;
            if (_looseCache.TryGetValue(key, out var cached))
            {
                if (cached != null) return new Ba2LooseHit(cached, key, resolver);
                continue;
            }
            var hitPath = ProbeSingleLoose(resolver, _looseCacheSessionId, key);
            if (hitPath != null) return new Ba2LooseHit(hitPath, key, resolver);
        }
        return null;
    }

    private static string? ProbeSingleLoose(AssetResolver resolver, long sessionId, string key)
    {
        try
        {
            var hitPath = sessionId > 0 && LocateLooseCachedFunc != null ? LocateLooseCachedFunc(sessionId, [key]) : resolver.LocateLoose(key)?.HostPath;
            _looseCache.TryAdd(key, hitPath);
            return hitPath;
        }
        catch (Exception ex) { DebugLog.Exception("Texture.Loose", ex); return null; }
    }

    private static bool NoSession(string rel)
    {
        if (_sessionRoots != null) return false;
        if (Interlocked.Exchange(ref _noSessionWarned, 1) == 0)
            DebugLog.Warn("Texture", $"No Radicle game session is open; '{rel}' reads as not found. Mount the game data first (GameLoader.EnsureAssetRoots).");
        return true;
    }

    private static Ba2ArchiveAsset? LocateArchive(List<string> keys)
    {
        _archiveLife.EnterReadLock();
        try { return LocateArchiveLocked(keys); }
        finally { _archiveLife.ExitReadLock(); }
    }

    private static Ba2ArchiveAsset? LocateArchiveLocked(List<string> keys)
    {
        var resolver = _sessionResolver;
        var archives = _sessionArchives;
        if (resolver == null || archives == null) return null;
        foreach (var key in keys)
        {
            if (key.Contains(':')) continue;
            if (TryLocateArchiveKey(resolver, archives, key) is { } asset) return asset;
        }
        return null;
    }

    private static Ba2ArchiveAsset? TryLocateArchiveKey(AssetResolver resolver, string[] archives, string key)
    {
        try
        {
            if (resolver.Locate(key) is not { } location || location.Origin != Radicle.Interop.Native.AssetOrigin.Archive) return null;
            var entry = resolver.Archive(location.ArchiveIndex).Entry(location.EntryIndex);
            bool? partial = entry.Width > 0 && entry.Height > 0 ? HasPartialMipChain(entry.MipCount, entry.Width, entry.Height) : null;
            return new Ba2ArchiveAsset(archives[location.ArchiveIndex], location.ArchiveIndex, location.EntryIndex, key, (long)Math.Min(entry.UnpackedSize, (ulong)long.MaxValue), partial);
        }
        catch (Exception ex) { DebugLog.Exception("Texture.Archive", ex); return null; }
    }

    private static Ba2DataFile LooseDataFile(string path, string? key = null, AssetResolver? resolver = null)
    {
        var (size, ticks) = PluginStamp.Of(new FileInfo(path));
        Func<byte[]> read = key == null || resolver == null ? () => ReadConfiguredLooseFile(path) : () => ReadLoose(key, path, resolver);
        return new Ba2DataFile($"loose|{path}|{size}|{ticks}", read, size) { LastWriteTicks = ticks };
    }

    private static byte[] ReadConfiguredLooseFile(string path) =>
        ReadLooseFileAction != null
            ? ReadLooseFileAction(path)
            : throw new InvalidOperationException($"No Radicle loose file reader is configured for '{path}'.");

    private static byte[] ReadLoose(string key, string path, AssetResolver located)
    {
        _archiveLife.EnterReadLock();
        try
        {
            if (!ReferenceEquals(_looseResolver, located)) throw new FileNotFoundException($"{key} is no longer in the selected session", path);
            return located.Read(key) ?? throw new FileNotFoundException($"{key} is no longer in the selected session", path);
        }
        finally { _archiveLife.ExitReadLock(); }
    }

    private static Ba2DataFile ArchiveDataFile(Ba2ArchiveAsset asset)
    {
        var archive = new FileInfo(asset.ArchivePath);
        var (size, ticks) = PluginStamp.Of(archive);
        return new Ba2DataFile($"{archive.Name}|{size}|{ticks}|{asset.Key}", () => ReadArchive(asset), asset.Length);
    }

    private static byte[] ReadArchive(Ba2ArchiveAsset asset)
    {
        _archiveLife.EnterReadLock();
        try
        {
            if (_sessionResolver == null || _sessionArchives == null || (uint)asset.ArchiveIndex >= (uint)_sessionArchives.Length
                || !string.Equals(_sessionArchives[asset.ArchiveIndex], asset.ArchivePath, StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException($"{asset.Key} is no longer in {Path.GetFileName(asset.ArchivePath)}");
            return _sessionResolver.Archive(asset.ArchiveIndex).Extract(asset.EntryIndex);
        }
        finally { _archiveLife.ExitReadLock(); }
    }

    private static string? ExtractFromArchive(Ba2ArchiveAsset asset) => ExtractFromArchive(asset, out _);

    private static string? ExtractFromArchive(Ba2ArchiveAsset asset, out string? error)
    {
        error = null;
        try
        {
            var (key, outPath) = Ba2SessionLoader.ExtractedName(asset.ArchivePath, asset.Key, TexCacheDir);
            Directory.CreateDirectory(TexCacheDir);
            TextureSourceNames.Record(outPath, asset.Key);
            if (asset.Key.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && !WithinDdsCapFunc(asset.Length, outPath)) return null;
            return File.Exists(outPath) ? outPath : Ba2SessionLoader.ExtractLocked(TexCacheDir, outPath, LockFor(key), () => ReadArchive(asset));
        }
        catch (Exception ex)
        {
            DebugLog.Exception("Texture.Extract", ex);
            error = $"archive extraction failed for {asset.Key} ({Path.GetFileName(asset.ArchivePath)}): {ex.Message}";
            return null;
        }
    }

    private static Ba2AssetHit? NifLookup(string relPath, bool extract)
    {
        relPath = (relPath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(relPath)) return null;
        if (IsAbsoluteOnAnyHost(relPath) && HostPath.ResolveFile(relPath) is { } exact) return new Ba2AssetHit(exact, null, 0);
        var rel = StripDevAbsolutePrefix(Norm(relPath));
        return NoSession(rel) ? null : NifHit(LookupKeys(rel, "meshes"), extract);
    }

    private static Ba2AssetHit? NifHit(List<string> keys, bool extract)
    {
        if (!SessionLooseFirst && LocateArchive(keys) is { } archiveFirst) return ArchiveHit(archiveFirst, extract);
        if (LooseInSession(keys) is { } loose) return new Ba2AssetHit(loose.Path, null, 0, loose.Key, loose.Resolver);
        return LocateArchive(keys) is { } asset ? ArchiveHit(asset, extract) : null;
    }

    private static Ba2AssetHit? ArchiveHit(Ba2ArchiveAsset asset, bool extract)
    {
        if (!extract) return new Ba2AssetHit(asset.ArchivePath, asset, asset.Length);
        return ExtractFromArchive(asset) is { } extracted ? new Ba2AssetHit(extracted, asset, asset.Length) : null;
    }

    private static void EnsureProcessExitRegistered()
    {
        if (Interlocked.CompareExchange(ref _processExitRegistered, 1, 0) == 0) AppDomain.CurrentDomain.ProcessExit += ProcessExitHandler;
    }

    private static void UnregisterProcessExit()
    {
        if (Interlocked.Exchange(ref _processExitRegistered, 0) == 1) AppDomain.CurrentDomain.ProcessExit -= ProcessExitHandler;
    }

    private static long OpenLooseCacheSession(string[] roots) =>
        roots.Length == 0 || OpenLooseCacheSessionAction == null ? 0 : OpenLooseCacheSessionAction(roots);
}
