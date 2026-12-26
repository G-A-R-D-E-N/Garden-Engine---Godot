using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Hkx;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;

namespace OpenCommonwealth;

internal static class NpcIdleClipConverter
{
    public const string HumanClipFolder = "meshes/actors/character/animations/h2h/";
    public const string HumanIdleEntry = "meshes/actors/character/animations/h2h/idle.hkx";
    public const string RelaxedIdleEntry = "meshes/actors/character/animations/mt/neutral/posea_idle1.hkx";
    public const string RelaxedIdleEntryFemale = "meshes/actors/character/animations/mt/neutral/female/posea_idle1.hkx";

    private readonly record struct DecodedClipItem(string Entry, string ResPath, string GlobalDir, PlainClip Data, string[] BoneNames);
    private readonly record struct PendingClipWork(string Entry, string ResPath, string GlobalDir, bool Loop);

    internal static readonly RetryLedger Retries = new();
    private static readonly object ClipCacheGate = new();
    private static readonly Dictionary<string, bool> ClipExistsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Animation?> LoadedClipCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ThreadedClipPreloads = new(StringComparer.OrdinalIgnoreCase);
    private static int _clipCacheGeneration;
    private static int _warmedHumanSession = -1;
    private static readonly ConcurrentDictionary<string, (byte[] Bytes, string[] Bones)> SkeletonCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<(int Session, string Entry), IReadOnlyList<NpcBehaviorSource>> ProjectSourceCache = new();
    private static readonly object InflightClipLock = new();
    private static readonly Dictionary<string, List<Action>> InflightClipWaiters = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<(string Skeleton, List<DecodedClipItem> Clips)> DecodedBatches = new();
    private static int _flushScheduled;
    private static int _projectSession = -1;

    internal static void ClearClipCache()
    {
        lock (ClipCacheGate)
        {
            _clipCacheGeneration++;
            ClipExistsCache.Clear();
            LoadedClipCache.Clear();
            ThreadedClipPreloads.Clear();
        }
        Interlocked.Exchange(ref _warmedHumanSession, -1);
        SkeletonCache.Clear();
        ProjectSourceCache.Clear();
        lock (InflightClipLock) InflightClipWaiters.Clear();
    }

    private static string CacheKey(string key, string? skeletonEntry) =>
        NpcClipCachePolicy.SkeletonTag(key, skeletonEntry) is { } tag ? $"{key}|{tag}" : key;

    private static void InvalidateClipCache(string? entry, string? skeletonEntry)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key) return;
        string resPath = ClipPath(key, null, skeletonEntry);
        key = CacheKey(key, skeletonEntry);
        lock (ClipCacheGate)
        {
            _clipCacheGeneration++;
            ClipExistsCache.Remove(key);
            LoadedClipCache.Remove(key);
            ThreadedClipPreloads.Remove(resPath);
        }
    }

    public static string RelaxedIdle(bool female) => female ? RelaxedIdleEntryFemale : RelaxedIdleEntry;

    public static string ClipPath(string idleEntry, Func<string, string>? resolve = null, string? skeletonEntry = null)
    {
        var path = idleEntry.Equals(HumanIdleEntry, StringComparison.OrdinalIgnoreCase)
            ? HumanClipFolder + "idle.res"
            : Path.ChangeExtension(idleEntry, ".res");
        if (NpcClipCachePolicy.SkeletonTag(idleEntry, skeletonEntry) is { } tag)
            path = Path.ChangeExtension(path, $".{tag}.res");
        return (resolve ?? AssetCachePaths.Resolve)(path);
    }

    public static bool IsSafeSkeleton(string? skeletonEntry) =>
        !string.IsNullOrEmpty(skeletonEntry) && ActorRigAssembly.IsSafeEntry(skeletonEntry);

    public static IReadOnlyList<string> NotConverted(NpcClipSet clips) =>
        clips.Entries.Where(e => ActorRigAssembly.IsSafeEntry(e) && !HasClip(e)).ToList();

    public static NpcClipSet ResolveClips(NpcClipSet clips, string skeletonEntry, bool female = false, IReadOnlyList<RaceSubgraphRow>? raceRows = null)
    {
        var sources = BehaviorSources(skeletonEntry);
        bool human = skeletonEntry.Equals(ActorRigAssembly.HumanSkeletonEntry, StringComparison.OrdinalIgnoreCase);
        var rows = human ? [] : raceRows ?? [];
        if (sources.Count == 0 && rows.Count == 0) return clips with { Source = "visual idle only; no behavior file is known for " + skeletonEntry };
        string? idle = human && ArchiveHas(RelaxedIdle(female)) ? RelaxedIdle(female) : clips.Idle;
        bool neutral = idle != null && idle == RelaxedIdle(female);
        var roles = new List<PlainClipRole>();
        var notes = new List<string>();
        foreach (var source in sources) AddSourceRoles(roles, source, skeletonEntry, female, notes);
        AddRaceRoles(roles, rows, skeletonEntry, notes);
        var set = NpcClipSet.FromRoles(idle, roles);
        if (!human) set = set.PromoteRunToWalk();
        return set with { Source = $"idle={(neutral ? "neutral mood" : "visual")}; " + string.Join("; ", notes) };
    }

    private static IReadOnlyList<NpcBehaviorSource> BehaviorSources(string skeletonEntry)
    {
        var sources = NpcClipRoles.BehaviorsFor(skeletonEntry, ActorRigAssembly.HumanSkeletonEntry);
        if (sources.Count == 0) sources = ProjectSources(skeletonEntry);
        if (sources.Count == 0) sources = CreatureBehaviorDiscovery.SourcesFor(skeletonEntry, ArchivePaths(skeletonEntry));
        return sources;
    }

    private static void AddSourceRoles(List<PlainClipRole> roles, NpcBehaviorSource source, string skeletonEntry, bool female, List<string> notes)
    {
        string file = Path.GetFileName(source.Entry);
        try
        {
            var behavior = Ba2ExtractorService.ReadEntry(source.Entry);
            var found = RadicleHkxPlain.Roles(behavior, source.AnimationRoot, source.Directory).ToList();
            if (source.Supplement)
                found.AddRange(NpcClipRoles.SupplementRoles(RadicleHkxPlain.BehaviorAnimations(behavior), source.AnimationRoot)
                    .Where(s => found.All(f => f.Role != s.Role)).Select(s => new PlainClipRole(s.Role, s.Entry, false, 1f)).ToList());
            var taken = new List<string>();
            foreach (var role in found.Where(r => source.Roles.Contains(r.Role)))
            {
                if (ResolveRoleEntry(role, source, file, female, notes) is not { } entry) continue;
                roles.Add(role with { Entry = entry });
                taken.Add(role.Role);
            }
            notes.Add($"{file}[{string.Join(',', taken)}]{(source.Mood ? (female ? " neutral mood female" : " neutral mood") : "")}");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] clip roles from {source.Entry} for {skeletonEntry} did not resolve: {ex.Message}");
            notes.Add($"{file} failed: {ex.Message.ReplaceLineEndings(" ")}");
        }
    }

    private static string? ResolveRoleEntry(PlainClipRole role, NpcBehaviorSource source, string file, bool female, List<string> notes)
    {
        string? entry = source.Mood ? NpcClipRoles.MoodEntry(role.Entry, female) : role.Entry;
        if (source.Mood && female && (entry == null || !ArchiveHas(entry)))
            entry = NpcClipRoles.MoodEntry(role.Entry, false);
        if (entry != null && ArchiveHas(entry)) return entry;
        notes.Add($"{file}:{role.Role} entry {entry ?? role.Entry} is not in the archives");
        return null;
    }

    private static void AddRaceRoles(List<PlainClipRole> roles, IReadOnlyList<RaceSubgraphRow> rows, string skeletonEntry, List<string> notes)
    {
        if (rows.Count == 0) return;
        try
        {
            var found = CreatureClipRoles.Resolve(rows,
                entry => ArchiveHas(entry) ? RadicleHkxPlain.BehaviorAnimations(Ba2ExtractorService.ReadEntry(entry)) : [],
                ArchiveHas);
            var added = found.Where(f => roles.All(r => r.Role != f.Role)).ToList();
            roles.AddRange(added.Select(f => new PlainClipRole(f.Role, f.Entry, false, 1f)));
            notes.Add($"race[{string.Join(',', added.Select(f => f.Role))}]");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] race clip roles for {skeletonEntry} did not resolve: {ex.Message}");
            notes.Add($"race failed: {ex.Message.ReplaceLineEndings(" ")}");
        }
    }

    public static int Retry(NpcClipSet clips, string? skeletonEntry, Func<string?> fallout4Root)
    {
        if (string.IsNullOrEmpty(skeletonEntry) || !ActorRigAssembly.IsSafeEntry(skeletonEntry)) return 0;
        if (Retries.TryClaim(skeletonEntry, NotConverted(clips), fallout4Root) is not { } retry) return 0;
        var missing = retry.Entries.Select(e => (e, clips.Loops(e))).ToList();
        ConvertWithTempDir(missing, skeletonEntry, retry.InstallRoot, "OCNpcRetry_");
        int fixedCount = missing.Count(m => ResourceLoader.Exists(ClipPath(m.e)));
        GD.Print($"[NpcSpawn] retried {missing.Count} clip conversion(s) for {skeletonEntry}: {fixedCount} converted.");
        return fixedCount;
    }

    public static bool PrepareClips(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, bool bySkeleton = false)
    {
        if (ToolPaths.Fallout4Root() is not { } fo4) return false;
        ConvertWithTempDir(entries, skeletonEntry, fo4, "OCFurn_", bySkeleton);
        return true;
    }

    internal static bool QueueAsyncRetry(NpcClipSet clips, string? skeletonEntry, Action? onCompleted = null)
    {
        if (string.IsNullOrEmpty(skeletonEntry) || !ActorRigAssembly.IsSafeEntry(skeletonEntry)) return false;
        var missing = NotConverted(clips);
        if (missing.Count == 0) return false;
        List<PendingClipWork>? work = null;
        lock (InflightClipLock)
        {
            if (InflightClipWaiters.TryGetValue(skeletonEntry, out var existing))
            {
                existing.Add(() => { if (!QueueAsyncRetry(clips, skeletonEntry, onCompleted)) onCompleted?.Invoke(); });
                return true;
            }
            if (Retries.TryClaim(skeletonEntry, missing, ToolPaths.Fallout4Root) is not { } retry) return false;
            var waiters = new List<Action>();
            if (onCompleted != null) waiters.Add(onCompleted);
            InflightClipWaiters[skeletonEntry] = waiters;
            work = BuildClipWork(retry.Entries, clips);
        }
        _ = Task.Run(() => DecodeClipsOffThread(work, skeletonEntry));
        return true;
    }

    private static List<PendingClipWork> BuildClipWork(IReadOnlyList<string> entries, NpcClipSet clips)
    {
        var work = new List<PendingClipWork>(entries.Count);
        foreach (var entry in entries)
        {
            string resPath = ClipPath(entry);
            work.Add(new PendingClipWork(entry, resPath, ProjectSettings.GlobalizePath(resPath.GetBaseDir()), clips.Loops(entry)));
        }
        return work;
    }

    private static (byte[] Bytes, string[] Bones)? GetOrLoadSkeleton(string skeletonEntry)
    {
        if (SkeletonCache.TryGetValue(skeletonEntry, out var cached)) return cached;
        try
        {
            byte[] bytes = Ba2ExtractorService.ReadEntry(skeletonEntry);
            string[] bones = RadicleHkxPlain.Skeleton(bytes).BoneNames;
            var result = (bytes, bones);
            SkeletonCache.TryAdd(skeletonEntry, result);
            return result;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] skeleton {skeletonEntry} did not convert clips: {ex.Message}");
            return null;
        }
    }

    private static void DecodeClipsOffThread(List<PendingClipWork> work, string skeletonEntry)
    {
        var decoded = new List<DecodedClipItem>(work.Count);
        try
        {
            if (GetOrLoadSkeleton(skeletonEntry) is { } skeleton)
                DecodeWorkItems(work, skeleton.Bytes, skeleton.Bones, decoded);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[NpcSpawn] async clip decode failed for {skeletonEntry}: {ex.Message}");
        }
        finally
        {
            if (decoded.Count == 0)
                GD.PushWarning($"[NpcSpawn] async clip decode for {skeletonEntry} produced 0 of {work.Count} clip(s); puppets remain on fallback animation.");
            DecodedBatches.Enqueue((skeletonEntry, decoded));
            if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) == 0)
                Callable.From(FlushDecodedClips).CallDeferred();
        }
    }

    private static void DecodeWorkItems(List<PendingClipWork> work, byte[] skeletonBytes, string[] boneNames, List<DecodedClipItem> decoded)
    {
        foreach (var item in work)
        {
            try
            {
                var clipBytes = Ba2ExtractorService.ReadEntry(item.Entry);
                var plain = RadicleHkxPlain.Clip(skeletonBytes, clipBytes, item.Loop);
                decoded.Add(new DecodedClipItem(item.Entry, item.ResPath, item.GlobalDir, plain, boneNames));
            }
            catch (Exception ex) { GD.PrintErr($"[NpcSpawn] clip {item.Entry} did not convert: {ex.Message}"); }
        }
    }

    private static void FlushDecodedClips()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        while (DecodedBatches.TryDequeue(out var batch))
        {
            SaveDecodedBatch(batch.Clips);
            List<Action>? waiters;
            lock (InflightClipLock)
                InflightClipWaiters.Remove(batch.Skeleton, out waiters);
            if (waiters != null)
                foreach (var callback in waiters) callback();
        }
    }

    private static int SaveDecodedBatch(List<DecodedClipItem> clips)
    {
        int saved = 0;
        foreach (var item in clips)
        {
            try
            {
                Directory.CreateDirectory(item.GlobalDir);
                using var animation = PlainRigBuilder.Clip(item.Data, item.BoneNames);
                var err = ResourceSaver.Save(animation, item.ResPath, ResourceSaver.SaverFlags.Compress);
                if (err != Error.Ok) throw new IOException($"save failed: {err}");
                InvalidateClipCache(item.Entry, null);
                saved++;
                GD.Print($"[NpcSpawn] Converted clip {item.Entry} to {item.ResPath}.");
            }
            catch (Exception ex) { GD.PrintErr($"[NpcSpawn] clip {item.Entry} did not convert: {ex.Message}"); }
        }
        return saved;
    }

    public static void Ensure(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, bool bySkeleton = false)
    {
        var keyedBy = bySkeleton ? skeletonEntry : null;
        var missing = entries.Where(e => ActorRigAssembly.IsSafeEntry(e.Entry) && !HasClip(e.Entry, keyedBy)).ToList();
        if (missing.Count == 0) return;
        if (GetOrLoadSkeleton(skeletonEntry) is not { } skeleton) return;
        foreach (var (entry, loop) in missing)
        {
            string path = ClipPath(entry, null, keyedBy);
            string tmpGlobal = "";
            try
            {
                var clipBytes = Ba2ExtractorService.ReadEntry(entry);
                string globalDest = ProjectSettings.GlobalizePath(path);
                string dir = Path.GetDirectoryName(globalDest) ?? "";
                if (dir.Length > 0) Directory.CreateDirectory(dir);
                string tmpName = $"{Path.GetFileNameWithoutExtension(path)}.{Guid.NewGuid():N}.tmp.res";
                string tmpRes = path.GetBaseDir().PathJoin(tmpName);
                tmpGlobal = ProjectSettings.GlobalizePath(tmpRes);
                using var animation = PlainRigBuilder.Clip(RadicleHkxPlain.Clip(skeleton.Bytes, clipBytes, loop), skeleton.Bones);
                var err = ResourceSaver.Save(animation, tmpRes, ResourceSaver.SaverFlags.Compress);
                if (err != Error.Ok) throw new IOException($"save failed: {err}");
                File.Move(tmpGlobal, globalDest, overwrite: true);
                tmpGlobal = "";
                InvalidateClipCache(entry, keyedBy);
                GD.Print($"[NpcSpawn] Converted clip {entry} to {path}.");
            }
            catch (Exception ex) { GD.PrintErr($"[NpcSpawn] clip {entry} did not convert: {ex.Message}"); }
            finally
            {
                if (tmpGlobal.Length > 0 && File.Exists(tmpGlobal))
                {
                    try { File.Delete(tmpGlobal); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        GD.Print($"[NpcSpawn] temp clip cleanup skipped ({tmpGlobal}): {ex.Message}");
                    }
                }
            }
        }
    }

    public static bool HasClip(string? entry, string? skeletonEntry = null)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key || !ActorRigAssembly.IsSafeEntry(key))
            return false;
        var cacheKey = CacheKey(key, skeletonEntry);
        while (true)
        {
            int generation;
            lock (ClipCacheGate)
            {
                if (ClipExistsCache.TryGetValue(cacheKey, out bool cached))
                    return cached;
                generation = _clipCacheGeneration;
            }
            bool exists = ResourceLoader.Exists(ClipPath(key, null, skeletonEntry));
            lock (ClipCacheGate)
            {
                if (generation != _clipCacheGeneration) continue;
                if (NpcClipCachePolicy.ShouldClearOnOverflow(ClipExistsCache.Count))
                    ClipExistsCache.Clear();
                ClipExistsCache[cacheKey] = exists;
            }
            return exists;
        }
    }

    public static Animation? LoadClip(string? entry, string? skeletonEntry = null)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key || !ActorRigAssembly.IsSafeEntry(key))
            return null;
        var cacheKey = CacheKey(key, skeletonEntry);
        while (true)
        {
            int generation;
            lock (ClipCacheGate)
            {
                if (LoadedClipCache.TryGetValue(cacheKey, out var cached) && (cached is null || GodotObject.IsInstanceValid(cached)))
                    return cached;
                generation = _clipCacheGeneration;
            }
            string resPath = ClipPath(key, null, skeletonEntry);
            bool wasThreaded;
            lock (ClipCacheGate)
                wasThreaded = ThreadedClipPreloads.Remove(resPath);
            Animation? loaded = LoadClipResource(key, skeletonEntry, resPath, wasThreaded);
            lock (ClipCacheGate)
            {
                if (generation != _clipCacheGeneration) continue;
                if (NpcClipCachePolicy.ShouldClearOnOverflow(LoadedClipCache.Count))
                    LoadedClipCache.Clear();
                LoadedClipCache[cacheKey] = loaded;
            }
            return loaded;
        }
    }

    private static Animation? LoadClipResource(string key, string? skeletonEntry, string resPath, bool wasThreaded)
    {
        if (wasThreaded)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(resPath);
            if (status is ResourceLoader.ThreadLoadStatus.Loaded or ResourceLoader.ThreadLoadStatus.InProgress
                && ResourceLoader.LoadThreadedGet(resPath) is Animation preloaded)
                return preloaded;
        }
        return HasClip(key, skeletonEntry) ? GD.Load<Animation>(resPath) : null;
    }

    private static readonly string[] HumanMoodFolders =
    [
        "irritated", "confident", "nervous", "cautious", "fear", "sad", "happy"
    ];

    private static readonly List<string> PendingClipScratch = new();

    internal static bool HasPendingClipPreloads()
    {
        lock (ClipCacheGate)
        {
            if (ThreadedClipPreloads.Count == 0) return false;
            PendingClipScratch.Clear();
            foreach (string path in ThreadedClipPreloads)
                PendingClipScratch.Add(path);
        }
        bool anyInProgress = false;
        for (int i = 0; i < PendingClipScratch.Count; i++)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(PendingClipScratch[i]);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                anyInProgress = true;
                break;
            }
            if (status != ResourceLoader.ThreadLoadStatus.Loaded)
            {
                lock (ClipCacheGate) ThreadedClipPreloads.Remove(PendingClipScratch[i]);
            }
        }
        PendingClipScratch.Clear();
        return anyInProgress;
    }

    internal static void PreloadClips(NpcClipSet clips, string? skeletonEntry = null)
    {
        if (!GameLoader.HasLoadOrder) return;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in clips.Entries)
        {
            if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key || !ActorRigAssembly.IsSafeEntry(key)) continue;
            AddPreloadIfUncached(paths, key, skeletonEntry);
            if (skeletonEntry is null && key.Contains("/mt/neutral/", StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < HumanMoodFolders.Length; i++)
                    AddPreloadIfUncached(paths, key.Replace("/mt/neutral/", $"/mt/{HumanMoodFolders[i]}/", StringComparison.OrdinalIgnoreCase), null);
            }
        }
        if (paths.Count > 0)
            RequestThreadedClipPreloads(GameLoader.SessionId, paths.ToArray());
    }

    private static void AddPreloadIfUncached(HashSet<string> paths, string key, string? skeletonEntry)
    {
        string cacheKey = CacheKey(key, skeletonEntry);
        lock (ClipCacheGate)
        {
            if (LoadedClipCache.ContainsKey(cacheKey)) return;
        }
        paths.Add(ClipPath(key, null, skeletonEntry));
    }

    internal static void PreloadHumanClipsAsync()
    {
        if (!GameLoader.HasLoadOrder) return;
        int session = GameLoader.SessionId;
        if (Interlocked.Exchange(ref _warmedHumanSession, session) == session) return;
        _ = Task.Run(() => CollectAndRequestHumanClips(session));
    }

    private static void CollectAndRequestHumanClips(int session)
    {
        try
        {
            if (!GameLoader.HasLoadOrder || GameLoader.SessionId != session) return;
            var seed = NpcClipSet.Parse(HumanIdleEntry, "");
            var male = ResolveClips(seed, ActorRigAssembly.HumanSkeletonEntry, female: false);
            var female = ResolveClips(seed, ActorRigAssembly.HumanSkeletonEntry, female: true);
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddHumanPreloadEntries(paths, male);
            AddHumanPreloadEntries(paths, female);
            if (paths.Count == 0)
            {
                Interlocked.CompareExchange(ref _warmedHumanSession, -1, session);
                return;
            }
            var pathList = paths.ToArray();
            Callable.From(() => RequestThreadedClipPreloads(session, pathList, resetHumanWarm: true)).CallDeferred();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Interlocked.CompareExchange(ref _warmedHumanSession, -1, session);
            GD.PrintErr($"[NpcSpawn] human clip preload discovery skipped: {ex.Message}");
        }
    }

    private static void AddHumanPreloadEntries(HashSet<string> paths, NpcClipSet clips)
    {
        foreach (string entry in clips.Entries)
        {
            if (!ActorRigAssembly.IsSafeEntry(entry)) continue;
            paths.Add(ClipPath(entry));
            if (!entry.Contains("/mt/neutral/", StringComparison.OrdinalIgnoreCase)) continue;
            for (int i = 0; i < HumanMoodFolders.Length; i++)
            {
                string moodEntry = entry.Replace("/mt/neutral/", $"/mt/{HumanMoodFolders[i]}/", StringComparison.OrdinalIgnoreCase);
                paths.Add(ClipPath(moodEntry));
            }
        }
    }

    private static void RequestThreadedClipPreloads(int session, string[] resPaths, bool resetHumanWarm = false)
    {
        if (!GameLoader.HasLoadOrder || GameLoader.SessionId != session) return;
        int requested = 0;
        for (int i = 0; i < resPaths.Length; i++)
        {
            string resPath = resPaths[i];
            if (!ResourceLoader.Exists(resPath)) continue;
            lock (ClipCacheGate)
            {
                if (!ThreadedClipPreloads.Add(resPath)) continue;
            }
            if (ResourceLoader.LoadThreadedRequest(resPath, nameof(Animation)) == Error.Ok)
                requested++;
            else
                lock (ClipCacheGate) ThreadedClipPreloads.Remove(resPath);
        }
        if (resetHumanWarm && requested == 0)
            Interlocked.CompareExchange(ref _warmedHumanSession, -1, session);
    }

    // Constraint: only a skeleton NpcClipRoles has no table row for comes here; the project's own character file names the behavior, so no path is guessed.
    private static IReadOnlyList<NpcBehaviorSource> ProjectSources(string skeletonEntry)
    {
        if (!GameLoader.HasLoadOrder || !ActorRigAssembly.IsSafeEntry(skeletonEntry)) return [];
        int session = GameLoader.SessionId;
        if (System.Threading.Interlocked.Exchange(ref _projectSession, session) != session) ProjectSourceCache.Clear();
        if (ProjectSourceCache.TryGetValue((session, skeletonEntry), out var hit)) return hit;
        if (ResolveProject(skeletonEntry) is not { } found) return [];
        return ProjectSourceCache.GetOrAdd((session, skeletonEntry), found);
    }

    private static IReadOnlyList<NpcBehaviorSource>? ResolveProject(string skeletonEntry)
    {
        try
        {
            var chain = Radicle.Interop.HkxProjectChain.Resolve(GameLoader.RadicleArchives, skeletonEntry.Replace('\\', '/'));
            var behavior = chain.LinkOf("behaviour");
            var rig = chain.LinkOf("skeleton");
            string? behaviorPath = behavior is { Exists: true, Blocked: false } ? behavior.Resolved : null;
            string? rigPath = rig is { Exists: true, Blocked: false } ? rig.Resolved : null;
            var sources = NpcClipRoles.ProjectBehaviors(skeletonEntry, chain.Root, behaviorPath, rigPath);
            if (sources.Count == 0)
                GD.PushWarning($"[NpcSpawn] project chain for {skeletonEntry} not used: root {chain.Root}, behavior {behaviorPath ?? "missing"}, skeleton {rigPath ?? "missing"}");
            return sources;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[NpcSpawn] project chain for {skeletonEntry} did not resolve: {ex.Message}");
            return null;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int SessionId, string Folder), string[]> ArchivePathsCache = new();

    private static IReadOnlyList<string> ArchivePaths(string skeletonEntry)
    {
        string? folder = CreatureBehaviorDiscovery.BehaviorsFolderOf(skeletonEntry);
        if (folder is null || !GameLoader.HasLoadOrder) return [];
        int session = GameLoader.SessionId;
        if (ArchivePathsCache.TryGetValue((session, folder), out var cached)) return cached;
        try
        {
            var listed = HkxArchiveIndex.ListUnder(folder);
            var result = listed is string[] arr ? arr : listed.ToArray();
            ArchivePathsCache[(session, folder)] = result;
            return result;
        }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] behavior listing for {skeletonEntry} failed: {ex.Message}"); return []; }
    }

    private static bool ArchiveHas(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry) || !GameLoader.HasLoadOrder) return false;
        try { return GameLoader.RadicleArchives.Locate(entry) is not null; }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] archive lookup for {entry} failed: {ex.Message}"); return false; }
    }

    private static void ConvertWithTempDir(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, string installRoot, string prefix, bool bySkeleton = false)
    {
        string temp = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try { Ensure(entries, skeletonEntry, bySkeleton); }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"[NpcSpawn] failed to remove temp folder {temp}: {ex.Message}"); }
        }
    }
}
