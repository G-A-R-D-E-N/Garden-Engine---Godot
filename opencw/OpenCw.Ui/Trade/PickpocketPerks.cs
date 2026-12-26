namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;

public static class PickpocketPerks
{
    public const byte ModPickpocketChance = PerkEntryPointEvaluator.ModPickpocketChance;
    public const byte CanPickpocketEquippedItem = PerkEntryPointEvaluator.CanPickpocketEquippedItem;
    public const byte CanPlantExplosiveEntryPoint = PerkEntryPointEvaluator.CanPlantExplosive;
    public const byte AddValue = PerkEntryPointEvaluator.AddValue;

    public static Func<float, float>? Modifier(IBarterPerkSource? source) =>
        Modifier(source, null, null, null);

    public static Func<float, float>? Modifier(
        IBarterPerkSource? source,
        IConditionFacts? targetFacts,
        IConditionFacts? itemFacts = null,
        Func<string, string, double?>? actorValue = null)
    {
        if (source is null) return null;
        var held = source.Held(BarterActor.Player);
        if (held.Count == 0) return null;
        var evaluator = Evaluator(source, held, targetFacts, itemFacts, actorValue, allowUnknownPlayer: true);
        return chance => ApplyChance(evaluator, chance);
    }

    public static Func<string, float, float>? ModifierForItem(
        IBarterPerkSource? source,
        IConditionFacts? targetFacts = null,
        Func<string, IConditionFacts?>? itemFacts = null,
        Func<string, string, double?>? actorValue = null)
    {
        if (source is null) return null;
        var held = source.Held(BarterActor.Player);
        if (held.Count == 0) return null;
        return (itemId, chance) =>
        {
            var evaluator = Evaluator(source, held, targetFacts, itemFacts?.Invoke(itemId), actorValue, allowUnknownPlayer: true);
            return ApplyChance(evaluator, chance);
        };
    }

    public static bool CanPickpocketEquipped(
        IBarterPerkSource? source,
        IConditionFacts? targetFacts = null,
        IConditionFacts? itemFacts = null,
        Func<string, string, double?>? actorValue = null)
    {
        if (source is null) return false;
        var held = source.Held(BarterActor.Player);
        if (held.Count == 0) return false;
        var result = Evaluator(source, held, targetFacts, itemFacts, actorValue, allowUnknownPlayer: false)
            .Apply(CanPickpocketEquippedItem, "Player", 0.0, "Target");
        return result.Applied > 0 && double.IsFinite(result.Value) && result.Value != 0.0;
    }

    public static bool CanPlantExplosive(
        IBarterPerkSource? source,
        IConditionFacts? targetFacts = null,
        Func<string, string, double?>? actorValue = null)
    {
        if (source is null) return false;
        var held = source.Held(BarterActor.Player);
        if (held.Count == 0) return false;
        var result = Evaluator(source, held, targetFacts, null, actorValue, allowUnknownPlayer: false)
            .Apply(CanPlantExplosiveEntryPoint, "Player", 0.0, "Target");
        return result.Applied > 0 && double.IsFinite(result.Value) && result.Value != 0.0;
    }

    private static float ApplyChance(PerkEntryPointEvaluator evaluator, float chance)
    {
        var result = evaluator.Apply(ModPickpocketChance, "Player", chance, "Target");
        return result.Applied > 0 && double.IsFinite(result.Value) ? (float)result.Value : chance;
    }

    private static PerkEntryPointEvaluator Evaluator(
        IBarterPerkSource source,
        IReadOnlyList<HeldPerk> held,
        IConditionFacts? targetFacts,
        IConditionFacts? itemFacts,
        Func<string, string, double?>? actorValue,
        bool allowUnknownPlayer)
    {
        var evaluator = new PerkEntryPointEvaluator(
            _ => held,
            perk => source.EntryPoints(perk),
            (subject, conditions) => EvalOwnerOrTarget(source, subject, conditions, allowUnknownPlayer),
            actorValue);
        if (targetFacts is not null)
            evaluator.OtherFacts = _ => targetFacts;
        if (itemFacts is not null)
            evaluator.WeaponFacts = () => itemFacts;
        return evaluator;
    }

    private static bool? EvalOwnerOrTarget(IBarterPerkSource source, string subject, IReadOnlyList<RecipeCondition> conditions, bool allowUnknownPlayer)
    {
        var actor = string.Equals(subject, "Player", StringComparison.Ordinal) ? BarterActor.Player : BarterActor.Vendor;
        if (source.Facts(actor) is not { } facts) return allowUnknownPlayer && actor == BarterActor.Player ? true : null;
        var verdict = RecipeConditionGate.Verdict(conditions.Select(RecordCondition.From).ToArray(), facts, RecipeConditionGate.RunOnSubject);
        if (verdict == CtdaVerdict.False) return false;
        if (verdict == CtdaVerdict.True) return true;
        return allowUnknownPlayer && actor == BarterActor.Player ? true : null;
    }
}
}
