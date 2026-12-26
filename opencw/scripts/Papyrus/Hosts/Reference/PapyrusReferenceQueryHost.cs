using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal static class PapyrusReferenceQueryHost
{
    internal static bool ActivateDefault(Node hostNode, Func<string, bool> isPlayerReference, string refKey, PapyrusValue activator, bool bypassBlock)
    {
        if (!hostNode.IsInsideTree() || activator.Reference is not EngineObjectReference reference) return false;
        var key = reference.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
            ? owner.Discriminator : reference.Identity;
        if (!isPlayerReference(key)) return ActivateForNonPlayer(hostNode, refKey, bypassBlock);
        if (PapyrusReferenceLookup.FindPlayer(hostNode.GetTree().Root) is not PlayerController player) return false;
        if (player.ActivateDefault(refKey, bypassBlock)) return true;
        if (!player.HasLinkedActivationTarget(refKey) && ScriptRuntimeAccess.Of(hostNode) is PapyrusRuntime runtime)
            runtime.CellHost.QueueScriptActivation(refKey, bypassBlock);
        return false;
    }

    private static bool ActivateForNonPlayer(Node hostNode, string refKey, bool bypassBlock)
    {
        if (!bypassBlock && ScriptRuntimeAccess.Of(hostNode)?.Blocks.IsBlocked(refKey) == true) return false;
        if (FindActivatable(hostNode.GetTree(), refKey) is not { } node) return false;
        return ScriptActivation.ByNonPlayer(
            ActivationTargets.From(node),
            door => ContainerLedger.Current.CurrentLock(door, DoorOpenAccess.LockedByDefault(door)),
            ToggleDoor,
            [new("radio", _ => PlacedRadios.Toggle(node)), WorkshopPowerGrid.Current.SwitchOpener()]);
    }

    private static bool ToggleDoor(string refKey)
    {
        var doors = new DoorOpenAccess();
        return doors.TryGetOpen(refKey, out var open) && doors.TrySetOpen(refKey, !open);
    }

    private static readonly string[] ActivatableGroups = ["doors", "activators"];

    private static Node3D? FindActivatable(SceneTree tree, string refKey)
    {
        foreach (var group in ActivatableGroups)
            foreach (var candidate in tree.GetNodesInGroup(group))
                if (candidate is Node3D node && GodotObject.IsInstanceValid(node) && !node.IsQueuedForDeletion() && node.HasMeta("fo4_form_key"))
                {
                    using var meta = node.GetMeta("fo4_form_key");
                    if (string.Equals(meta.AsString(), refKey, StringComparison.OrdinalIgnoreCase)) return node;
                }
        return null;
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
