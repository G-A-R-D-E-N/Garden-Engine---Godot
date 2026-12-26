using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed record AbilityEffect(ActiveBuff Buff, IReadOnlyList<RecordCondition> EffectRows, IReadOnlyList<RecordCondition> MagicRows, bool Listed);

public sealed record NonAvAbilityEffect(string SpellId, string EffectId, MagicEffectKind Archetype, double Magnitude, IReadOnlyList<RecordCondition> EffectRows, IReadOnlyList<RecordCondition> MagicRows, bool Listed);

public sealed record PerkQuestStageEffect(string QuestId, ushort Stage);

public static class PerkQuestStageEffects
{
    public static IReadOnlyList<PerkQuestStageEffect> Read(IRecordReader reader, string perkId, int rank)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(perkId) || rank <= 0) return [];
        var (targetId, localRank) = ResolveRankTarget(reader, perkId, rank);
        var rows = reader.PerkQuestStages(targetId, localRank);
        if (rows.Count == 0) return [];
        return rows.Select(r => new PerkQuestStageEffect(r.QuestId, r.Stage)).ToArray();
    }

    public static (string PerkId, int LocalRank) ResolveRankTarget(IRecordReader reader, string perkId, int rank)
    {
        var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var step = perkId;
        for (var i = 0; i < rank - 1 && walked.Add(step); i++)
        {
            var next = RecordKey.TryParse(reader.Scalar(step, "PERK\\NextPerk"), out var plugin, out var local) && local != 0
                ? RecordKey.Format(plugin, local) : null;
            if (next is null) return (step, rank - i);
            step = next;
        }
        return (step, 1);
    }

    public static void ApplyOnAdd(IRecordReader reader, string perkId, int rank, Action<string, int> setQuestStage)
    {
        ArgumentNullException.ThrowIfNull(setQuestStage);
        foreach (var entry in Read(reader, perkId, rank))
            setQuestStage(entry.QuestId, entry.Stage);
    }
}

public sealed record AbilityEffects(IReadOnlyList<AbilityEffect> Effects, IReadOnlyDictionary<string, int> Held)
{
    public IReadOnlyList<NonAvAbilityEffect> NonAvEffects { get; init; } = [];

    public bool Conditional =>
        Effects.Any(effect => effect.EffectRows.Count > 0 || effect.MagicRows.Count > 0)
        || NonAvEffects.Any(effect => effect.EffectRows.Count > 0 || effect.MagicRows.Count > 0);

    public IReadOnlyList<ActiveBuff> Passing(Func<AbilityEffect, IReadOnlyList<RecordCondition>, bool> holds) => Effects
        .Where(effect => (effect.EffectRows.Count == 0 || holds(effect, effect.EffectRows)) && (effect.MagicRows.Count == 0 || holds(effect, effect.MagicRows)))
        .Select(effect => effect.Buff)
        .ToArray();

    public IReadOnlyList<NonAvAbilityEffect> PassingNonAv(Func<NonAvAbilityEffect, IReadOnlyList<RecordCondition>, bool> holds) => NonAvEffects
        .Where(effect => (effect.EffectRows.Count == 0 || holds(effect, effect.EffectRows)) && (effect.MagicRows.Count == 0 || holds(effect, effect.MagicRows)))
        .ToArray();
}

public static class PerkAbilities
{
    public static IReadOnlyList<ActiveBuff> Read(IRecordReader reader, IReadOnlyDictionary<string, int> ranks, IRecipeFacts facts,
        IReadOnlyList<string>? listed = null, IRecordReader? listedReader = null, IRecipeFacts? listedFacts = null)
    {
        var found = Find(reader, ranks, listed, listedReader);
        var perkFacts = new HeldPerkFacts(facts, found.Held);
        var sourceFacts = new HeldPerkFacts(listedFacts ?? facts, found.Held);
        return found.Passing((effect, rows) => RecipeConditionGate.Passes(rows.ToArray(), effect.Listed ? sourceFacts : perkFacts));
    }

    public static AbilityEffects Find(IRecordReader reader, IReadOnlyDictionary<string, int> ranks, IReadOnlyList<string>? listed = null,
        IRecordReader? listedReader = null)
    {
        var held = Held(reader, ranks);
        var magic = new RecordMagicEffects(reader);
        var effects = new List<AbilityEffect>();
        var nonAv = new List<NonAvAbilityEffect>();
        var granted = held.SelectMany(perk => reader.PerkRankSpells(perk.Key, perk.Value)).ToList();
        foreach (var spell in granted) Grant(effects, nonAv, reader, magic, spell, false);
        var source = listedReader ?? reader;
        var sourceMagic = new RecordMagicEffects(source);
        var ability = source.SchemaValue("SPEL", "SPEL\\Type", "Ability");
        var own = (listed ?? []).Where(spell => long.TryParse(source.Scalar(spell, "SPEL\\Type"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var type) && type == ability);
        foreach (var spell in own.Except(granted, StringComparer.OrdinalIgnoreCase)) Grant(effects, nonAv, source, sourceMagic, spell, true);
        return new AbilityEffects(effects, held) { NonAvEffects = nonAv };
    }

    public static IReadOnlyList<string> ListedSpells(IRecordReader reader, string npc)
    {
        string? Owner(NpcTemplateSlot slot) =>
            reader.NpcTemplateSource(npc, slot) is { Reason: NpcTemplateReason.Own or NpcTemplateReason.TemplateNpc } found ? found.SourceKey : null;
        var race = Owner(NpcTemplateSlot.Traits) is { } traits ? NpcRecordRows.Race(reader, traits) : null;
        return new[] { Owner(NpcTemplateSlot.SpellList), race }
            .SelectMany(id => id is null ? [] : reader.FormLinks(id, "SPLO"))
            .ToArray();
    }

    private static void Grant(List<AbilityEffect> granted, List<NonAvAbilityEffect> nonAv, IRecordReader reader, RecordMagicEffects magic, string spell, bool listed)
    {
        var failures = reader.FailureCount;
        var start = granted.Count;
        var nonAvStart = nonAv.Count;
        if (reader.SpellEffects(spell) is not { } effects) return;
        for (var i = 0; i < effects.Count; i++)
        {
            if (magic.Of(effects[i].EffectId) is not { } info) continue;
            IReadOnlyList<RecordCondition> shared = info.Conditions == 0 ? [] : reader.Conditions(effects[i].EffectId) ?? [];
            if (info.Conditions > 0 && shared.Count == 0) continue;
            var effectRows = reader.SpellEffectConditions(spell, i);
            if (info.ActorValueName is { } actorValue
                && info.Archetype is MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify)
            {
                var sign = (info.Flags & VitalsEffects.DetrimentalFlag) != 0 ? -1 : 1;
                var buff = new ActiveBuff(actorValue, sign * effects[i].Magnitude, double.PositiveInfinity, "ability:" + spell, effects[i].EffectId);
                granted.Add(new AbilityEffect(buff, effectRows, shared, listed));
            }
            else
            {
                nonAv.Add(new NonAvAbilityEffect(spell, effects[i].EffectId, info.Archetype, effects[i].Magnitude, effectRows, shared, listed));
            }
        }
        if (reader.FailureCount > failures)
        {
            granted.RemoveRange(start, granted.Count - start);
            nonAv.RemoveRange(nonAvStart, nonAv.Count - nonAvStart);
        }
    }

    private static Dictionary<string, int> Held(IRecordReader reader, IReadOnlyDictionary<string, int> ranks)
    {
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, rank) in ranks)
        {
            var walked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var step = root;
            for (var i = 0; i < rank && step is not null && walked.Add(step); i++)
            {
                var next = RecordKey.TryParse(reader.Scalar(step, "PERK\\NextPerk"), out var plugin, out var local) && local != 0
                    ? RecordKey.Format(plugin, local) : null;
                held[step] = Math.Max(held.GetValueOrDefault(step), next is null ? rank - i : 1);
                step = next;
            }
        }
        return held;
    }
}
