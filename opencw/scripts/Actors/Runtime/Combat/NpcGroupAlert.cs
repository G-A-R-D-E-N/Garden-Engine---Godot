using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

internal static class NpcGroupAlert
{
    [ModuleInitializer]
    internal static void Install() => ActorCombat.Killed += static (victim, killer) => Raise(victim.Identity, killer);

    public static void Raise(ActorIdentity source, string? targetKey)
    {
        if (targetKey is null || ActorRegistry.Find(targetKey) is not { } target) return;
        foreach (var helper in ActorRegistry.Npcs())
        {
            if (helper.RefKey == source.RefKey || helper.RefKey == target.RefKey) continue;
            if (!ActorDetection.IsActive(ActorCombat.Of(helper.Node), helper.Node)) continue;
            if (helper.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection) continue;
            bool fighting = IsFighting(helper.Node, detection);
            if (fighting && (detection.AggroTarget ?? detection.ForcedTarget ?? detection.ParkedTarget) != target.RefKey) continue;
            if (!Helps(helper, detection, source, target)) continue;
            if (!fighting) detection.Alert(target);
            if (!ActorDetection.IsDead(source)) ActorPerception.Groups.Join(helper.RefKey, source.RefKey);
        }
    }

    public static ActorIdentity? FightToJoin(ActorDetection detection)
    {
        var helper = detection.Observer;
        foreach (var source in ActorRegistry.Npcs())
        {
            if (source.RefKey == helper.RefKey || !GodotObject.IsInstanceValid(source.Node)
                || source.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is not { Brain: { Engaged: true, Target: { } key } }
                || ActorRegistry.Find(key) is not { } target || target.RefKey == helper.RefKey
                || !GodotObject.IsInstanceValid(target.Node) || !target.Node.IsInsideTree() || ActorDetection.IsDead(target)
                || !ActorDetection.IsActive(ActorCombat.Of(source.Node), source.Node)) continue;
            var sight = source.Node.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName);
            bool sourceSeeing = sight is not null && sight.IsSeeing(key);
            if (!sourceSeeing && !InHearingRange(helper.Node, source.Node, NpcGroupAlertRules.DefaultCallForHelpRadiusMeters)) continue;
            if (!Helps(helper, detection, source, target)) continue;
            ActorPerception.Groups.Join(helper.RefKey, source.RefKey);
            return target;
        }
        return null;
    }

    private static bool Helps(ActorIdentity helper, ActorDetection detection, ActorIdentity source, ActorIdentity target)
    {
        if (target.Kind == ActorKind.Player && NpcCombatDriver.IsTeammate(helper.Node, helper.RefKey)) return false;
        var relations = detection.Relations ?? ActorRelations.Source;
        var toSource = relations.Between(helper, source);
        if (toSource is not (ActorRelation.Ally or ActorRelation.Friend)) return false;
        bool allyOrFriendOfTarget = relations.Between(helper, target) is ActorRelation.Ally or ActorRelation.Friend;
        if (allyOrFriendOfTarget) return false;
        bool inHearing = InHearingRange(helper.Node, source.Node, NpcGroupAlertRules.DefaultCallForHelpRadiusMeters);
        bool inSight = !inHearing && InSight(helper.Node, detection, source.Node);
        return NpcGroupAlertRules.Joins(
            ServicesNpcCombatRuntimePort.ReadAssistance(helper.NpcKey) ?? 0,
            toSource == ActorRelation.Ally,
            toSource == ActorRelation.Friend,
            allyOrFriendOfTarget,
            inSight,
            inHearing);
    }

    private static bool InHearingRange(Node3D helper, Node3D source, float radiusMeters) =>
        helper.GlobalPosition.DistanceSquaredTo(source.GlobalPosition) <= radiusMeters * radiusMeters;

    private static bool IsFighting(Node3D node, ActorDetection detection) =>
        node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain.Engaged: true }
        || (detection.AggroTarget ?? detection.ForcedTarget ?? detection.ParkedTarget) is not null;

    private static bool InSight(Node3D helper, ActorDetection detection, Node3D source)
    {
        Vector3 eye = helper.GlobalPosition + Vector3.Up * detection.EyeHeight;
        Vector3 aim = source.GlobalPosition + Vector3.Up * detection.TargetHeight;
        return eye.DistanceTo(aim) <= detection.Range && ActorDetection.CanSee(helper, eye, aim, source);
    }
}
