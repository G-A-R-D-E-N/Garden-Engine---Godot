using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

public static class NpcIdle
{
    public const string HumanClipFolder = NpcIdleClipConverter.HumanClipFolder;
    public const string HumanIdleEntry = NpcIdleClipConverter.HumanIdleEntry;
    public const string RelaxedIdleEntry = NpcIdleClipConverter.RelaxedIdleEntry;
    public const string RelaxedIdleEntryFemale = NpcIdleClipConverter.RelaxedIdleEntryFemale;
    public const string ClipName = "idle";

    // Constraint: the mood is fixed to Neutral until package and mood selection exist; Radicle's idle for the human skeleton is the H2H combat-ready pose.
    public static string RelaxedIdle(bool female) => NpcIdleClipConverter.RelaxedIdle(female);

    public static string ClipPath(string idleEntry, Func<string, string>? resolve = null, string? skeletonEntry = null) =>
        NpcIdleClipConverter.ClipPath(idleEntry, resolve, skeletonEntry);

    // Constraint: the behavior files per skeleton are NpcClipRoles.BehaviorsFor; a skeleton with none keeps the idle Radicle named.
    public static NpcClipSet ResolveClips(NpcClipSet clips, string skeletonEntry, string dataDir, string temp, bool female = false,
        IReadOnlyList<Radicle.Interop.RaceSubgraphRow>? raceRows = null) =>
        NpcIdleClipConverter.ResolveClips(clips, skeletonEntry, female, raceRows);

    public static void Ensure(NpcClipSet clips, string skeletonEntry, string dataDir, string temp) =>
        Ensure(clips.Entries.Select(e => (e, clips.Loops(e))), skeletonEntry, dataDir, temp);

    internal static RetryLedger Retries => NpcIdleClipConverter.Retries;

    public static IReadOnlyList<string> NotConverted(NpcClipSet clips) =>
        NpcIdleClipConverter.NotConverted(clips);

    // Constraint: at most RetryLedger.MaxAttempts retries per clip entry per skeleton, spaced by its cooldown, claimed only once the install is known.
    public static int Retry(NpcClipSet clips, string? skeletonEntry) => Retry(clips, skeletonEntry, ToolPaths.Fallout4Root);

    public static int Retry(NpcClipSet clips, string? skeletonEntry, Func<string?> fallout4Root) =>
        NpcIdleClipConverter.Retry(clips, skeletonEntry, fallout4Root);

    internal static bool IsSafeSkeleton(string? skeletonEntry) =>
        NpcIdleClipConverter.IsSafeSkeleton(skeletonEntry);

    internal static bool PrepareClips(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, bool bySkeleton = false) =>
        NpcIdleClipConverter.PrepareClips(entries, skeletonEntry, bySkeleton);

    public static void Ensure(IEnumerable<(string Entry, bool Loop)> entries, string skeletonEntry, string dataDir, string temp) =>
        NpcIdleClipConverter.Ensure(entries, skeletonEntry);

    public static bool HasClip(string? entry) =>
        NpcIdleClipConverter.HasClip(entry);

    public static Animation? LoadClip(string? entry, string? skeletonEntry = null) =>
        NpcIdleClipConverter.LoadClip(entry, skeletonEntry);

    public static AnimationPlayer? Attach(Node3D puppet, string? idleEntry)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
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

        clip = NpcAnimationEvents.Wire(clip, Animation.LoopModeEnum.Linear);
        var library = new AnimationLibrary();
        library.AddAnimation(ClipName, clip);
        var player = new AnimationPlayer
        {
            Name = "IdlePlayer",
            Autoplay = ClipName,
            CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual,
        };
        player.AddAnimationLibrary("", library);
        puppet.AddChild(player);
        if (player.IsInsideTree()) player.Play(ClipName);
        NpcTickDispatcher.RegisterIdlePlayer(puppet, player);
        return player;
    }
}
