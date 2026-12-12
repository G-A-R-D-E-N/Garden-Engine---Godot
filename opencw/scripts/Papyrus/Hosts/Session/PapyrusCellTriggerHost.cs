using System;
using System.Collections.Generic;
using System.Linq;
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

internal sealed class PapyrusCellTriggerHost(
    Func<GameSession?> getSession,
    ActivateParentGraph activateParents,
    Func<PapyrusOwnerId, string?> actorTypeOf,
    Func<bool> isHostReady,
    Func<Node, bool> isCurrentCellsHost)
{
    private readonly Dictionary<Area3D, (Area3D.BodyEnteredEventHandler Enter, Area3D.BodyExitedEventHandler Exit)> _triggerHandlers = new();

    internal void RegisterActivateParents(Node root)
    {
        var keys = new List<string>();
        CollectFormKeys(root, keys);
        if (keys.Count == 0) return;
        foreach (var (refKey, flags, parents) in RadicleLinkedRefs.ReadActivateParentsBatch(keys))
            activateParents.Register(refKey, flags, parents);
    }

    internal void UnregisterActivateParents(Node node)
    {
        if (node.HasMeta("fo4_form_key"))
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                activateParents.UnregisterChild(refKey);
        }
        foreach (var child in node.GetChildren())
            UnregisterActivateParents(child);
    }

    internal void WireIfTriggerVolume(Node node)
    {
        if (node is Area3D area && area.IsInGroup("trigger_volumes") && PapyrusReferenceLookup.TryOwner(area, out var triggerOwner))
            WireTriggerHandler(area, triggerOwner);
    }

    internal void WireTriggerHandler(Area3D area, PapyrusOwnerId owner)
    {
        area.CollisionMask |= PhysicsLayers.Bit(PhysicsLayers.PickOnly);
        if (area.HasMeta("papyrus_trigger_wired")) return;
        area.SetMeta("papyrus_trigger_wired", true);
        Area3D.BodyEnteredEventHandler entered = body => { if (isCurrentCellsHost(area)) Trigger(area, owner, body, true); };
        Area3D.BodyExitedEventHandler exited = body => { if (isCurrentCellsHost(area)) Trigger(area, owner, body, false); };
        _triggerHandlers[area] = (entered, exited);
        area.BodyEntered += entered;
        area.BodyExited += exited;
    }

    internal void UnwireTriggerHandlers(Node node)
    {
        if (node is Area3D area) UnwireTriggerHandler(area);
        foreach (var child in node.GetChildren()) UnwireTriggerHandlers(child);
    }

    internal void UnwireAll()
    {
        foreach (var area in _triggerHandlers.Keys.ToArray()) UnwireTriggerHandler(area);
    }

    private void UnwireTriggerHandler(Area3D area)
    {
        if (!_triggerHandlers.Remove(area, out var handlers) || !GodotObject.IsInstanceValid(area)) return;
        area.BodyEntered -= handlers.Enter;
        area.BodyExited -= handlers.Exit;
        if (area.HasMeta("papyrus_trigger_wired")) area.RemoveMeta("papyrus_trigger_wired");
    }

    private void Trigger(Area3D volume, PapyrusOwnerId area, Node body, bool entering)
    {
        if (!ActorEnableState.IsEnabled(volume)) return;
        if (body is StaticBody3D && body.Name != NpcPickBody.BodyName) return;
        var session = getSession();
        if (!isHostReady() || session is null) return;
        Node? holder = body;
        PapyrusOwnerId actor = default;
        while (holder is not null && !PapyrusReferenceLookup.TryOwner(holder, out actor)) holder = holder.GetParent();
        var name = entering ? "OnTriggerEnter" : "OnTriggerLeave";
        if (holder is null)
        {
            GD.Print($"[Papyrus] {name} {area.Key} skipped: {body.Name} carries no reference identity");
            return;
        }
        var batch = session.Trigger(area, actor, entering, actorTypeOf(actor));
        GD.Print($"[Papyrus] {name} {area.Key} by {actor.Key}: delivered={batch.Delivered} refused={batch.Refused} no-handler={batch.NoHandler}");
        foreach (var outcome in batch.Outcomes.Where(outcome => outcome.Result != EventDelivery.Delivered))
            GD.Print($"[Papyrus] {name} {outcome.Owner.Key} {outcome.Result}: {outcome.Reason ?? "no reason given"}{(session.Host is RadicleScriptHost radicle && outcome.Result == EventDelivery.Refused && radicle.LastNativeFailure is { } failure ? $"; last native failure: {failure}" : "")}");
    }

    private static void CollectFormKeys(Node node, List<string> keys)
    {
        if (node.HasMeta("fo4_form_key"))
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                keys.Add(refKey);
        }
        foreach (var child in node.GetChildren())
            CollectFormKeys(child, keys);
    }
}
