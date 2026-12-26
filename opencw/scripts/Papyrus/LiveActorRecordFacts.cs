using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Papyrus.Natives;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal sealed class LiveActorRecordFacts : IActorRecordFacts
{
    private const int RaceChildBit = 2;

    public bool TryLevelOf(string actorKey, out int level)
    {
        level = 0;
        if (ActorRegistry.Find(actorKey) is not { } actor) return false;
        if (actor.Kind == ActorKind.Player)
        {
            level = PlayerLevelSource.Current;
            return true;
        }
        if (ActorCombat.Of(actor.Node)?.State.ResolvedLevel is not { } resolved) return false;
        level = resolved;
        return true;
    }

    public bool TryLeveledBaseOf(string actorKey, out string? baseKey)
    {
        baseKey = ActorRegistry.Find(actorKey) is { Kind: ActorKind.Npc } actor ? actor.NpcKey : null;
        return baseKey is not null;
    }

    public bool TryRaceOf(string key, out string? race)
    {
        string? found = null;
        var read = Read(key, (records, npc) => found = RadicleNpcRecords.For(records).FactsOf(npc).Race is { } raceKey ? RecordKey.Format(raceKey) : null);
        race = found;
        return read;
    }

    public bool TrySexOf(string baseKey, out int sex)
    {
        var value = 0;
        var read = Read(baseKey, (records, npc) =>
        {
            var npcs = RadicleNpcRecords.For(records);
            var template = npcs.TemplateFlags(npc) ?? uint.MaxValue;
            RadicleKey? owner = (template & NpcTemplates.TraitsFlag) == 0 ? npc : npcs.TemplateSource(npc, NpcTemplateSlot.Traits);
            if (owner is not { } traits || records.Winner(traits) is not { } record) throw new InvalidOperationException("the traits template has no owner");
            value = ActorSpawnRules.SexOf(records.Environment.NpcGameplay(record).ConfigurationFlags);
        });
        sex = value;
        return read;
    }

    public bool TryIsChild(string actorKey, out bool child)
    {
        var value = false;
        var read = Read(actorKey, (records, npc) =>
        {
            if (RadicleNpcRecords.For(records).FactsOf(npc).Race is not { } race || RaceView.Of(records, race)?.Flags is not { } flags)
                throw new InvalidOperationException("the race flags are unreadable");
            value = (flags & 1u << RaceChildBit) != 0;
        });
        child = value;
        return read;
    }

    public static bool ListsSpell(string actorKey, string spellKey)
    {
        var listed = false;
        PlayRecordAccess.TryReadRecords(records =>
        {
            var player = ActorRegistry.Find(actorKey) is { Kind: ActorKind.Player };
            if ((player ? PlayerOwnership.PlayerBaseKey(records) : NpcOf(records, actorKey)) is not { } npc) return;
            var npcs = RadicleNpcRecords.For(records);
            var root = ActorTemplateChoices.Current.Root(npc.ToString(), actorKey, NpcTemplateSlot.SpellList);
            var owner = npcs.TemplateSource(GameLoader.TryParseKey(root, out RadicleKey from) ? from : npc, NpcTemplateSlot.SpellList);
            var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"LiveActorRecordFacts spell list decode failed: {ex.Message}") };
            listed = new[] { owner, npcs.FactsOf(npc).Race }.Any(key => key is { } form
                && reader.FormLinks(RecordKey.Format(form), "SPLO").Contains(spellKey, StringComparer.OrdinalIgnoreCase));
        }, ex => GD.PushWarning($"LiveActorRecordFacts spell list read failed: {ex.Message}"));
        return listed;
    }

    private static bool Read(string key, Action<RecordSource, RadicleKey> read)
    {
        var answered = false;
        var ok = PlayRecordAccess.TryReadRecords(records =>
        {
            if (NpcOf(records, key) is not { } npc || npc.Equals(PlayerOwnership.PlayerBaseKey(records))) return;
            read(records, npc);
            answered = true;
        }, ex => GD.PushWarning($"LiveActorRecordFacts record read failed: {ex.Message}"));
        return ok && answered;
    }

    internal static RadicleKey? NpcOf(RecordSource records, string key)
    {
        if (ActorRegistry.Find(key) is { Kind: ActorKind.Player }) return null;
        if (ActorRegistry.Find(key) is { Kind: ActorKind.Npc } actor)
            return GameLoader.TryParseKey(actor.NpcKey, out RadicleKey live) && IsNpc(records, live) ? live : null;
        if (!GameLoader.TryParseKey(key, out RadicleKey parsed) || records.Winner(parsed) is not { } record) return null;
        if (records.Info(record).Signature == "NPC_") return parsed;
        return records.Environment.PlacedReference(record).Base is { } basis && IsNpc(records, basis) ? basis : null;
    }

    private static bool IsNpc(RecordSource records, RadicleKey key) =>
        records.Winner(key) is { } record && records.Info(record).Signature == "NPC_";
}
