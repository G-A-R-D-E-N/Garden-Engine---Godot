using Godot;

namespace OpenCommonwealth;

internal static class CombatThreat
{
    public static bool PlayerTargeted()
    {
        foreach (var npc in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(npc.Node)
                && npc.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { Brain: { Engaged: true, Target: { } target } }
                && ActorRegistry.Find(target)?.Kind == ActorKind.Player)
                return true;
        return false;
    }
}
