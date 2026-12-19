using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth.Services.Ui.Character;

public static class PerkAbilities
{
    public static IReadOnlyList<ActiveBuff> Read(IRecordReader reader, IReadOnlyDictionary<string, int> ranks, IRecipeFacts facts)
    {
        var held = Held(reader, ranks);
        var perkFacts = new HeldPerkFacts(facts, held);
        var magic = new RecordMagicEffects(reader);
        var buffs = new List<ActiveBuff>();
        foreach (var spell in held.SelectMany(perk => reader.PerkRankSpells(perk.Key, perk.Value)))
        {
            if (reader.SpellEffects(spell) is not { } effects) continue;
            for (var i = 0; i < effects.Count; i++)
            {
                if (magic.Of(effects[i].EffectId) is not { Conditions: 0, ActorValueName: { } actorValue } info
                    || info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify)
                    || !Passes(reader.SpellEffectConditions(spell, i), perkFacts)) continue;
                var sign = (info.Flags & VitalsEffects.DetrimentalFlag) != 0 ? -1 : 1;
                buffs.Add(new ActiveBuff(actorValue, sign * effects[i].Magnitude, double.PositiveInfinity, "ability:" + spell, effects[i].EffectId));
            }
        }
        return buffs;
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

    private static bool Passes(IReadOnlyList<RecordCondition> conditions, IRecipeFacts facts) =>
        conditions.Count == 0 || RecipeConditionGate.Passes(conditions.ToArray(), facts);
}
