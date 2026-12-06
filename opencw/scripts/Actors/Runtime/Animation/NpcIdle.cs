using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class NpcIdle
{
    public const string HumanClipFolder = "meshes/actors/character/animations/h2h/";
    public const string HumanIdleEntry = "meshes/actors/character/animations/h2h/idle.hkx";
    public const string RelaxedIdleEntry = "meshes/actors/character/animations/mt/neutral/posea_idle1.hkx";
    public const string RelaxedIdleEntryFemale = "meshes/actors/character/animations/mt/neutral/female/posea_idle1.hkx";
    public const string ClipName = "idle";

    // Constraint: the mood is fixed to Neutral until package and mood selection exist; Radicle's idle for the human skeleton is the H2H combat-ready pose.
    public static string RelaxedIdle(bool female) => female ? RelaxedIdleEntryFemale : RelaxedIdleEntry;

    public static string ClipPath(string idleEntry, Func<string, string>? resolve = null) =>
        (resolve ?? AssetCachePaths.Resolve)(idleEntry.Equals(HumanIdleEntry, StringComparison.OrdinalIgnoreCase)
            ? HumanClipFolder + "idle.res"
            : Path.ChangeExtension(idleEntry, ".res"));

    // Constraint: the behavior files per skeleton are NpcClipRoles.BehaviorsFor; a skeleton with none keeps the idle Radicle named.
    public static NpcClipSet ResolveClips(NpcClipSet clips, string skeletonEntry, string dataDir, string temp, bool female = false)
    {
        var sources = NpcClipRoles.BehaviorsFor(skeletonEntry, ActorRigAssembly.HumanSkeletonEntry);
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

    private static bool ArchiveHas(string entry)
    {
        try { return GameLoader.RadicleArchives.List(entry[..entry.LastIndexOf('/')] + "/", ".hkx").Any(l => l.Path.Replace('\\', '/').Equals(entry, StringComparison.OrdinalIgnoreCase)); }
        catch (Exception ex) { GD.PrintErr($"[NpcSpawn] archive listing for {entry} failed: {ex.Message}"); return false; }
    }

    public static void Ensure(NpcClipSet clips, string skeletonEntry, string dataDir, string temp) =>
        Ensure(clips.Entries.Select(e => (e, clips.Loops(e))), skeletonEntry, dataDir, temp);

    internal static readonly RetryLedger Retries = new();

    public static IReadOnlyList<string> NotConverted(NpcClipSet clips) =>
        clips.Entries.Where(e => ActorRigAssembly.IsSafeEntry(e) && !ResourceLoader.Exists(ClipPath(e))).ToList();

    // Constraint: at most RetryLedger.MaxAttempts retries per clip entry per skeleton, spaced by its cooldown, claimed only once the install is known.
    public static int Retry(NpcClipSet clips, string? skeletonEntry) => Retry(clips, skeletonEntry, ToolPaths.Fallout4Root);

    public static int Retry(NpcClipSet clips, string? skeletonEntry, Func<string?> fallout4Root)
    {
        if (string.IsNullOrEmpty(skeletonEntry) || !ActorRigAssembly.IsSafeEntry(skeletonEntry)) return 0;
        if (Retries.TryClaim(skeletonEntry, NotConverted(clips), fallout4Root) is not { } retry) return 0;
        var missing = retry.Entries.Select(e => (e, clips.Loops(e))).ToList();
        string temp = Path.Combine(Path.GetTempPath(), "OCNpcRetry_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try { Ensure(missing, skeletonEntry, Path.Combine(retry.InstallRoot, "Data"), temp); }
        finally { try { Directory.Delete(temp, true); } catch { } }
        int fixedCount = missing.Count(m => ResourceLoader.Exists(ClipPath(m.e)));
        GD.Print($"[NpcSpawn] retried {missing.Count} clip conversion(s) for {skeletonEntry}: {fixedCount} converted.");
        return fixedCount;
    }

    public static void Ensure(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, string dataDir, string temp)
    {
        var missing = entries.Where(e => ActorRigAssembly.IsSafeEntry(e.Entry) && !ResourceLoader.Exists(ClipPath(e.Entry))).ToList();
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
                var animation = PlainRigBuilder.Clip(RadicleHkxPlain.Clip(skeletonBytes, clipBytes, loop), boneNames);
                var err = ResourceSaver.Save(animation, path, ResourceSaver.SaverFlags.Compress);
                if (err != Error.Ok) throw new IOException($"save failed: {err}");
                GD.Print($"[NpcSpawn] Converted clip {entry} to {path}.");
            }
            catch (Exception ex) { GD.PrintErr($"[NpcSpawn] clip {entry} did not convert: {ex.Message}"); }
        }
    }

    public static Animation? LoadClip(string? entry) =>
        !string.IsNullOrEmpty(entry) && ActorRigAssembly.IsSafeEntry(entry) && ClipPath(entry) is var path && ResourceLoader.Exists(path)
            ? GD.Load<Animation>(path) : null;

    public static AnimationPlayer? Attach(Node3D puppet, string? idleEntry)
    {
        if (string.IsNullOrEmpty(idleEntry))
        {
            GD.Print($"[NpcSpawn] {puppet.Name}: stub, no idle clip from Radicle; standing in the bind pose.");
            return null;
        }
        if (LoadClip(idleEntry) is not { } clip)
        {
            GD.Print($"[NpcSpawn] {puppet.Name}: stub, idle clip {idleEntry} is not converted; standing in the bind pose.");
            return null;
        }

        clip = NpcAnimationEvents.Wire(clip);
        clip.LoopMode = Animation.LoopModeEnum.Linear;
        var library = new AnimationLibrary();
        library.AddAnimation(ClipName, clip);
        var player = new AnimationPlayer { Name = "IdlePlayer", Autoplay = ClipName };
        player.AddAnimationLibrary("", library);
        puppet.AddChild(player);
        if (player.IsInsideTree()) player.Play(ClipName);
        return player;
    }
}
