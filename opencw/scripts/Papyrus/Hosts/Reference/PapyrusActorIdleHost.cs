using System;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Actors;

namespace OpenCommonwealth;

internal static class PapyrusActorIdleHost
{
    internal static bool PlayActorIdle(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey)
    {
        bool Fail(string reason)
        {
            GD.PushWarning($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: {reason}; nothing played.");
            return false;
        }

        if (RadicleFormLookup.Idle(idleKey) is not { } idle) return Fail("Radicle decoded no IDLE record");
        PlayerController? player = null;
        Node3D? model;
        string skeletonEntry;
        if (isPlayerReference(actorKey))
        {
            player = PapyrusReferenceLookup.FindPlayer(hostNode.GetTree().Root) as PlayerController;
            model = player?.GetNodeOrNull<Node3D>("Body/Model");
            skeletonEntry = ActorRigAssembly.HumanSkeletonEntry;
        }
        else
        {
            if (ActorRegistry.Find(actorKey) is not { } actor || !actor.Node.IsInsideTree()) return Fail("the actor is not loaded");
            if (!NpcPuppetSpawner.IsAlive(actor.Node)) return Fail("the actor is not alive");
            model = actor.Node;
            skeletonEntry = model.GetMeta(NpcPuppetSpawner.SkeletonMeta, "").AsString();
        }
        if (model?.GetNodeOrNull<Skeleton3D>("Skeleton3D") is null || skeletonEntry.Length == 0) return Fail("the actor has no animated rig");
        if (model.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName) is { State: not FurnitureState.None })
            return Fail("the actor is on furniture");

        var entry = ActorIdleClip.Entry(idle.AnimationFile);
        if (entry is not null && IdleAnimationClip(entry, skeletonEntry) is { } clip)
        {
            ActorIdlePlayback.Play(model, entry, clip, () => PlayerCharGenActive(hostNode));
            GD.Print($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: playing {entry}.");
            return true;
        }
        if (idle.AnimationEvent is { Length: > 0 } animationEvent && player?.AnimationBridge is { IsUsingBehavior: true } bridge && bridge.SendEvent(animationEvent))
        {
            GD.Print($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: queued behaviour event {animationEvent} on the behaviour graph.");
            return true;
        }
        return Fail($"no playable clip (GNAM '{idle.AnimationFile}') and no behaviour graph took event '{idle.AnimationEvent}'");
    }

    internal static bool PlayActorIdleWithTarget(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, string targetKey)
    {
        if (!PapyrusReferenceLookup.IsReference3DLoaded(hostNode.GetTree(), isPlayerReference, targetKey))
        {
            GD.PushWarning($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: the target {targetKey} is not loaded; nothing played.");
            return false;
        }
        if (!PlayActorIdle(hostNode, isPlayerReference, actorKey, idleKey)) return false;
        GD.Print($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: played toward the loaded target {targetKey}; the pinned Radicle exposes no paired playback.");
        return true;
    }

    private static bool PlayerCharGenActive(Node hostNode) =>
        hostNode.IsInsideTree() && PapyrusReferenceLookup.FindPlayer(hostNode.GetTree().Root) is PlayerController { IsCharGenCameraActive: true };

    private static Animation? IdleAnimationClip(string entry, string skeletonEntry)
    {
        if (NpcIdle.LoadClip(entry) is null && ToolPaths.Fallout4Root() is { } install)
        {
            string dataDir = Path.Combine(install, "Data");
            GameLoader.EnsureAssetRoots(dataDir);
            NpcIdle.Ensure([(entry, false)], skeletonEntry, dataDir, Path.GetTempPath());
        }
        return NpcIdle.LoadClip(entry);
    }
}
