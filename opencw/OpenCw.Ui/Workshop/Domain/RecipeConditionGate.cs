using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Conditions;
using CtdaRule = global::OpenCommonwealth.Services.Conditions.CtdaRule;

namespace OpenCommonwealth.Services.Ui.Workbench;

public static class RecipeConditionGate
{
    private const byte FlagsNeedingMoreContext = 0x02 | 0x08 | 0x10;
    public const uint RunOnSubject = 0;
    public const uint RunOnTarget = 1;
    private const uint RunOnReference = 2;
    private const uint PlayerReference = OpenCommonwealth.Services.Interaction.PlayerIdentity.PlayerRefId;

    private static readonly CtdaInput Unknown = CtdaEvaluator.Unknown;
    private static readonly ushort? GetItemCount = RadicleConditionIds.Id("GetItemCount");
    private static readonly ushort? HasPerk = RadicleConditionIds.Id("HasPerk");
    private static readonly ushort? GetLevel = RadicleConditionIds.Id("GetLevel");
    private static readonly ushort? HasKeyword = RadicleConditionIds.Id("HasKeyword");
    private static readonly ushort? GetGlobalValue = RadicleConditionIds.Id("GetGlobalValue");
    private static readonly ushort? GetInFaction = RadicleConditionIds.Id("GetInFaction");
    private static readonly ushort? GetIsID = RadicleConditionIds.Id("GetIsID");

    // Invariant: unevaluable never passes. See docs/code-notes/workshop-recipes.md.
    public static bool Passes(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts) =>
        Evaluate(conditions, facts) == CtdaVerdict.True;

    // Precondition: a null condition list is unevaluable, never true.
    public static CtdaVerdict Evaluate(IReadOnlyList<RecordCondition>? conditions, IRecipeFacts? facts) =>
        conditions is null ? CtdaVerdict.Unevaluable : Verdict(conditions, facts, RunOnSubject);

    public static CtdaVerdict Verdict(IReadOnlyList<RecordCondition> conditions, IRecipeFacts? facts, uint playerRunOn, Func<RecordCondition, double?>? world = null)
    {
        if (conditions.Count == 0) return CtdaVerdict.True;
        if (facts is null) return CtdaVerdict.Unevaluable;
        var rules = conditions.Select(c => new CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference)).ToArray();
        var values = conditions.Select((c, i) => world?.Invoke(c) is { } known
            ? CtdaEvaluator.Input(rules[i], known, () => c.Global is { } comparison ? facts.Global(comparison) : null)
            : Value(c, facts, playerRunOn)).ToArray();
        try
        {
            return CtdaEvaluator.Evaluate(rules, values).Verdict;
        }
        catch (Exception ex) when (RadicleRecordFailures.IsRadicleFailure(ex))
        {
            return CtdaVerdict.Unevaluable;
        }
    }

    private static CtdaInput Value(RecordCondition c, IRecipeFacts facts, uint playerRunOn)
    {
        var row = c.Row;
        var onPlayer = row.RunOn == playerRunOn || (row.RunOn == RunOnReference && row.Reference == PlayerReference);
        if (!onPlayer || (row.FlagsByte & FlagsNeedingMoreContext) != 0) return Unknown;
        var function = row.Function;
        double? value = null;
        if (function == GetLevel) value = facts.Level;
        else if (function == HasPerk) value = c.Param1 is { } perk ? Bool(facts.HasPerk(perk)) : null;
        else if (function == HasKeyword) value = c.Param1 is { } keyword ? Bool(facts.HasKeyword(keyword)) : null;
        else if (function == GetItemCount) value = c.Param1 is { } item ? facts.ItemCount(item) : null;
        else if (function == GetGlobalValue) value = c.Param1 is { } global ? facts.Global(global) : null;
        else if (function == GetInFaction) value = c.Param1 is { } faction ? Bool(facts.InFaction(faction)) : null;
        else if (function == GetIsID) value = c.Param1 is { } form ? Bool(facts.IsId(form)) : null;
        var rule = new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
        return CtdaEvaluator.Input(rule, value, () => c.Global is { } comparison ? facts.Global(comparison) : null);
    }

    private static double? Bool(bool? value) => value is { } v ? (v ? 1.0 : 0.0) : null;

}
