using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public static class RaceMovementSpeeds
{
    private const string RacePath = "NPC_\\Race";
    private const string MovementPath = "RACE\\BaseMovementDefaults";

    public static (float Walk, float Run)? SpeedsOf(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        string text = puppet.HasMeta(NpcPuppetMeta.ResolvedMeta) ? ReadMeta(puppet, NpcPuppetMeta.ResolvedMeta) : ReadMeta(puppet, NpcPuppetMeta.BaseKeyMeta);
        if (!GameLoader.TryParseKey(text, out var npc)) return null;
        try
        {
            return PlayRecordAccess.TryReadRecords(records =>
            {
                if (records.Winner(npc) is not { } actor || records.Link(actor, RacePath) is not { } race) return null;
                if (records.Link(race, MovementPath) is not { } movement) return null;
                return Pair(records.GetField(movement, MovementTypeSpeeds.ForwardWalk), records.GetField(movement, MovementTypeSpeeds.ForwardRun));
            }, out var speeds) ? speeds : null;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[NpcSpawn] race movement speeds unavailable for {text}: {ex.Message}");
            return null;
        }
    }

    public static (float Walk, float Run)? Pair(string? walkText, string? runText) =>
        RaceMovementSpeedPairs.Pair(walkText, runText);

    private static string ReadMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }
}
