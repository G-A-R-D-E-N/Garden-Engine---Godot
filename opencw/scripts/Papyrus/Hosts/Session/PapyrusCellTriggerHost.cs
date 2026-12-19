using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal sealed class PapyrusCellTriggerHost
{
    private static StringName? _formKeyMetaSn;
    private static StringName? _triggerVolumesGroupSn;
    private static StringName? _triggerWiredMetaSn;
    private readonly Func<GameSession?> _getSession;
    private readonly ActivateParentGraph _activateParents;
    private readonly ActivateParentBatchLoader _activateParentLoader;
    private readonly Func<PapyrusOwnerId, string?> _actorTypeOf;
    private readonly Func<bool> _isHostReady;
    private readonly Func<Node, bool> _isCurrentCellsHost;
    private readonly Dictionary<Area3D, (Area3D.BodyEnteredEventHandler Enter, Area3D.BodyExitedEventHandler Exit)> _triggerHandlers = new();

    internal PapyrusCellTriggerHost(
        Func<GameSession?> getSession,
        ActivateParentGraph activateParents,
        Func<PapyrusOwnerId, string?> actorTypeOf,
        Func<bool> isHostReady,
        Func<Node, bool> isCurrentCellsHost)
    {
        _getSession = getSession;
        _activateParents = activateParents;
        _activateParentLoader = new ActivateParentBatchLoader(activateParents);
        _actorTypeOf = actorTypeOf;
        _isHostReady = isHostReady;
        _isCurrentCellsHost = isCurrentCellsHost;
    }

    internal void RegisterActivateParents(Node root)
    {
        var keys = new List<string>();
        var formKeyMeta = _formKeyMetaSn ??= new("fo4_form_key");
        if (ReferenceEnable.TryCopyCellFormKeys(root, keys))
        {
            if (root.HasMeta(formKeyMeta))
            {
                using var meta = root.GetMeta(formKeyMeta);
                var refKey = meta.AsString();
                if (!string.IsNullOrWhiteSpace(refKey)) keys.Add(refKey);
            }
        }
        else
        {
            CollectFormKeys(root, keys, formKeyMeta);
        }
        if (keys.Count == 0) return;
        _activateParentLoader.Register(
            root,
            keys,
            GameLoader.SessionId,
            RadicleLinkedRefs.ReadActivateParentsBatch,
            static () => GameLoader.SessionId,
            static ex => GD.PushWarning($"[Papyrus] Async activate-parent read failed: {ex.Message}"));
    }

    internal void FlushPendingActivateParents(string? refKey = null) =>
        _activateParentLoader.Flush(GameLoader.SessionId, static root => GodotObject.IsInstanceValid((Node)root), refKey);

    internal void DrainPendingActivateParents() =>
        _activateParentLoader.Drain(GameLoader.SessionId, static root => GodotObject.IsInstanceValid((Node)root));

    internal void UnregisterActivateParents(Node node)
    {
        if (_activateParentLoader.Unregister(node)) return;
        UnregisterActivateParentsWalk(node, _formKeyMetaSn ??= new("fo4_form_key"));
    }

    private void UnregisterActivateParentsWalk(Node node, StringName formKeyMeta)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeyMeta)) return;
        if (node.HasMeta(formKeyMeta))
        {
            using var meta = node.GetMeta(formKeyMeta);
            var refKey = meta.AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                _activateParents.UnregisterChild(refKey);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            UnregisterActivateParentsWalk(node.GetChild(i), formKeyMeta);
    }

    internal void WireIfTriggerVolume(Node node)
    {
        if (node is Area3D area && area.IsInGroup(_triggerVolumesGroupSn ??= new("trigger_volumes")) && PapyrusReferenceLookup.TryOwner(area, out var triggerOwner))
            WireTriggerHandler(area, triggerOwner);
    }

    internal void WireTriggerHandler(Area3D area, PapyrusOwnerId owner)
    {
        area.CollisionMask |= PhysicsLayers.Bit(PhysicsLayers.PickOnly);
        var wiredMeta = _triggerWiredMetaSn ??= new("papyrus_trigger_wired");
        if (area.HasMeta(wiredMeta)) return;
        area.SetMeta(wiredMeta, true);
        Area3D.BodyEnteredEventHandler entered = body => { if (_isCurrentCellsHost(area)) Trigger(area, owner, body, true); };
        Area3D.BodyExitedEventHandler exited = body => { if (_isCurrentCellsHost(area)) Trigger(area, owner, body, false); };
        _triggerHandlers[area] = (entered, exited);
        area.BodyEntered += entered;
        area.BodyExited += exited;
    }

    internal void UnwireTriggerHandlers(Node node)
    {
        if (_triggerHandlers.Count == 0) return;
        List<Area3D>? drop = null;
        foreach (var area in _triggerHandlers.Keys)
        {
            if (!GodotObject.IsInstanceValid(area) || ReferenceEquals(area, node) || node.IsAncestorOf(area))
                (drop ??= new List<Area3D>()).Add(area);
        }
        if (drop == null) return;
        for (int i = 0; i < drop.Count; i++) UnwireTriggerHandler(drop[i]);
    }

    internal void UnwireAll()
    {
        _activateParentLoader.Clear();
        if (_triggerHandlers.Count == 0) return;
        foreach (var area in new List<Area3D>(_triggerHandlers.Keys)) UnwireTriggerHandler(area);
    }

    private void UnwireTriggerHandler(Area3D area)
    {
        if (!_triggerHandlers.Remove(area, out var handlers) || !GodotObject.IsInstanceValid(area)) return;
        area.BodyEntered -= handlers.Enter;
        area.BodyExited -= handlers.Exit;
        var wiredMeta = _triggerWiredMetaSn ??= new("papyrus_trigger_wired");
        if (area.HasMeta(wiredMeta)) area.RemoveMeta(wiredMeta);
    }

    private void Trigger(Area3D volume, PapyrusOwnerId area, Node body, bool entering)
    {
        if (!ActorEnableState.IsEnabled(volume)) return;
        if (body is StaticBody3D && body.Name != NpcPickBody.BodyName) return;
        var session = _getSession();
        if (!_isHostReady() || session is null) return;
        Node? holder = body;
        PapyrusOwnerId actor = default;
        while (holder is not null && !PapyrusReferenceLookup.TryOwner(holder, out actor)) holder = holder.GetParent();
        var name = entering ? "OnTriggerEnter" : "OnTriggerLeave";
        if (holder is null)
        {
            GD.Print($"[Papyrus] {name} {area.Key} skipped: {body.Name} carries no reference identity");
            return;
        }
        var batch = session.Trigger(area, actor, entering, _actorTypeOf(actor));
        GD.Print($"[Papyrus] {name} {area.Key} by {actor.Key}: delivered={batch.Delivered} refused={batch.Refused} no-handler={batch.NoHandler}");
        foreach (var outcome in batch.Outcomes.Where(outcome => outcome.Result != EventDelivery.Delivered))
            GD.Print($"[Papyrus] {name} {outcome.Owner.Key} {outcome.Result}: {outcome.Reason ?? "no reason given"}{(session.Host is RadicleScriptHost radicle && outcome.Result == EventDelivery.Refused && radicle.LastNativeFailure is { } failure ? $"; last native failure: {failure}" : "")}");
    }

    private static void CollectFormKeys(Node node, List<string> keys, StringName formKeyMeta)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeyMeta)) return;
        if (node.HasMeta(formKeyMeta))
        {
            using var meta = node.GetMeta(formKeyMeta);
            var refKey = meta.AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                keys.Add(refKey);
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectFormKeys(node.GetChild(i), keys, formKeyMeta);
    }
}
