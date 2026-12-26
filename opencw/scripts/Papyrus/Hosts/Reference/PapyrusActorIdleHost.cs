using System;
using System.IO;
using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Idles;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusActorIdleHost
{
    private readonly record struct Admitted(IdleNode Idle, string? AnimationFile, PlayerController? Player, Node3D Model, string SkeletonEntry, string IdleKey);

    private static Action _forgetGraphEnd = static () => { };

    internal static bool PlayActorIdle(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, bool clipOnly = false, bool duringDialogue = false) =>
        Admit(hostNode, isPlayerReference, actorKey, idleKey, null, out var admitted) && Perform(hostNode, actorKey, admitted, clipOnly, duringDialogue: duringDialogue);

    internal static void PlayLineIdle(Node hostNode, string actorKey, Radicle.Interop.FormKey? idle)
    {
        if (idle is { } key && actorKey.Length > 0)
            PlayActorIdle(hostNode, PapyrusSessionHost.IsPlayerReference, actorKey, RecordKey.Format(key), duringDialogue: true);
    }

    internal static bool PlayActorIdleAction(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string actionKey, string? targetKey)
    {
        if (InKillMove(isPlayerReference, actorKey)) return IdleFail(actorKey, actionKey, "a kill move holds the actor");
        if (!TryResolveIdleModel(hostNode, isPlayerReference, actorKey, actionKey, out var player, out var model, out var skeletonEntry)) return false;
        var furniture = FurnitureStateOf(player, model);
        if (furniture is FurnitureState.Entering or FurnitureState.Exiting)
            return IdleFail(actorKey, actionKey, Reason(IdleRefusal.FurnitureTransition, null));
        var session = GameLoader.SessionId;
        Action<Exception> readFailed = ex => GD.PushWarning($"[Papyrus] Actor.PlayIdleAction {actionKey} on {actorKey}: record read failed: {ex.Message}");
        IdleQuery Query(RecordSource records) => new(
            PapyrusActorIdleFacts.UsableGraphs(records, (Node3D?)player ?? model, IdentityOf(isPlayerReference, actorKey), player is not null, InFurniture(player, model)),
            idle => PapyrusActorIdleFacts.Verdict(records, idle.Key, SubjectKey(isPlayerReference, actorKey)!, SubjectKey(isPlayerReference, targetKey), "it is not chosen") == true,
            static _ => false);
        bool Play(IdleNode idle, Action? finished) => Perform(hostNode, actorKey,
            new Admitted(idle, RadicleFormLookup.Idle(idle.Key)?.AnimationFile, player, model, skeletonEntry, idle.Key), clipOnly: false, finished);
        IdleNode? chosen = null;
        IReadOnlyList<IdleNode> steps = [];
        PlayRecordAccess.TryReadRecords(records =>
        {
            if (!GameLoader.TryParseKey(actionKey, out var action)) return;
            var selector = PapyrusActorIdleFacts.Selector(records);
            chosen = selector.FromAction(RecordKey.Format(action), Query(records));
            if (chosen is { Sequence: true }) steps = selector.Steps(chosen);
        }, readFailed);
        if (chosen is null) return IdleFail(actorKey, actionKey, "the action picks no idle to play");
        if (!chosen.Sequence) return Play(chosen, null);
        if (steps.Count == 0) return IdleFail(actorKey, chosen.Key, "the sequence has no steps");
        bool Uninterrupted() => session == GameLoader.SessionId && GodotObject.IsInstanceValid(hostNode) && hostNode.IsInsideTree()
            && !InKillMove(isPlayerReference, actorKey)
            && TryResolveIdleModel(hostNode, isPlayerReference, actorKey, actionKey, out _, out var current, out _)
            && current == model && NpcPuppetMeta.IsAlive(current) && FurnitureStateOf(player, model) == furniture;
        IdleNode? Pick(IdleNode step)
        {
            if (!Uninterrupted()) return null;
            IdleNode? picked = null;
            PlayRecordAccess.TryReadRecords(records => picked = PapyrusActorIdleFacts.Selector(records).StepResult(step, Query(records)), readFailed);
            if (picked is not { Event.Length: > 0 }) IdleFail(actorKey, step.Key, "the sequence step plays nothing");
            return picked;
        }
        return PapyrusActorIdleFacts.Chains.Run(SubjectKey(isPlayerReference, actorKey)!, steps, Pick, Play);
    }

    private static bool Admit(Node hostNode, Func<string, bool> isPlayerReference, string actorKey, string idleKey, string? targetKey, out Admitted admitted)
    {
        admitted = default;
        if (InKillMove(isPlayerReference, actorKey)) return IdleFail(actorKey, idleKey, "a kill move holds the actor");
        if (RadicleFormLookup.Idle(idleKey) is not { } record) return IdleFail(actorKey, idleKey, "Radicle decoded no IDLE record");
        if (!TryResolveIdleModel(hostNode, isPlayerReference, actorKey, idleKey, out var player, out var model, out var skeletonEntry)) return false;
        var node = new IdleNode(idleKey, null, null, record.BehaviorGraph, record.AnimationEvent, false, false);
        IReadOnlyList<string> graphs = [];
        bool? verdict = null;
        Action<Exception> readFailed = ex => GD.PushWarning($"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: record read failed: {ex.Message}");
        PlayRecordAccess.TryReadRecords(records => graphs = PapyrusActorIdleFacts.UsableGraphs(records, (Node3D?)player ?? model,
            IdentityOf(isPlayerReference, actorKey), player is not null, InFurniture(player, model)), readFailed);
        PlayRecordAccess.TryReadRecords(records => verdict = PapyrusActorIdleFacts.Verdict(records, idleKey, SubjectKey(isPlayerReference, actorKey)!,
            SubjectKey(isPlayerReference, targetKey), "the named idle plays anyway"), readFailed);
        var refusal = IdleSelector.Named(node, false, FurnitureStateOf(player, model) is FurnitureState.Entering or FurnitureState.Exiting,
            graphs, _ => verdict);
        if (refusal != IdleRefusal.None) return IdleFail(actorKey, idleKey, Reason(refusal, node));
        admitted = new Admitted(node, record.AnimationFile, player, model, skeletonEntry, idleKey);
        return true;
    }

    private static bool Perform(Node hostNode, string actorKey, Admitted admitted, bool clipOnly, Action? finished = null, bool duringDialogue = false)
    {
        var (idle, file, player, model, skeletonEntry, idleKey) = admitted;
        var entry = ActorIdleClip.Entry(file);
        var clip = entry is null ? null : IdleAnimationClip(entry, skeletonEntry);
        if (clip is null && clipOnly) return IdleFail(actorKey, idleKey, $"no playable clip (GNAM '{file}')");
        Action? playClip = entry is null || clip is null ? null : () => ActorIdlePlayback.Play(model, entry, clip, () => PlayerCharGenActive(hostNode) || duringDialogue && NpcDialogue.Active is not null, finished);
        var graph = player?.AnimationBridge is { IsUsingBehavior: true } running ? running : null;
        var sentToGraph = false;
        Func<string, bool>? sendToGraph = graph is null ? null : animationEvent => sentToGraph = graph.SendEvent(animationEvent);
        var played = IdleSelector.Send(idle.Event, playClip, sendToGraph,
            animationEvent =>
            {
                if (clip is null) NpcAnimationEvents.Ensure(model).EmitSignal(NpcAnimationEvents.SignalName.AnimationEvent, animationEvent);
                ScriptRuntimeAccess.Of(hostNode)?.AnimationEvents.Dispatch(actorKey, animationEvent);
                if (clip is null) GardenDiagnostics.ReportAnimEventDispatch(actorKey, animationEvent, true, sentToGraph ? "PlayIdle:graph+router" : "PlayIdle:router");
            });
        if (!played) return IdleFail(actorKey, idleKey, $"no playable clip (GNAM '{file}') and no behaviour graph took event '{idle.Event}'");
        PapyrusActorIdleFacts.Chains.Interrupt(player is null ? actorKey : LiveStateStore.PlayerKey);
        if (finished is not null && clip is null)
        {
            if (sentToGraph) WhenGraphEnds(graph!, model, idle.Event!, finished);
            else GD.Print($"[Papyrus] Actor.PlayIdleAction on {actorKey}: nothing reports when {idle.Event} finishes; the sequence stops at {idleKey}.");
        }
        GD.Print(clip is null
            ? sentToGraph
                ? $"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: the behaviour graph took event {idle.Event}."
                : $"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: no behaviour graph ran event {idle.Event}; it was raised for its listeners."
            : $"[Papyrus] Actor.PlayIdle {idleKey} on {actorKey}: playing {entry}{(sentToGraph ? " (behaviour graph took the event)" : "")}.");
        return true;
    }

    private static void WhenGraphEnds(AnimationGraphBridge graph, Node3D model, string animationEvent, Action finished)
    {
        _forgetGraphEnd();
        var unchanged = ActorIdlePlayback.Turns.Capture(model.GetInstanceId());
        var raised = IdleTurns.WhenEnded(animationEvent, () => GodotObject.IsInstanceValid(model) && unchanged(), () => _forgetGraphEnd(),
            queued => Callable.From(queued).CallDeferred(), finished);
        graph.AnimationEvent += raised;
        _forgetGraphEnd = () =>
        {
            if (GodotObject.IsInstanceValid(graph)) graph.AnimationEvent -= raised;
            _forgetGraphEnd = static () => { };
        };
    }

    private static string Reason(IdleRefusal refusal, IdleNode? idle) => refusal switch
    {
        IdleRefusal.PairedAnimation => "the actor is in a paired animation",
        IdleRefusal.FurnitureTransition => "the actor is entering or leaving furniture",
        IdleRefusal.UnusableGraph => $"the actor does not have the behaviour graph '{idle?.Graph}'",
        _ => "the idle's conditions do not pass",
    };

    private static ActorIdentity? IdentityOf(Func<string, bool> isPlayerReference, string key) =>
        isPlayerReference(key) ? ActorRegistry.Player : ActorRegistry.Find(key);

    private static string? SubjectKey(Func<string, bool> isPlayerReference, string? key) =>
        key is not null && isPlayerReference(key) ? LiveStateStore.PlayerKey : key;

    private static FurnitureState FurnitureStateOf(PlayerController? player, Node3D model) =>
        (model.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName)
            ?? player?.GetNodeOrNull<FurniturePlayback>(FurniturePlayback.NodeName))?.State ?? FurnitureState.None;

    private static bool InFurniture(PlayerController? player, Node3D model) =>
        player is { IsSeatedOnFurniture: true } || FurnitureStateOf(player, model) != FurnitureState.None;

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
        if (!Admit(hostNode, isPlayerReference, actorKey, idleKey, targetKey, out var admitted)) return false;
        if (TryPlayPaired(hostNode, isPlayerReference, actorKey, idleKey, targetKey))
        {
            GD.Print($"[Papyrus] Actor.PlayIdleWithTarget {idleKey} on {actorKey}: paired playback toward the loaded target {targetKey}.");
            return true;
        }
        if (!Perform(hostNode, actorKey, admitted, clipOnly: false)) return false;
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
