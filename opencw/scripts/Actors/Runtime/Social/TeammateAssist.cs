using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class TeammateAssist
{
    [ModuleInitializer]
    internal static void Install()
    {
        ActorCombat.Hit -= OnHit;
        ActorCombat.Hit += OnHit;
    }

    private static bool IsTeammate(ActorIdentity actor) =>
        SquadRoster.Current.IsInSquad(actor.RefKey)
        || ContainerLedger.Current.Companions.IsTeammate(actor.RefKey,
            GodotObject.IsInstanceValid(actor.Node) && ScriptRuntimeAccess.Of(actor.Node)?.Teammates.IsTeammate(actor.RefKey) == true);

    /* Requires: main thread. */
    internal static string? FoeOf(ActorDetection detection, ActorIdentity player)
    {
        var self = detection.Observer;
        if (self.Kind != ActorKind.Npc || !IsTeammate(self)) return null;
        var from = self.Node.GlobalPosition;
        return TeammateAssistRules.Foe(self.RefKey, player.RefKey, detection.Range, ActorRegistry.Npcs()
            .Where(other => GodotObject.IsInstanceValid(other.Node) && other.Node.IsInsideTree() && !ActorDetection.IsDead(other) && !IsTeammate(other))
            .Select(other => (other.RefKey, other.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.EstablishedTarget, (float)from.DistanceTo(other.Node.GlobalPosition))));
    }

    internal static bool StillScans(ActorDetection detection, string foeKey) =>
        ActorRegistry.Player is { } player && FoeOf(detection, player) == foeKey;

    internal static bool AssistsAgainst(ActorIdentity attacker, ActorCombat victim) =>
        attacker.Kind == ActorKind.Npc && IsTeammate(attacker) && !IsTeammate(victim.Identity)
        && !(victim.State.IgnoreFriendlyHits && ActorRelations.Source.Between(victim.Identity, attacker) is ActorRelation.Ally or ActorRelation.Friend);

    internal static bool StillAssists(string attackerKey, ActorCombat victim) =>
        ActorRegistry.Find(attackerKey) is { } attacker && AssistsAgainst(attacker, victim);

    private static void OnHit(ActorCombat victim, ActorIdentity? attacker, string? weapon, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? part, float? mitigated, bool partDamageAlreadyMultiplied)
    {
        if (attacker is null || victim.State.IsDead || !AssistsAgainst(attacker, victim)) return;
        if (victim.Identity.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { AggroTarget: null, ForcedTarget: null } detection)
            detection.EngageAssist(attacker.RefKey);
    }
}
