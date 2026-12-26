using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Conditions;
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
    QuestConditionFill? Fill = null,
    string? Actor = null,
    string? Target = null,
    Func<string, string?, byte, string?>? PackageDataRef = null,
    Func<byte, CtdaPackageValue?>? PackageDataValue = null);

public static class QuestConditions
{
    internal const byte FlagsNeedingMoreContext = CtdaEvaluator.FlagsRequiringContext;
    private const byte FlagUseGlobal = CtdaEvaluator.FlagUseGlobal;
    internal static readonly ushort? GetGlobalValue = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue");

    public static RuleVerdict Verdict(
        IRecordEnvironment env,
        Radicle.Interop.Record record,
        FormKey? quest,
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
            var packageDataRef = context.PackageDataRef ?? context.Store.PackageDataRefOf;
            Func<byte, CtdaPackageValue?>? packageDataValue = context.PackageDataValue
                ?? (context.Actor is { } actor && context.Store.PackageDataValueOf is { } valueOf
                    ? uid => valueOf(actor, uid)
                    : null);
            var questKey = quest?.ToString();
            Func<int, string?>? packageSubject = context.Actor is not null && packageDataRef is not null
                ? index => packageDataRef(context.Actor, questKey, unchecked((byte)index))
                : null;
            var subjects = StoreLiveState.PackageSubjects(
                context.Actor,
                context.Alias ?? (_ => null),
                data: packageSubject,
                target: context.Target ?? context.Actor,
                combatTarget: context.Store.CombatTargetOf,
                linkedRef: context.Store.LinkedRefOf,
                eventRef: context.Store.EventRefOf,
                commandTarget: context.Store.CommandTargetRef?.Invoke(),
                eventCameraRef: context.Store.EventCameraRef?.Invoke(),
                killer: context.Store.KillerOf);
            var state = new StoreLiveState(context.Store, subjects, contextQuest: quest);
            var inputs = env.ConditionInputs(record, rows, state).ToArray();
            context.Fill?.Invoke(rows, typed, rules, inputs);
            ResolveFlaggedRows(env, record, quest, rows, typed, inputs, context, packageDataRef, packageDataValue);
            return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
        }
        catch (RadicleException ex)
        {
            global::OpenCommonwealth.Core.GardenLog.Warn($"[Quest] conditions of {quest?.ToString() ?? env.Info(record).FormKey.ToString()} not evaluated: {ex.Message}");
            return RuleVerdict.Unevaluable;
        }
    }

    private static void ResolveFlaggedRows(
        IRecordEnvironment env,
        Radicle.Interop.Record record,
        FormKey? quest,
        RadicleCondition[] rows,
        IReadOnlyList<RadicleTypedCondition> typed,
        ConditionInput[] inputs,
        QuestConditionContext context,
        Func<string, string?, byte, string?>? packageDataRef,
        Func<byte, CtdaPackageValue?>? packageDataValue)
    {
        var swapSupplied = context.Actor is not null || context.Target is not null;
        var aliasSupplied = context.Alias is not null && quest is not null;
        var packageSupplied = packageDataRef is not null || packageDataValue is not null;
        var questKey = quest?.ToString();
        var commandTarget = context.Store.CommandTargetRef?.Invoke();
        var eventCameraRef = context.Store.EventCameraRef?.Invoke();

        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if ((row.FlagsByte & FlagsNeedingMoreContext) == 0) continue;

            var hasSwap = (row.FlagsByte & CtdaEvaluator.FlagSwapSubjectAndTarget) != 0;
            var hasAliases = (row.FlagsByte & CtdaEvaluator.FlagUseAliases) != 0;
            var hasPackageData = !hasAliases && (row.FlagsByte & CtdaEvaluator.FlagUsePackageData) != 0;
            var info = hasAliases ? Radicle.Interop.ConditionFunctions.Info(row.Function) : null;
            var isRefParam = info?.TakesFormParam == true
                && !info.FirstParamIsQuest
                && row.Function != GetGlobalValue;

            if ((hasSwap && !swapSupplied) || (hasAliases && isRefParam && !aliasSupplied) || (hasPackageData && !packageSupplied))
            {
                inputs[i] = RadicleCtdaAdapter.Unknown;
                continue;
            }
            if (inputs[i].Known) continue;

            var rowRefForm = typed[i].Reference.Form?.ToString();
            var ctdaContext = new CtdaContext(
                SubjectRef: context.Actor,
                TargetRef: context.Target ?? context.Actor,
                ScopeQuest: questKey,
                ScopeActor: context.Actor,
                PlayerRef: LiveStateStore.PlayerKey,
                CommandTargetRef: commandTarget,
                EventCameraRef: eventCameraRef,
                ResolveReference: _ => rowRefForm,
                ResolveCombatTarget: context.Store.CombatTargetOf,
                ResolveLinkedRef: context.Store.LinkedRefOf,
                ResolveAlias: context.Alias is { } resolveAlias ? (_, aliasId) => resolveAlias(aliasId) : null,
                ResolvePackageDataRef: packageDataRef,
                ResolvePackageDataValue: packageDataValue,
                ResolveEventRef: context.Store.EventRefOf,
                ResolveKiller: context.Store.KillerOf);

            if (!hasAliases && !hasPackageData)
            {
                var (resolvedSubject, _) = CtdaEvaluator.ResolveSubjectAndTarget(
                    new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference),
                    row.Unknown3,
                    ctdaContext);
                var normalized = NormalizeKey(resolvedSubject);
                var stripped = row with { FlagsByte = (byte)(row.FlagsByte & ~CtdaEvaluator.FlagSwapSubjectAndTarget) };
                var swappedState = new StoreLiveState(context.Store, _ => normalized, contextQuest: quest);
                var answer = env.ConditionInputs(record, [stripped], swappedState);
                if (answer.Count == 1 && answer[0].Known)
                {
                    inputs[i] = answer[0] with { ResolvedRunOn = row.RunOn, ResolvedReference = row.Reference };
                    continue;
                }
            }

            var evaluated = ConditionFunctionProvider.Input(
                row,
                typed[i].Param1.Form,
                typed[i].Comparison.Form,
                ctdaContext,
                key => FactsFor(context.Store, key, quest),
                g => context.Store.GlobalValue(g) ?? context.Global(g),
                context.Store.CurrentQuests);
            if (evaluated.Known)
            {
                inputs[i] = RadicleCtdaAdapter.ToRadicle(evaluated);
                continue;
            }
            if (hasAliases && !isRefParam)
            {
                var (resolvedSubject, _) = CtdaEvaluator.ResolveSubjectAndTarget(
                    new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference),
                    row.Unknown3,
                    ctdaContext);
                var normalized = NormalizeKey(resolvedSubject);
                var stripped = row with { FlagsByte = (byte)(row.FlagsByte & ~(CtdaEvaluator.FlagUseAliases | CtdaEvaluator.FlagSwapSubjectAndTarget)) };
                var rowState = new StoreLiveState(context.Store, _ => normalized, contextQuest: quest);
                var answer = env.ConditionInputs(record, [stripped], rowState);
                if (answer.Count == 1 && answer[0].Known)
                {
                    inputs[i] = answer[0] with { ResolvedRunOn = row.RunOn, ResolvedReference = row.Reference };
                    continue;
                }
            }
            inputs[i] = RadicleCtdaAdapter.Unknown;
        }
    }

    private static string? NormalizeKey(string? key) =>
        string.Equals(key, Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
            ? LiveStateStore.PlayerKey
            : key;

    private static IConditionFacts? FactsFor(LiveStateStore store, string key, FormKey? quest) =>
        store.Actor(NormalizeKey(key)) is { } actor ? new ActorConditionFacts(actor, store, quest) : null;

    private static string? Text(byte[]? bytes) => bytes is null ? null : Encoding.Latin1.GetString(bytes).TrimEnd('\0');
}
