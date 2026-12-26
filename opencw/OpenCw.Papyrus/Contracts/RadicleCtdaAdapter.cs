using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Conditions;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus;

public static class RadicleCtdaAdapter
{
    public static ConditionInput Unknown => ToRadicle(CtdaEvaluator.Unknown);

    public static ConditionInput Input(ConditionRule rule, double? value, Func<double?> comparisonGlobal) =>
        ToRadicle(CtdaEvaluator.Input(ToRule(rule), value, comparisonGlobal));

    public static ConditionInput InputResolved(ConditionRule rule, double? value, Func<double?> comparisonGlobal) =>
        ToRadicle(CtdaEvaluator.InputResolved(ToRule(rule), value, comparisonGlobal));

    public static ConditionInput Input(ConditionRule rule, IEngineServices services, IReadOnlyList<EngineValue> arguments, Func<double?> comparisonGlobal) =>
        ToRadicle(CtdaEvaluator.Input(ToRule(rule), id => ConditionFunctions.Info(id)?.Name, services, arguments, comparisonGlobal));

    public static ConditionInput Input(
        ConditionRule rule,
        int dataId,
        IEngineServices services,
        EngineValue param0,
        EngineValue param1,
        CtdaParamMeta meta,
        CtdaContext context,
        Func<double?> comparisonGlobal) =>
        ToRadicle(CtdaEvaluator.Input(ToRule(rule), dataId, id => ConditionFunctions.Info(id)?.Name, services, param0, param1, meta, context, comparisonGlobal));

    public static ConditionInput Input(
        ConditionRule rule,
        int dataId,
        EngineValue param0,
        EngineValue param1,
        CtdaParamMeta meta,
        CtdaContext context,
        Func<CtdaResolvedCheck, double?> evaluate,
        Func<double?> comparisonGlobal) =>
        ToRadicle(CtdaEvaluator.Input(ToRule(rule), dataId, param0, param1, meta, context, evaluate, comparisonGlobal));

    public static ConditionOutcome Evaluate(IReadOnlyList<ConditionRule> rules, IReadOnlyList<ConditionInput> values)
    {
        var outcome = CtdaEvaluator.Evaluate(rules.Select(ToRule).ToArray(), values.Select(ToInput).ToArray());
        return new ConditionOutcome((RuleVerdict)outcome.Verdict, outcome.FirstUnevaluableRow, outcome.FirstUnevaluableFunction, outcome.RowsEvaluated);
    }

    private static CtdaRule ToRule(ConditionRule rule) => new(rule.FlagsByte, rule.ComparisonRaw, rule.Function, rule.RunOn, rule.Reference);
    public static CtdaInput ToInput(ConditionInput input) => new(input.Known, input.Value, input.GlobalKnown, input.GlobalValue, input.ResolvedRunOn, input.ResolvedReference);
    internal static ConditionInput ToRadicle(CtdaInput input) => new(input.Known, input.Value, input.GlobalKnown, input.GlobalValue, input.ResolvedRunOn, input.ResolvedReference);

    public static PackageChoice SelectPackage(IReadOnlyList<PackageCandidateInput> candidates, ScheduleClockTime clock)
    {
        var reasons = new CandidateOutcome[candidates.Count];
        Array.Fill(reasons, CandidateOutcome.NotReached);
        for (int i = 0; i < candidates.Count; i++)
        {
            var window = PackageRules.ScheduleWindow(candidates[i].Schedule, clock);
            if (!window.Evaluable)
            {
                reasons[i] = CandidateOutcome.ScheduleUnevaluable;
                return new PackageChoice(SelectionState.Undecided, -1, i, reasons);
            }
            if (!window.InWindow)
            {
                reasons[i] = CandidateOutcome.ScheduleOutsideWindow;
                continue;
            }
            var verdict = Evaluate(candidates[i].Conditions, candidates[i].Values).Verdict;
            if (verdict == RuleVerdict.Unevaluable)
            {
                reasons[i] = CandidateOutcome.ConditionUnevaluable;
                return new PackageChoice(SelectionState.Undecided, -1, i, reasons);
            }
            if (verdict == RuleVerdict.False)
            {
                reasons[i] = CandidateOutcome.ConditionFalse;
                continue;
            }
            reasons[i] = CandidateOutcome.Selected;
            return new PackageChoice(SelectionState.Selected, i, -1, reasons);
        }
        return new PackageChoice(SelectionState.NoneEligible, -1, -1, reasons);
    }
 }
