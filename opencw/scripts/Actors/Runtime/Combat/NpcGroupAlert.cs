using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth;

internal static class NpcGroupAlert
{
    public static void Raise(ActorIdentity source, string? targetKey)
    {
        if (targetKey is null || ActorRegistry.Find(targetKey) is not { } target) return;
        foreach (var helper in ActorRegistry.Npcs())
        {
            if (helper.RefKey == source.RefKey || helper.RefKey == target.RefKey) continue;
            if (!ActorDetection.IsActive(ActorCombat.Of(helper.Node), helper.Node)) continue;
            if (helper.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection) continue;
            if (IsFighting(helper.Node, detection)) continue;
            var relations = detection.Relations ?? ActorRelations.Source;
            var toSource = relations.Between(helper, source);
            if (toSource is not (ActorRelation.Ally or ActorRelation.Friend) || !InSight(helper.Node, detection, source.Node)) continue;
            if (NpcGroupAlertRules.Joins(
                    ServicesNpcCombatRuntimePort.ReadAssistance(helper.NpcKey) ?? 0,
                    toSource == ActorRelation.Ally,
                    toSource == ActorRelation.Friend,
                    relations.Between(helper, target) is ActorRelation.Ally or ActorRelation.Friend,
                    true))
                detection.Alert(target);
        }
    }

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
