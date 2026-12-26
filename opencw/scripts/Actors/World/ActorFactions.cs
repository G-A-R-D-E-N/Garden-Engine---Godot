using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

/* Requires: main thread; the base memberships come from the actor's NPC_ record through its Factions template owner, the saved overlay in ActorFactions.Current is applied on top, and an unreadable base answers null so the native is refused. */
internal sealed class RadicleActorFactions : IActorFactions
{
    public int? Rank(string actor, string faction)
    {
        if (ActorFactions.Current.Changed(actor, faction) is { } changed) return changed;
        return BaseOf(actor) is { } memberships ? ActorFactions.Current.Rank(actor, faction, memberships) : null;
    }

    public void SetRank(string actor, string faction, int rank) => ActorFactions.Current.SetRank(actor, faction, rank);

    public void Leave(string actor, string faction) => ActorFactions.Current.Leave(actor, faction);

    /* Requires: main thread. */
    public static IReadOnlyList<string> MemberFactions(string actor) =>
        ActorFactions.Current.Merge(actor, BaseOf(actor) ?? new Dictionary<RadicleKey, int>())
            .Where(pair => pair.Value >= 0).Select(pair => RecordKey.Format(pair.Key)).ToList();

    /* Requires: key is an NPC_ base key or an actor reference key; a placed reference whose base is a leveled actor, or a runtime-created reference, is answered through the NPC_ the live actor resolved to; anything else is null. */
    public static IReadOnlyDictionary<RadicleKey, int>? BaseOf(string key)
    {
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var direct = GameLoader.TryParseKey(key, out RadicleKey parsed) ? Resolve(records, parsed) : null;
            return direct ?? ViaRuntimeBase(records, key);
        }, out var found, ex => GD.PushWarning($"RadicleActorFactions.BaseOf record read failed: {ex.Message}")) ? found : null;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? Resolve(RecordSource records, RadicleKey key)
    {
        if (records.Winner(key) is not { } record) return null;
        if (records.Info(record).Signature == "NPC_") return OfNpc(records, key);
        return records.Environment.PlacedReference(record).Base is { } basis ? OfNpc(records, basis) : null;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? OfNpc(RecordSource records, RadicleKey npc)
    {
        if (records.Winner(npc) is not { } record || records.Info(record).Signature != "NPC_") return null;
        return RadicleNpcRecords.For(records).FactsOf(npc).Factions;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? ViaRuntimeBase(RecordSource records, string key)
    {
        if (ActorRegistry.Find(key)?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        var resolved = NpcPuppetMeta.BaseKeyOf(node);
        return GameLoader.TryParseKey(resolved, out RadicleKey npc) ? OfNpc(records, npc) : null;
    }
}
