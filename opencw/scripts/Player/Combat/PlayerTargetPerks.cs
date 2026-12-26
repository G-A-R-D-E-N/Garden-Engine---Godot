using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = global::Radicle.Interop.FormKey;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal static class PlayerTargetPerks
{
    public static IConditionFacts? Facts(string targetKey)
    {
        if (ActorRegistry.Find(targetKey) is not { } actor || actor.Kind == ActorKind.Player || !GameLoader.TryParseKey(actor.NpcKey, out var npc)) return null;
        var state = GodotObject.IsInstanceValid(actor.Node) ? ActorCombat.Of(actor.Node)?.State : null;
        return PlayRecordAccess.TryReadRecords(records => Read(records, actor, npc, state), out var facts,
            ex => GD.PushWarning($"PlayerTargetPerks.Facts record read failed: {ex.Message}"))
            ? facts
            : null;
    }

    private static IConditionFacts Read(RecordSource records, ActorIdentity actor, FormKey npc, ActorState? state)
    {
        var known = RadicleNpcRecords.For(records).FactsOf(npc);
        var factions = known.Factions is { } own ? ActorFactions.Current.Merge(actor.RefKey, own) : null;
        int? sex = records.Winner(npc) is { } record ? records.Environment.NpcVisual(record, 1, 0).Female ? 1 : 0 : null;
        var facts = new ActorFacts(npc, known.Race, factions, known.Keywords, state?.ResolvedLevel, state?.IsDead, Sex: sex);
        double? health = state is { Health: { } current, MaxHealth: { } max } && max > 0 ? current / max : null;
        return new HitTargetFacts(new ActorConditionFacts(facts, EngineLiveState.Store), health, new RadicleRecordReader(records).NpcPerks(actor.NpcKey));
    }

    private sealed class HitTargetFacts(ActorConditionFacts actor, double? health, IReadOnlyList<HeldPerk>? perks) : IConditionFacts
    {
        public double? Level => actor.Level;
        public bool? HasPerk(FormKey perk) => perks?.Any(held => held.Perk.Equals(perk));
        public bool? HasKeyword(FormKey keyword) => actor.HasKeyword(keyword);
        public bool? InFaction(FormKey faction) => actor.InFaction(faction);
        public int? FactionRank(FormKey faction) => actor.FactionRank(faction);
        public bool? IsId(FormKey form) => actor.IsId(form);
        public bool? IsRace(FormKey race) => actor.IsRace(race);
        public int? Sex => actor.Sex;
        public bool? IsDead => actor.IsDead;
        public double? HealthFraction => health;
        public double? Global(FormKey global) => actor.Global(global);
        public IQuestState? Quests => actor.Quests;
    }
}
