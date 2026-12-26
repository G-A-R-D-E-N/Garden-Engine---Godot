using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public static class RaceMovementSpeeds
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Radicle.Interop.FormKey, (float Walk, float Run, float? Sprint)?> RaceCache = new();
    private static RecordSource? _cacheOwner;
    private const string RacePath = "NPC_\\Race";
    private const string DefaultMovementPath = "RACE\\BaseMovementDefaultsDefault";

    public static (float Walk, float Run)? SpeedsOf(Node3D puppet) =>
        AllSpeedsOf(puppet) is { } speeds ? (speeds.Walk, speeds.Run) : null;

    public static (float Walk, float Run)? SpeedsOf(string text) =>
        AllSpeedsOf(text) is { } speeds ? (speeds.Walk, speeds.Run) : null;

    public static (float Walk, float Run, float? Sprint)? AllSpeedsOf(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        return AllSpeedsOf(puppet.HasMeta(NpcPuppetMeta.ResolvedMeta) ? ReadMeta(puppet, NpcPuppetMeta.ResolvedMeta) : ReadMeta(puppet, NpcPuppetMeta.BaseKeyMeta));
    }

    public static (float Walk, float Run, float? Sprint)? AllSpeedsOf(string text)
    {
        if (!GameLoader.TryParseKey(text, out var npc)) return null;
        try
        {
            return PlayRecordAccess.TryReadRecords(records =>
            {
                if (!ReferenceEquals(_cacheOwner, records))
                {
                    RaceCache.Clear();
                    _cacheOwner = records;
                }
                if (records.Winner(npc) is not { } actor || records.LinkKey(actor, RacePath) is not { } raceKey) return null;
                return RaceCache.GetOrAdd(raceKey, key =>
                {
                    if (records.Winner(key) is not { } race
                        || records.Link(race, DefaultMovementPath) is not { } movement)
                        return null;
                    return RaceMovementSpeedPairs.All(
                        records.GetField(movement, MovementTypeSpeeds.ForwardWalk),
                        records.GetField(movement, MovementTypeSpeeds.ForwardRun),
                        records.GetField(movement, MovementTypeSpeeds.ForwardSprint));
                });
            }, out var speeds, ex => GD.PushWarning($"[NpcSpawn] race movement speeds unavailable for {text}: {ex.Message}")) ? speeds : null;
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
