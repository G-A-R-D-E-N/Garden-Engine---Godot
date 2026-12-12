using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Placement;

namespace OpenCommonwealth;

internal static class PapyrusReferenceQueryHost
{
    internal static bool ActivateDefault(Node hostNode, Func<string, bool> isPlayerReference, string refKey, PapyrusValue activator, bool bypassBlock)
    {
        if (!hostNode.IsInsideTree() || activator.Reference is not EngineObjectReference reference) return false;
        var key = reference.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
            ? owner.Discriminator : reference.Identity;
        if (!isPlayerReference(key) || PapyrusReferenceLookup.FindPlayer(hostNode.GetTree().Root) is not PlayerController player) return false;
        return player.ActivateDefault(refKey, bypassBlock);
    }

    internal static IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<EngineObjectReference>();
        void AddTarget(string targetKey)
        {
            if (seen.Add(targetKey))
                targets.Add(PapyrusReferenceLookup.MemberHandle(targetKey));
        }
        if (ActorRegistry.Find(actorKey) is { } actor
            && GodotObject.IsInstanceValid(actor.Node)
            && actor.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { } driver
            && driver.Brain.Engaged
            && driver.Brain.Target is { } directTarget)
        {
            AddTarget(directTarget);
        }
        foreach (var npc in ActorRegistry.Npcs())
        {
            if (!GodotObject.IsInstanceValid(npc.Node)) continue;
            var npcDriver = npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName);
            if (npcDriver is null || !npcDriver.Brain.Engaged || npcDriver.Brain.Target is null) continue;
            if (SceneActorLookup.SameForm(npcDriver.Brain.Target, actorKey))
                AddTarget(npc.RefKey);
        }
        return targets;
    }

    internal static bool IsWithinBuildableArea(SceneTree? tree, GameSession? session, Func<string, bool> isPlayerReference, string workshopKey, string targetKey)
    {
        if (tree is null || FindContainer(tree, workshopKey) is not { } bench) return false;
        Vector3 targetPos;
        if (isPlayerReference(targetKey) && PapyrusReferenceLookup.FindPlayer(tree.Root) is PlayerController player)
            targetPos = player.GlobalPosition;
        else if (ActorRegistry.Find(targetKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree())
            targetPos = actor.Node.GlobalPosition;
        else if (PapyrusReferenceLookup.ReferencePosition(tree, session, isPlayerReference, targetKey) is { } pos)
            targetPos = new Vector3((float)pos.X, (float)pos.Z, -(float)pos.Y) * WorldScale.Fo4ToGodot;
        else if (RadicleFormLookup.Placement(targetKey) is { } placed)
            targetPos = new Vector3(placed.Position.X, placed.Position.Z, -placed.Position.Y) * WorldScale.Fo4ToGodot;
        else
            return false;
        return WorkshopBenches.AreaOf(bench)(targetPos);
    }

    internal static Node3D? FindContainer(SceneTree tree, string refKey)
    {
        foreach (var candidate in tree.GetNodesInGroup("containers"))
        {
            if (candidate is not Node3D node || !GodotObject.IsInstanceValid(node) || node.IsQueuedForDeletion() || !node.HasMeta("fo4_form_key")) continue;
            if (SceneActorLookup.SameForm(node.GetMeta("fo4_form_key").AsString(), refKey)) return node;
        }
        return null;
    }
}
