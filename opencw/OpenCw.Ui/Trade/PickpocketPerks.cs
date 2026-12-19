namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;

public static class PickpocketPerks
{
    public const byte ModPickpocketChance = 0x38;
    public const byte AddValue = 2;

    public static Func<float, float>? Modifier(IBarterPerkSource? source)
    {
        if (source is null) return null;
        float? best = null;
        foreach (var held in source.Held(BarterActor.Player))
        {
            if (PerHeld(source, held) is { } value)
                best = best is { } current ? Math.Max(current, value) : value;
        }
        if (best is not { } add) return null;
        return chance => chance + add;
    }

    private static float? PerHeld(IBarterPerkSource source, HeldPerk held)
    {
        var evaluator = new OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator(
            _ => [held],
            perk => source.EntryPoints(perk) is { } record
                ? record with { Effects = record.Effects.Where(effect => effect.Function == AddValue).ToArray() }
                : null,
            (subject, conditions) => source.Facts(BarterActor.Player) is not { } facts
                ? true
                : RecipeConditionGate.Verdict(conditions.Select(RecordCondition.From).ToArray(), facts, RecipeConditionGate.RunOnSubject) switch
                {
                    CtdaVerdict.True => true,
                    CtdaVerdict.False => false,
                    _ => true,
                });
        var result = evaluator.Apply(ModPickpocketChance, "Player", 0.0);
        return result.Applied > 0 && double.IsFinite(result.Value) ? (float)result.Value : null;
    }
}
}
