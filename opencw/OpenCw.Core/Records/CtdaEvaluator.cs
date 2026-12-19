using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Generated;

namespace OpenCommonwealth.Services.Conditions;

public enum CtdaVerdict { False, True, Unevaluable }

public readonly record struct CtdaRule(byte FlagsByte, uint ComparisonRaw, ushort Function, uint RunOn, uint Reference);
public readonly record struct CtdaInput(bool Known, double Value, bool GlobalKnown, double GlobalValue, uint ResolvedRunOn, uint ResolvedReference);
public readonly record struct CtdaOutcome(CtdaVerdict Verdict, ulong FirstUnevaluableRow, ushort FirstUnevaluableFunction, ulong RowsEvaluated);

public static class CtdaEvaluator
{
    public static readonly CtdaInput Unknown = new(false, 0, false, 0, 0, 0);

    public static CtdaInput Input(CtdaRule rule, double? value, Func<double?> comparisonGlobal)
    {
        if (value is not { } known || (rule.FlagsByte & 0x1a) != 0) return Unknown;
        if ((rule.FlagsByte & 4) != 0)
        {
            if (comparisonGlobal() is not { } comparison) return Unknown;
            return new CtdaInput(true, (float)known, true, (float)comparison, rule.RunOn, rule.Reference);
        }
        return new CtdaInput(true, (float)known, false, 0, rule.RunOn, rule.Reference);
    }

    public static CtdaInput Input(CtdaRule rule, Func<ushort, string?> nameOf, IEngineServices services, IReadOnlyList<EngineValue> arguments, Func<double?> comparisonGlobal) =>
        Input(rule, TryEvaluateFunction(rule.Function, nameOf, services, arguments, out var value) ? value : null, comparisonGlobal);

    public static bool TryEvaluateFunction(string functionName, IEngineServices services, IReadOnlyList<EngineValue> arguments, out double value)
    {
        ArgumentNullException.ThrowIfNull(services);
        value = 0;
        if (string.IsNullOrWhiteSpace(functionName) || arguments is null) return false;
        try
        {
            if (!OpenCwCoreGeneratedRegistry.TryDispatchCtdaCondition(functionName, services, arguments, out var answer)) return false;
            if (answer.Kind == EngineValueKind.None) return false;
            value = answer.AsDouble();
            return true;
        }
        catch (Exception)
        {
            value = 0;
            return false;
        }
    }

    public static bool TryEvaluateFunction(ushort function, Func<ushort, string?> nameOf, IEngineServices services, IReadOnlyList<EngineValue> arguments, out double value)
    {
        ArgumentNullException.ThrowIfNull(services);
        value = 0;
        if (nameOf is null) return false;
        return nameOf(function) is { Length: > 0 } name && TryEvaluateFunction(name, services, arguments, out value);
    }

    public static CtdaOutcome Evaluate(IReadOnlyList<CtdaRule> rules, IReadOnlyList<CtdaInput> values)
    {
        if (rules.Count != values.Count) throw new ArgumentException("Each condition row needs exactly one value.");
        bool falseGroup = false, unknownGroup = false, groupTrue = false, groupUnknown = false;
        ulong firstUnknown = 0, groupFirst = 0;
        ushort firstFunction = 0, groupFunction = 0;
        for (int i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var value = values[i];
            var verdict = Compare(rule, value);
            if (verdict == CtdaVerdict.True) groupTrue = true;
            else if (verdict == CtdaVerdict.Unevaluable && !groupUnknown)
            {
                groupUnknown = true;
                groupFirst = (ulong)i;
                groupFunction = rule.Function;
            }
            if ((rule.FlagsByte & 1) != 0 && i + 1 < rules.Count) continue;
            if (!groupTrue)
            {
                if (!groupUnknown) falseGroup = true;
                else if (!unknownGroup)
                {
                    unknownGroup = true;
                    firstUnknown = groupFirst;
                    firstFunction = groupFunction;
                }
            }
            groupTrue = false;
            groupUnknown = false;
        }
        var result = falseGroup ? CtdaVerdict.False : unknownGroup ? CtdaVerdict.Unevaluable : CtdaVerdict.True;
        return new CtdaOutcome(result, result == CtdaVerdict.Unevaluable ? firstUnknown : 0,
            result == CtdaVerdict.Unevaluable ? firstFunction : (ushort)0, (ulong)rules.Count);
    }

    private static CtdaVerdict Compare(CtdaRule rule, CtdaInput value)
    {
        if (!value.Known || value.ResolvedRunOn != rule.RunOn || value.ResolvedReference != rule.Reference)
            return CtdaVerdict.Unevaluable;
        if ((rule.FlagsByte & 4) != 0 && !value.GlobalKnown) return CtdaVerdict.Unevaluable;
        double rhs = (rule.FlagsByte & 4) != 0 ? value.GlobalValue : BitConverter.Int32BitsToSingle(unchecked((int)rule.ComparisonRaw));
        if (!double.IsFinite(value.Value) || !double.IsFinite(rhs)) return CtdaVerdict.Unevaluable;
        bool? matches = ((rule.FlagsByte >> 5) & 7) switch
        {
            0 => value.Value == rhs,
            1 => value.Value != rhs,
            2 => value.Value > rhs,
            3 => value.Value >= rhs,
            4 => value.Value < rhs,
            5 => value.Value <= rhs,
            _ => null
        };
        return matches is null ? CtdaVerdict.Unevaluable : matches.Value ? CtdaVerdict.True : CtdaVerdict.False;
    }

    public static class CtdaFunctions
    {
        [CtdaCondition("GetStage", FirstParamIsQuest = true)]
        public static int GetStage(IQuestSceneService questScenes, string questKey) => questScenes.GetQuestStage(questKey);

        [CtdaCondition("GetStageDone", FirstParamIsQuest = true)]
        public static bool GetStageDone(IQuestSceneService questScenes, string questKey, int stage) => questScenes.IsQuestStageDone(questKey, stage);

        [CtdaCondition("GetQuestRunning", FirstParamIsQuest = true)]
        public static bool GetQuestRunning(IQuestSceneService questScenes, string questKey) => questScenes.IsQuestRunning(questKey);

        [CtdaCondition("GetQuestCompleted", FirstParamIsQuest = true)]
        public static bool GetQuestCompleted(IQuestSceneService questScenes, string questKey) => questScenes.IsQuestCompleted(questKey);

        [CtdaCondition("GetGlobalValue")]
        public static double GetGlobalValue(IWorldQueryService world, string globalKey) => world.GetGlobalValue(globalKey);

        [CtdaCondition("GetInFaction")]
        public static bool GetInFaction(IFactionService factions, string actorRefKey, string factionKey) => factions.IsInFaction(actorRefKey, factionKey);

        [CtdaCondition("GetFactionRank")]
        public static int GetFactionRank(IFactionService factions, string actorRefKey, string factionKey) => factions.GetFactionRank(actorRefKey, factionKey);

        [CtdaCondition("GetItemCount")]
        public static int GetItemCount(IInventoryService inventory, string containerRefKey, string itemKey) => inventory.GetItemCount(containerRefKey, itemKey);

        [CtdaCondition("GetDead")]
        public static bool GetDead(IActorStateService actorState, string actorRefKey) => actorState.IsActorDead(actorRefKey);
    }

}
