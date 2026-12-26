using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth;

internal static class CombatThreat
{
    private static readonly NodePath CombatDriverPath = new(NpcCombatDriver.NodeName);

    private static (int Session, double? Update, double? Stop)? _musicTimes;

    public static double MusicPollSeconds(double fallback) =>
        MusicTimes().Update is { } seconds && seconds > 0 ? seconds : fallback;

    public static float MusicStopSeconds(float fallback) =>
        MusicTimes().Stop is { } seconds && seconds >= 0 ? (float)seconds : fallback;

    public static bool PlayerFought()
    {
        foreach (var npc in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(npc.Node)
                && npc.Node.GetNodeOrNull<NpcCombatDriver>(CombatDriverPath) is { Brain: { Phase: CombatPhase.Pursue or CombatPhase.Attack, Target: { } target } }
                && ActorRegistry.Find(target)?.Kind == ActorKind.Player)
                return true;
        return false;
    }

    private static (double? Update, double? Stop) MusicTimes()
    {
        if (!GameLoader.HasLoadOrder) return (null, null);
        if (_musicTimes is not { } known || known.Session != GameLoader.SessionId)
            _musicTimes = known = (GameLoader.SessionId, RadicleFormLookup.GameSettingFloat("fCombatMusicUpdateTime"), RadicleFormLookup.GameSettingFloat("fCombatMusicStopTime"));
        return (known.Update, known.Stop);
    }

    public static bool PlayerTargeted()
    {
        foreach (var npc in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(npc.Node)
                && npc.Node.GetNodeOrNull<NpcCombatDriver>(CombatDriverPath) is { Brain: { Engaged: true, Target: { } target } }
                && ActorRegistry.Find(target)?.Kind == ActorKind.Player)
                return true;
        return false;
    }

    // A forced engagement reaches the brain only on the driver's next tick.
    public static bool PlayerAboutToBeTargeted()
    {
        foreach (var npc in ActorRegistry.Npcs())
            if (GodotObject.IsInstanceValid(npc.Node)
                && npc.Node.GetNodeOrNull<NpcCombatDriver>(CombatDriverPath) is not null
                && npc.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { ForcedStartPending: true, ForcedTarget: { } target } detection
                && ActorDetection.IsActive(detection.Combat, npc.Node as Node3D)
                && ActorRegistry.Find(target)?.Kind == ActorKind.Player)
                return true;
        return false;
    }
}
