using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public delegate void QuestConditionFill(RadicleCondition[] rows, IReadOnlyList<RadicleTypedCondition> typed,
    IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs);

public readonly record struct QuestConditionContext(
    LiveStateStore Store,
    Func<FormKey, double?> Global,
    Func<int, string?>? Alias = null,
    QuestConditionFill? Fill = null);

public static class QuestConditions
{
    internal const byte FlagsNeedingMoreContext = 0x02 | 0x08 | 0x10;
    private const byte FlagUseGlobal = 0x04;
    internal static readonly ushort? GetGlobalValue = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue");

    public static RuleVerdict Verdict(
        IRecordEnvironment env,
        Radicle.Interop.Record record,
        FormKey quest,
        IReadOnlyList<QuestStoredCondition> conditions,
        QuestConditionContext context)
    {
        var rows = conditions.Select(row => new RadicleCondition(row.FlagsByte, row.ComparisonRaw, row.Function, row.Unknown2,
            row.Param1, row.Param2, row.RunOn, row.Reference, row.Unknown3, Text(row.Parameter1Bytes), Text(row.Parameter2Bytes))).ToArray();
        var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        try
        {
            var typed = env.ConditionParameters(record, rows);
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i].Function == GetGlobalValue && typed[i].Param1.Form is { } asked) context.Store.PrimeGlobals(new[] { asked }, context.Global);
                if ((rows[i].FlagsByte & FlagUseGlobal) != 0 && typed[i].Comparison.Form is { } compared) context.Store.PrimeGlobals(new[] { compared }, context.Global);
            }
            var state = new StoreLiveState(context.Store, StoreLiveState.PackageSubjects(null, context.Alias ?? (_ => null)), contextQuest: quest);
            var inputs = env.ConditionInputs(record, rows, state).ToArray();
            context.Fill?.Invoke(rows, typed, rules, inputs);
            for (var i = 0; i < rows.Length; i++)
                if ((rows[i].FlagsByte & FlagsNeedingMoreContext) != 0) inputs[i] = RadicleCtdaAdapter.Unknown;
            return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
        }
        catch (RadicleException ex)
        {
            global::OpenCommonwealth.Core.GardenLog.Warn($"[Quest] conditions of {quest} not evaluated: {ex.Message}");
            return RuleVerdict.Unevaluable;
        }
    }

    private static string? Text(byte[]? bytes) => bytes is null ? null : Encoding.Latin1.GetString(bytes).TrimEnd('\0');
}
