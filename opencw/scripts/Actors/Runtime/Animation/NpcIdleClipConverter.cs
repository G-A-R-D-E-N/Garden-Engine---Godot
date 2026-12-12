using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ba2;

namespace OpenCommonwealth;

internal static class NpcIdleClipConverter
{
    public const string HumanClipFolder = "meshes/actors/character/animations/h2h/";
    public const string HumanIdleEntry = "meshes/actors/character/animations/h2h/idle.hkx";
    public const string RelaxedIdleEntry = "meshes/actors/character/animations/mt/neutral/posea_idle1.hkx";
    public const string RelaxedIdleEntryFemale = "meshes/actors/character/animations/mt/neutral/female/posea_idle1.hkx";

    internal static readonly RetryLedger Retries = new();
    private static readonly Dictionary<string, bool> ClipExistsCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Animation?> LoadedClipCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Session, string Entry), IReadOnlyList<NpcBehaviorSource>> ProjectSourceCache = new();
    private static int _projectSession = -1;

    internal static void ClearClipCache()
    {
        ClipExistsCache.Clear();
        LoadedClipCache.Clear();
        ProjectSourceCache.Clear();
    }

    private static void InvalidateClipCache(string? entry)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key) return;
        ClipExistsCache.Remove(key);
        LoadedClipCache.Remove(key);
    }

    public static string RelaxedIdle(bool female) => female ? RelaxedIdleEntryFemale : RelaxedIdleEntry;

    public static string ClipPath(string idleEntry, Func<string, string>? resolve = null) =>
        (resolve ?? AssetCachePaths.Resolve)(idleEntry.Equals(HumanIdleEntry, StringComparison.OrdinalIgnoreCase)
            ? HumanClipFolder + "idle.res"
            : Path.ChangeExtension(idleEntry, ".res"));

    public static bool IsSafeSkeleton(string? skeletonEntry) =>
        !string.IsNullOrEmpty(skeletonEntry) && ActorRigAssembly.IsSafeEntry(skeletonEntry);

    public static IReadOnlyList<string> NotConverted(NpcClipSet clips) =>
        clips.Entries.Where(e => ActorRigAssembly.IsSafeEntry(e) && !HasClip(e)).ToList();

    public static NpcClipSet ResolveClips(NpcClipSet clips, string skeletonEntry, bool female = false)
    {
        var sources = NpcClipRoles.BehaviorsFor(skeletonEntry, ActorRigAssembly.HumanSkeletonEntry);
        if (sources.Count == 0) sources = ProjectSources(skeletonEntry);
        if (sources.Count == 0) sources = CreatureBehaviorDiscovery.SourcesFor(skeletonEntry, ArchivePaths(skeletonEntry));
        if (sources.Count == 0) return clips with { Source = "visual idle only; no behavior file is known for " + skeletonEntry };
        bool human = skeletonEntry.Equals(ActorRigAssembly.HumanSkeletonEntry, StringComparison.OrdinalIgnoreCase);
        string? idle = human && ArchiveHas(RelaxedIdle(female)) ? RelaxedIdle(female) : clips.Idle;
        bool neutral = idle != null && idle == RelaxedIdle(female);
        var roles = new List<PlainClipRole>();
        var notes = new List<string>();
        foreach (var source in sources)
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
                    string? entry = source.Mood ? NpcClipRoles.MoodEntry(role.Entry, female) : role.Entry;
                    if (source.Mood && female && (entry == null || !ArchiveHas(entry)))
                        entry = NpcClipRoles.MoodEntry(role.Entry, false);
                    if (entry == null || !ArchiveHas(entry))
                    {
                        notes.Add($"{file}:{role.Role} entry {entry ?? role.Entry} is not in the archives");
                        continue;
                    }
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
        var set = NpcClipSet.FromRoles(idle, roles);
        if (!human) set = set.PromoteRunToWalk();
        return set with { Source = $"idle={(neutral ? "neutral mood" : "visual")}; " + string.Join("; ", notes) };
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

    public static bool PrepareClips(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry)
    {
        if (ToolPaths.Fallout4Root() is not { } fo4) return false;
        ConvertWithTempDir(entries, skeletonEntry, fo4, "OCFurn_");
        return true;
    }

    public static void Ensure(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry)
    {
        var missing = entries.Where(e => ActorRigAssembly.IsSafeEntry(e.Entry) && !HasClip(e.Entry)).ToList();
        if (missing.Count == 0) return;
        byte[] skeletonBytes;
        string[] boneNames;
        try
        {
            skeletonBytes = Ba2ExtractorService.ReadEntry(skeletonEntry);
            boneNames = RadicleHkxPlain.Skeleton(skeletonBytes).BoneNames;
        }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] skeleton {skeletonEntry} did not convert clips: {ex.Message}"); return; }
        foreach (var (entry, loop) in missing)
        {
            string path = ClipPath(entry);
            try
            {
                var clipBytes = Ba2ExtractorService.ReadEntry(entry);
                Directory.CreateDirectory(ProjectSettings.GlobalizePath(path.GetBaseDir()));
                using var animation = PlainRigBuilder.Clip(RadicleHkxPlain.Clip(skeletonBytes, clipBytes, loop), boneNames);
                var err = ResourceSaver.Save(animation, path, ResourceSaver.SaverFlags.Compress);
                if (err != Error.Ok) throw new IOException($"save failed: {err}");
                InvalidateClipCache(entry);
                GD.Print($"[NpcSpawn] Converted clip {entry} to {path}.");
            }
            catch (Exception ex) { GD.PrintErr($"[NpcSpawn] clip {entry} did not convert: {ex.Message}"); }
        }
    }

    public static bool HasClip(string? entry)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key || !ActorRigAssembly.IsSafeEntry(key))
            return false;
        if (ClipExistsCache.TryGetValue(key, out bool cached))
            return cached;
        bool exists = ResourceLoader.Exists(ClipPath(key));
        if (NpcClipCachePolicy.ShouldClearOnOverflow(ClipExistsCache.Count))
            ClipExistsCache.Clear();
        ClipExistsCache[key] = exists;
        return exists;
    }

    public static Animation? LoadClip(string? entry)
    {
        if (NpcClipCachePolicy.NormalizeKey(entry) is not { } key || !ActorRigAssembly.IsSafeEntry(key))
            return null;
        if (LoadedClipCache.TryGetValue(key, out var cached) && (cached is null || GodotObject.IsInstanceValid(cached)))
            return cached;
        Animation? loaded = HasClip(key) ? GD.Load<Animation>(ClipPath(key)) : null;
        if (NpcClipCachePolicy.ShouldClearOnOverflow(LoadedClipCache.Count))
            LoadedClipCache.Clear();
        LoadedClipCache[key] = loaded;
        return loaded;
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

    private static IReadOnlyList<string> ArchivePaths(string skeletonEntry)
    {
        string? folder = CreatureBehaviorDiscovery.BehaviorsFolderOf(skeletonEntry);
        if (folder is null || !GameLoader.HasLoadOrder) return [];
        try { return GameLoader.RadicleArchives.List(folder + "/", ".hkx").Select(l => l.Path).ToList(); }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] behavior listing for {skeletonEntry} failed: {ex.Message}"); return []; }
    }

    private static bool ArchiveHas(string entry)
    {
        try { return GameLoader.RadicleArchives.List(entry[..entry.LastIndexOf('/')] + "/", ".hkx").Any(l => l.Path.Replace('\\', '/').Equals(entry, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] archive listing for {entry} failed: {ex.Message}"); return false; }
    }

    private static void ConvertWithTempDir(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, string installRoot, string prefix)
    {
        string temp = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try { Ensure(entries, skeletonEntry); }
        finally
        {
            try { Directory.Delete(temp, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"[NpcSpawn] failed to remove temp folder {temp}: {ex.Message}"); }
        }
    }
}
