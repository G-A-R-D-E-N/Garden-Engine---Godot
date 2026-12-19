using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public static class RaceMovementSpeeds
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Radicle.Interop.FormKey, (float Walk, float Run)?> RaceCache = new();
    private static RecordSource? _cacheOwner;

    public static (float Walk, float Run)? SpeedsOf(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        string text = puppet.HasMeta(NpcPuppetMeta.ResolvedMeta) ? ReadMeta(puppet, NpcPuppetMeta.ResolvedMeta) : ReadMeta(puppet, NpcPuppetMeta.BaseKeyMeta);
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
                if (records.Winner(npc) is not { } actor || ReadLinkSubrecord(records, actor, "RNAM") is not { } raceKey) return null;
                return RaceCache.GetOrAdd(raceKey, key =>
                {
                    if (records.Winner(key) is not { } race
                        || ReadLinkSubrecord(records, race, "WKMV") is not { } moveKey
                        || records.Winner(moveKey) is not { } movement)
                        return null;
                    return Pair(records.GetField(movement, MovementTypeSpeeds.ForwardWalk), records.GetField(movement, MovementTypeSpeeds.ForwardRun));
                });
            }, out var speeds) ? speeds : null;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[NpcSpawn] race movement speeds unavailable for {text}: {ex.Message}");
            return null;
        }
    }

    private static Radicle.Interop.FormKey? ReadLinkSubrecord(RecordSource records, Radicle.Interop.Record record, string signature)
    {
        foreach (var sub in records.ReadPayload(record).Subrecords)
        {
            if (sub.Signature != signature || sub.Bytes.Length < 4) continue;
            uint raw = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(sub.Bytes);
            return raw == 0 ? null : records.Environment.ResolveFormId(record, raw);
        }
        return null;
    }

    public static (float Walk, float Run)? Pair(string? walkText, string? runText) =>
        RaceMovementSpeedPairs.Pair(walkText, runText);

    private static string ReadMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }
}
