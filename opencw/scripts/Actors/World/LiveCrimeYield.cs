using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

/* Requires: main thread only. */
internal static class LiveCrimeYield
{
    // Constraint: only the player's own holster offers a yield; kill moves and unequipping sheathe without it.
    [ModuleInitializer]
    internal static void Install() => PlayerCombatCoordinator.PlayerHolstered += Offer;

    private static void Offer()
    {
        if (ActorRegistry.Player is not { } player || !GodotObject.IsInstanceValid(player.Node)) return;
        var npcs = ActorRegistry.Npcs();
        var crimes = CrimeLedger.Current.Yield(owner => npcs.Any(npc =>
            string.Equals(npc.RefKey, owner, StringComparison.OrdinalIgnoreCase) || string.Equals(npc.NpcKey, owner, StringComparison.OrdinalIgnoreCase)));
        if (crimes.Count == 0 && !TryAcceptBountyYield(player, npcs)) return;
        if (CeaseFire(player, npcs) is { } nearest)
            CrimeLines.Say(player.Node, nearest.RefKey, CrimeYield.AcceptYieldSubtype);
    }

    private static bool TryAcceptBountyYield(ActorIdentity player, IReadOnlyList<ActorIdentity> npcs)
    {
        var standing = CrimeLedger.Current.Standing;
        var bountyFactions = CrimeLedger.Current.Factions
            .Where(pair => pair.Value.Bounty > 0
                && standing.IsFlagged(pair.Key)
                && !standing.CoversByScript(other => string.Equals(other, pair.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (bountyFactions.Count == 0) return false;
        var active = npcs.Where(npc => ActorDetection.IsActive(ActorCombat.Of(npc.Node), npc.Node)).ToList();
        var teammates = active.Where(npc => NpcCombatDriver.IsTeammate(npc.Node, npc.RefKey)).ToList();
        var others = active.Except(teammates).ToList();
        var playerSide = teammates.Select(npc => npc.RefKey).Append(player.RefKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fighting = others.Where(npc => TargetOf(npc) is { } target && playerSide.Contains(target)).ToList();
        if (fighting.Count == 0) return false;
        var factionsByRef = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var nonSurrendering = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var npc in fighting)
        {
            if (IsIndependentHostile(npc, player))
            {
                nonSurrendering.Add(npc.RefKey);
                continue;
            }
            var memberFactions = CrimeFactionsOf(npc);
            var flaggedFactions = memberFactions.Where(standing.IsFlagged).ToList();
            if (flaggedFactions.Count == 0 || !flaggedFactions.All(bountyFactions.Contains))
            {
                nonSurrendering.Add(npc.RefKey);
                continue;
            }
            factionsByRef[npc.RefKey] = flaggedFactions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        bool RefusesSurrender(string key) => nonSurrendering.Contains(key)
            || (!factionsByRef.ContainsKey(key)
                && ActorRegistry.Find(key) is { Kind: ActorKind.Npc } other
                && IsIndependentHostile(other, player));
        var accepted = CrimeYield.StandingDown(
            fighting.Select(npc => npc.RefKey),
            ActorPerception.Groups.MembersOf,
            RefusesSurrender);
        var eligibleFactions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var refKey in accepted)
            if (factionsByRef.TryGetValue(refKey, out var owned))
                eligibleFactions.UnionWith(owned);
        if (eligibleFactions.Count == 0) return false;
        return CrimeLedger.Current.TryYieldBounty(eligibleFactions.Contains);
    }

    private static bool IsIndependentHostile(ActorIdentity npc, ActorIdentity player) =>
        !NpcCombatDriver.IsTeammate(npc.Node, npc.RefKey)
        && ActorRelations.Source.Between(npc, player) == ActorRelation.Enemy
        && !(ActorRelations.Source is PlayerEnemyRelations enemies && enemies.OnlyForCrime(npc, player));

    private static HashSet<string> CrimeFactionsOf(ActorIdentity npc)
    {
        var factions = new HashSet<string>(RadicleActorFactions.MemberFactions(npc.RefKey), StringComparer.OrdinalIgnoreCase);
        var baseKey = GodotObject.IsInstanceValid(npc.Node) ? NpcPuppetMeta.BaseKeyOf(npc.Node) : "";
        if (RadicleCrimeFactions.FactionOfActor(npc.RefKey, baseKey.Length > 0 ? baseKey : npc.NpcKey) is { } own)
            factions.Add(own);
        return factions;
    }

    internal static ActorIdentity? CeaseFire(ActorIdentity player, IReadOnlyList<ActorIdentity> npcs)
    {
        var active = npcs.Where(npc => ActorDetection.IsActive(ActorCombat.Of(npc.Node), npc.Node)).ToList();
        var teammates = active.Where(npc => NpcCombatDriver.IsTeammate(npc.Node, npc.RefKey)).ToList();
        var others = active.Except(teammates).ToList();
        var playerSide = teammates.Select(npc => npc.RefKey).Append(player.RefKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Hostile(string key) => ActorRegistry.Find(key) is { Kind: ActorKind.Npc } npc && !NpcCombatDriver.IsTeammate(npc.Node, npc.RefKey)
            && ActorRelations.Source.Between(npc, player) == ActorRelation.Enemy;
        var fighting = others.Where(npc => TargetOf(npc) is { } target && playerSide.Contains(target)).Select(npc => npc.RefKey).ToList();
        var down = CrimeYield.StandingDown(fighting, ActorPerception.Groups.MembersOf, Hostile).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stoodDown = others.Where(npc => down.Contains(npc.RefKey)).ToList();
        foreach (var npc in stoodDown) StandDown(npc);
        foreach (var teammate in teammates)
            if (TargetOf(teammate) is { } target && down.Contains(target)) StandDown(teammate);
        foreach (var npc in others)
        {
            if (Hostile(npc.RefKey)) continue;
            if (npc.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is { } perception && perception.HasNoticed(player.RefKey))
                perception.Forget();
            npc.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.CancelCrimeFleeIfCleared();
        }
        return stoodDown.MinBy(npc => npc.Node.GlobalPosition.DistanceSquaredTo(player.Node.GlobalPosition));
    }

    private static string? TargetOf(ActorIdentity npc)
    {
        if (npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain: { Engaged: true, Target: { } engaged } }) return engaged;
        return npc.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection
            ? detection.AggroTarget ?? detection.ForcedTarget ?? detection.ParkedTarget
            : null;
    }

    private static void StandDown(ActorIdentity npc)
    {
        npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Reset();
        npc.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.ClearAggro();
        npc.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName)?.Forget();
    }
}
