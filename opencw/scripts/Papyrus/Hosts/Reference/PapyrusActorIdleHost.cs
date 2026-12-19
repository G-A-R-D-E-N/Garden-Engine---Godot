using System;
using System.IO;
using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Actors;

namespace OpenCommonwealth;

internal static class PapyrusActorIdleHost
{
    internal static bool PlayActorIdle(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, bool clipOnly = false)
    {
        if (InKillMove(isPlayerReference, actorKey)) return IdleFail(actorKey, idleKey, "a kill move holds the actor");
        if (RadicleFormLookup.Idle(idleKey) is not { } idle) return IdleFail(actorKey, idleKey, "Radicle decoded no IDLE record");
        if (!TryResolveIdleModel(hostNode, isPlayerReference, actorKey, idleKey, out var player, out var model, out var skeletonEntry)) return false;
        var entry = ActorIdleClip.Entry(idle.AnimationFile);
        if (entry is not null && IdleAnimationClip(entry, skeletonEntry) is { } clip)
        {
            ActorIdlePlayback.Play(model, entry, clip, () => PlayerCharGenActive(hostNode));
            if (idle.AnimationEvent is { Length: > 0 } clipEvent)
            {
                if (player?.AnimationBridge is { IsUsingBehavior: true } clipBridge) clipBridge.SendEvent(clipEvent);
                ScriptRuntimeAccess.Of(hostNode)?.AnimationEvents.Dispatch(actorKey, clipEvent);
            }
            GD.Print($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: playing {entry}.");
            return true;
        }
        if (clipOnly) return IdleFail(actorKey, idleKey, $"no playable clip (GNAM '{idle.AnimationFile}')");
        if (idle.AnimationEvent is not { Length: > 0 } animationEvent)
            return IdleFail(actorKey, idleKey, $"no playable clip (GNAM '{idle.AnimationFile}') and no behaviour graph took event '{idle.AnimationEvent}'");
        bool sentToGraph = player?.AnimationBridge is { IsUsingBehavior: true } bridge && bridge.SendEvent(animationEvent);
        NpcAnimationEvents.Ensure(model).EmitSignal(NpcAnimationEvents.SignalName.AnimationEvent, animationEvent);
        ScriptRuntimeAccess.Of(hostNode)?.AnimationEvents.Dispatch(actorKey, animationEvent);
        GD.Print($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: dispatched animation event {animationEvent}{(sentToGraph ? " (behaviour graph + router)" : " (router)")}.");
        GardenDiagnostics.ReportAnimEventDispatch(actorKey, animationEvent, true, sentToGraph ? "PlayIdle:graph+router" : "PlayIdle:router");
        return true;
    }

    private static bool IdleFail(string actorKey, string idleKey, string reason)
    {
        GD.PushWarning($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: {reason}; nothing played.");
        GardenDiagnostics.ReportAnimNoOp(actorKey, "PlayIdle", idleKey, reason);
        return false;
    }

    private static bool TryResolveIdleModel(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, out PlayerController? player, out Node3D model, out string skeletonEntry)
    {
        player = null;
        model = null!;
        skeletonEntry = "";
        if (isPlayerReference(actorKey))
        {
            player = PapyrusReferenceLookup.FindPlayer(hostNode.GetTree().Root) as PlayerController;
            model = player?.GetNodeOrNull<Node3D>("Body/Model");
            skeletonEntry = ActorRigAssembly.HumanSkeletonEntry;
        }
        else
        {
            if (ActorRegistry.Find(actorKey) is not { } actor || !actor.Node.IsInsideTree()) { IdleFail(actorKey, idleKey, "the actor is not loaded"); return false; }
            if (!NpcPuppetMeta.IsAlive(actor.Node)) { IdleFail(actorKey, idleKey, "the actor is not alive"); return false; }
            model = actor.Node;
            skeletonEntry = model.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString();
        }
        if (model?.GetNodeOrNull<Skeleton3D>("Skeleton3D") is null || skeletonEntry.Length == 0) { IdleFail(actorKey, idleKey, "the actor has no animated rig"); return false; }
        return true;
    }


    internal static bool PlayActorIdleWithTarget(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, string targetKey)
    {
        if (!PapyrusReferenceLookup.IsReference3DLoaded(hostNode.GetTree(), isPlayerReference, targetKey))
        {
            GD.PushWarning($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: the target {targetKey} is not loaded; nothing played.");
            return false;
        }
        if (InKillMove(isPlayerReference, actorKey) || InKillMove(isPlayerReference, targetKey))
        {
            GD.PushWarning($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: a kill move holds the actor or the target {targetKey}; nothing played.");
            return false;
        }
        if (TryPlayPaired(hostNode, isPlayerReference, actorKey, idleKey, targetKey))
        {
            GD.Print($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: paired playback toward the loaded target {targetKey}.");
            return true;
        }
        if (!PlayActorIdle(hostNode, isPlayerReference, actorKey, idleKey)) return false;
        GD.Print($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: played toward the loaded target {targetKey}; no paired clip was available for the pair.");
        return true;
    }

    private static bool InKillMove(Func<string, bool> isPlayerReference, string key) =>
        (isPlayerReference(key) ? ActorRegistry.Player : ActorRegistry.Find(key)) is { } identity
        && GodotObject.IsInstanceValid(identity.Node) && PairedKillMoveHost.Reserved(identity.Node);

    private static bool TryPlayPaired(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, string targetKey)
    {
        try
        {
            ActorIdentity? actor = null;
            ActorIdentity? target = null;
            if (isPlayerReference(actorKey))
                actor = ActorRegistry.Player;
            else
                actor = ActorRegistry.Find(actorKey);
            if (isPlayerReference(targetKey))
                target = ActorRegistry.Player;
            else
                target = ActorRegistry.Find(targetKey);
            if (actor is null || target is null) return false;
            if (string.Equals(actor.RefKey, target.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
            if (!GodotObject.IsInstanceValid(actor.Node) || !GodotObject.IsInstanceValid(target.Node)) return false;
            if (!actor.Node.IsInsideTree() || !target.Node.IsInsideTree()) return false;
            var session = ActorCombat.TryBeginExplicitPairedIdle(actor, target, idleKey);
            return session is not null && session.Locked;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: paired attempt failed ({ex.Message}); falling back to solo idle.");
            return false;
        }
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
