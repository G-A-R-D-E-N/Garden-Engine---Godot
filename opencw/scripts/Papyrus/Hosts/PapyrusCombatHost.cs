using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Scenes;

namespace OpenCommonwealth;

internal static class PapyrusCombatHost
{
    internal static void ResetRelations() => PapyrusCombatRelations.ResetRelations();

    internal static ActorCombatAccess CreateControl() =>
        new(ActorStateOf, BrainOf, AggroOf, ClearAggroOf, LiveKeys, Revive, ToEngine, ToScript, ActorRegistry.PlayerKey, EngageOf, KillCombat);

    internal static LiveActorCombat CreateLiveCombat() => new(
        CreateControl(),
        PapyrusCombatRelations.CreateRelationLookup(),
        PapyrusCombatRelations.Enemies,
        PapyrusCombatRelations.CreateAvifLookup());

    private static ActorIdentity? Live(string refKey) =>
        SceneActorLookup.FindActor(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) ? actor : null;

    private static ActorState? ActorStateOf(string refKey) =>
        Live(refKey) is { } actor ? ActorCombat.Of(actor.Node)?.State : null;

    private static bool KillCombat(string actorKey, string? source, ActorState state)
    {
        if (Live(actorKey) is not { } actor || ActorCombat.Of(actor.Node) is not { } combat || combat.State != state) return false;
        var killer = source is null ? null : Live(source) ?? ActorRegistry.Find(source);
        var amount = state.Health ?? 0f;
        if (source == ActorRegistry.PlayerKey || killer?.Kind == ActorKind.Player) combat.Kill(killer, lethalAmount: amount);
        else
        {
            combat.PrepareDeath(killer, amount);
            if (state.Slay(source, false)) combat.SyncDeath(killer, amount);
            else combat.ClearPendingImpulse();
        }
        return true;
    }

    private static NpcCombatBrain? BrainOf(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain;

    private static string? AggroOf(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.AggroTarget;

    private static void ClearAggroOf(string refKey) =>
        Live(refKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.ClearAggro();

    private static void EngageOf(string refKey, string targetKey)
    {
        if (Live(refKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection)
            detection.Engage(targetKey);
        else
            GD.PushWarning($"[Papyrus] StartCombat {refKey} -> {targetKey}: the actor has no live detection node; combat not started");
    }

    private static IEnumerable<string> LiveKeys() => ActorRegistry.Npcs().Select(actor => actor.RefKey);

    private static void Revive(string refKey)
    {
        if (Live(refKey) is { } actor) ActorCombat.RestoreAlive(actor.Node);
    }

    private static string ToEngine(string refKey) => SceneActorLookup.FindActor(refKey)?.RefKey ?? refKey;

    private static string ToScript(string engineKey) =>
        SceneActorLookup.FindActor(engineKey) is { Kind: ActorKind.Player } ? SceneRuntime.PlayerRefKey : engineKey;
}
