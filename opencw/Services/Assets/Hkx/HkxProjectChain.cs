using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;

namespace OpenCommonwealth.Services.Hkx;

public sealed record HkxResolvedProject(
    string RaceKey,
    string Root,
    string? SkeletonPath,
    string? BehaviorPath,
    IReadOnlyList<string> AnimationFolders,
    IReadOnlyList<NpcBehaviorSource> Sources);

/// <summary>
/// Thread-safe cached resolver mapping a race/skeleton HKX key through Radicle's
/// project/character HKX chain to its skeleton, behavior graph, and animation folders.
/// Registered ahead of the hardcoded <see cref="NpcClipRoles"/> fallback table.
/// </summary>
public static class HkxProjectChain
{
    private static readonly ConcurrentDictionary<(int Session, string Key), HkxResolvedProject?> Cache = new();
    private static int _sessionId = -1;

    [ModuleInitializer]
    internal static void RegisterResolver() =>
        NpcClipRoles.SetProjectBehaviorResolver(TryResolveBehaviors);

    public static void ClearCache()
    {
        Cache.Clear();
        Interlocked.Exchange(ref _sessionId, -1);
    }

    public static bool TryResolveBehaviors(string raceKey, out IReadOnlyList<NpcBehaviorSource> sources)
    {
        if (TryResolve(raceKey, out var resolved) && resolved is { Sources.Count: > 0 })
        {
            sources = resolved.Sources;
            return true;
        }
        sources = [];
        return false;
    }

    public static bool TryResolve(string? raceKey, out HkxResolvedProject? resolved)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(raceKey) || !GameLoader.HasLoadOrder)
            return false;

        string normalized = raceKey.Replace('\\', '/').Trim().ToLowerInvariant();
        if (!normalized.EndsWith(".hkx", StringComparison.Ordinal) || !ActorRigAssembly.IsSafeEntry(normalized))
            return false;

        int session = GameLoader.SessionId;
        if (Interlocked.Exchange(ref _sessionId, session) != session)
            Cache.Clear();

        var cacheKey = (session, normalized);
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            resolved = cached;
            return cached is not null;
        }

        var loaded = ResolveUncached(normalized);
        Cache[cacheKey] = loaded;
        resolved = loaded;
        return loaded is not null;
    }

    private static HkxResolvedProject? ResolveUncached(string normalizedKey)
    {
        try
        {
            var chain = Radicle.Interop.HkxProjectChain.Resolve(GameLoader.RadicleArchives, normalizedKey);
            var behavior = chain.LinkOf("behaviour");
            var rig = chain.LinkOf("skeleton");
            string? behaviorPath = behavior is { Exists: true, Blocked: false } ? behavior.Resolved : null;
            string? rigPath = rig is { Exists: true, Blocked: false } ? rig.Resolved : null;
            var sources = NpcClipRoles.ProjectBehaviors(normalizedKey, chain.Root, behaviorPath, rigPath);

            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var anim in chain.Animations)
            {
                if (!anim.Exists || anim.Blocked || string.IsNullOrWhiteSpace(anim.Resolved))
                    continue;
                string path = anim.Resolved.Replace('\\', '/');
                int slash = path.LastIndexOf('/');
                if (slash > 0)
                    folders.Add(path[..slash].ToLowerInvariant());
            }

            if (sources.Count == 0 && behaviorPath is null && rigPath is null && folders.Count == 0)
                return null;

            var folderList = new List<string>(folders);
            folderList.Sort(StringComparer.OrdinalIgnoreCase);
            return new HkxResolvedProject(normalizedKey, chain.Root, rigPath, behaviorPath, folderList, sources);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidDataException or InvalidOperationException or ArgumentException or IOException)
        {
            _ = ex;
            return null;
        }
    }
}
