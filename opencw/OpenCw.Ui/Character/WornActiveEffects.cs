using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

public sealed record WornEnchantment(string Enchantment, IReadOnlyList<ConsumableEffect> Effects);

public static class WornActiveEffects
{
    public const string SourcePrefix = "worn:";

    public static Func<string, IReadOnlyList<ConsumableEffect>?> Collect(IRecordReader reader,
        Func<string, IReadOnlyList<IReadOnlyList<RecordCondition>>?> conditionsOf, ConditionSubject subject, List<WornEnchantment> into) => enchantment =>
    {
        ConsumableEffect[] passing = ActiveSpellEffects.Passing(reader, enchantment, conditionsOf(enchantment), subject)?.Where(effect => !effect.Conditional).ToArray() ?? [];
        into.Add(new WornEnchantment(enchantment, passing));
        return passing;
    };

    public static void Sync(IRecordReader reader, ActiveMagicEffects active, string actor, IReadOnlyList<WornEnchantment> worn)
    {
        var wanted = new Dictionary<string, IReadOnlyList<ConsumableEffect>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < worn.Count; i++)
            if (worn[i].Effects.Count > 0)
                wanted[$"{SourcePrefix}{i}:{worn[i].Enchantment}"] = worn[i].Effects;
        var held = active.Capture()
            .Where(entry => string.Equals(entry.Target, actor, StringComparison.OrdinalIgnoreCase) && entry.Source.StartsWith(SourcePrefix, StringComparison.Ordinal))
            .ToLookup(entry => entry.Source, entry => entry.Effect, StringComparer.OrdinalIgnoreCase);
        foreach (var source in held)
            if (wanted.TryGetValue(source.Key, out var effects) && source.SequenceEqual(effects.Select(effect => effect.EffectId), StringComparer.OrdinalIgnoreCase))
                wanted.Remove(source.Key);
            else active.Dispel(actor, source.Key);
        foreach (var (source, effects) in wanted)
            foreach (var effect in effects)
            {
                var row = ActiveSpellEffects.Modifier(reader, new RecordSpellEffect(effect.EffectId, effect.Magnitude, int.MaxValue), actor);
                active.Apply(actor, source, row.Effect, row.ActorValue, row.Magnitude, row.DurationSeconds);
            }
    }
}
