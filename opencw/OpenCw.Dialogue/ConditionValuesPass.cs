using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal static class ConditionValuesPass
{
    public static IReadOnlyList<ConditionInput> Run(Func<Radicle.Interop.Record, IReadOnlyList<RadicleCondition>, IConditionLiveState, IReadOnlyList<ConditionInput>> read,
        LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken, DialogueSource source,
        Action<Radicle.Interop.Record, RadicleException>? fault, Func<FormKey, FormKey, bool?>? cellIsIn)
    {
        var pass = new ConditionPassContext(store, conditions, playerSpoken, source);
        Array.Fill(pass.Values, RadicleCtdaAdapter.Unknown);
        ConditionSubjects.Resolve(pass);
        PlayerPriming.Prime(pass);
        NpcAndGlobalPriming.Prime(pass);
        ReadRows(pass, read, fault);
        ReadContextFlagRows(pass, read, fault);
        LocationCombatRows.Fill(pass, cellIsIn);
        ContextRows.Fill(pass);
        DialogueStateRows.Fill(pass);
        TeammateRows.Fill(pass);
        LockRows.Fill(pass);
        TargetKeyRows.Fill(pass);
        MountFlightRows.Fill(pass);
        GeneratedLiveRows.Fill(pass, cellIsIn);
        return pass.Values;
    }

    private static void ReadRows(ConditionPassContext pass, Func<Radicle.Interop.Record, IReadOnlyList<RadicleCondition>, IConditionLiveState, IReadOnlyList<ConditionInput>> read,
        Action<Radicle.Interop.Record, RadicleException>? fault)
    {
        var conditions = pass.Conditions;
        var count = pass.Values.Length;
        Radicle.Interop.Record? firstSource = null;
        var singleSource = true;
        var nonNullCount = 0;
        for (var i = 0; i < count; i++)
        {
            if (conditions[i].Source is not { } src || conditions[i].Row is not { } row) continue;
            if ((row.FlagsByte & CtdaEvaluator.FlagsRequiringContext) != 0) continue;
            nonNullCount++;
            if (firstSource is null) firstSource = src;
            else if (!src.Equals(firstSource.Value)) { singleSource = false; break; }
        }
        if (nonNullCount == 0) return;
        if (singleSource && firstSource is { } onlySource)
        {
            var rows = new List<RadicleCondition>(nonNullCount);
            var indexes = new List<int>(nonNullCount);
            for (var i = 0; i < count; i++)
            {
                if (conditions[i].Source is null || conditions[i].Row is not { } row) continue;
                if ((row.FlagsByte & CtdaEvaluator.FlagsRequiringContext) != 0) continue;
                indexes.Add(i);
                rows.Add(row);
            }
            try
            {
                var inputs = read(onlySource, rows, pass.State);
                for (var k = 0; k < indexes.Count; k++) pass.Values[indexes[k]] = inputs[k];
            }
            catch (RadicleException e)
            {
                fault?.Invoke(onlySource, e);
            }
            return;
        }
        foreach (var group in Enumerable.Range(0, count)
            .Where(i => conditions[i].Source is not null && conditions[i].Row is { } row && (row.FlagsByte & CtdaEvaluator.FlagsRequiringContext) == 0)
            .GroupBy(i => conditions[i].Source!.Value))
        {
            var indexes = group.ToList();
            try
            {
                var inputs = read(group.Key, indexes.Select(i => conditions[i].Row!.Value).ToList(), pass.State);
                for (int k = 0; k < indexes.Count; k++) pass.Values[indexes[k]] = inputs[k];
            }
            catch (RadicleException e)
            {
                fault?.Invoke(group.Key, e);
            }
        }
    }

    private static void ReadContextFlagRows(
        ConditionPassContext pass,
        Func<Radicle.Interop.Record, IReadOnlyList<RadicleCondition>, IConditionLiveState, IReadOnlyList<ConditionInput>> read,
        Action<Radicle.Interop.Record, RadicleException>? fault)
    {
        for (var i = 0; i < pass.Values.Length; i++)
        {
            var c = pass.Conditions[i];
            if (c.Row is not { } row || (row.FlagsByte & CtdaEvaluator.FlagsRequiringContext) == 0) continue;

            var hasAliases = (row.FlagsByte & CtdaEvaluator.FlagUseAliases) != 0;
            var hasPackageData = !hasAliases && (row.FlagsByte & CtdaEvaluator.FlagUsePackageData) != 0;
            var subjectKey = pass.RowSubjectKeys[i];

            if (!hasAliases && !hasPackageData)
            {
                if (c.Source is not { } src) continue;
                var stripped = row with { FlagsByte = (byte)(row.FlagsByte & ~CtdaEvaluator.FlagSwapSubjectAndTarget) };
                var rowState = new StoreLiveState(pass.Store, _ => subjectKey, pass.Lists, contextQuest: pass.Source.Quest);
                try
                {
                    var answer = read(src, [stripped], rowState);
                    if (answer.Count == 1 && answer[0].Known)
                        pass.Values[i] = answer[0] with { ResolvedRunOn = row.RunOn, ResolvedReference = row.Reference };
                }
                catch (RadicleException e)
                {
                    fault?.Invoke(src, e);
                }
                continue;
            }

            var isQuestOrGlobal = ConditionFunctions.IsQuestFunction(row.Function) || row.Function == ConditionFunctions.GetGlobalValue;
            if (subjectKey is null && !isQuestOrGlobal)
                continue;

            IConditionFacts? subjectFacts = subjectKey is not null && pass.Store.Actor(subjectKey) is { } actor
                ? new ActorConditionFacts(actor, pass.Store, pass.Source.Quest)
                : isQuestOrGlobal
                    ? new ActorConditionFacts(new ActorFacts(null, null, null, null, null, null), pass.Store, pass.Source.Quest)
                    : null;
            if (subjectFacts is null) continue;

            FormKey? resolvedParam1 = c.Param;
            var evalRow = row;
            var isRefParam = false;
            if (hasAliases)
            {
                var info = Radicle.Interop.ConditionFunctions.Info(row.Function);
                isRefParam = info?.TakesFormParam == true
                    && !info.FirstParamIsQuest
                    && row.Function != ConditionFunctions.GetGlobalValue;
                if (isRefParam)
                {
                    var aliased = pass.Source.Alias?.Invoke(row.Param1);
                    if (aliased is null) continue;
                    resolvedParam1 = row.Function == ConditionFunctions.GetIsID
                        ? (aliased.Base ?? aliased.Ref)
                        : (aliased.Ref ?? aliased.Base);
                }
            }
            else if (hasPackageData)
            {
                var info = Radicle.Interop.ConditionFunctions.Info(row.Function);
                if (info?.TakesFormParam == true)
                {
                    var packRef = pass.Source.PackageDataRef?.Invoke((byte)row.Param1);
                    if (packRef is null) continue;
                    resolvedParam1 = row.Function == ConditionFunctions.GetIsID
                        ? (packRef.Base ?? packRef.Ref)
                        : (packRef.Ref ?? packRef.Base);
                }
                else
                {
                    var packVal = pass.Source.PackageDataValue?.Invoke((byte)row.Param1);
                    if (packVal is not { } scalar) continue;
                    evalRow = evalRow with { Param1 = unchecked((int)scalar) };
                }
            }

            var value = ConditionFunctionProvider.Value(evalRow, resolvedParam1, subjectFacts);
            if (value is { } known)
            {
                pass.Values[i] = RadicleCtdaAdapter.InputResolved(c.Rule, known, () => ContextRows.ComparisonValue(pass, c));
                continue;
            }
            if (hasAliases && !isRefParam && c.Source is { } fallbackSrc)
            {
                var stripped = row with { FlagsByte = (byte)(row.FlagsByte & ~(CtdaEvaluator.FlagUseAliases | CtdaEvaluator.FlagSwapSubjectAndTarget)) };
                var rowState = new StoreLiveState(pass.Store, _ => subjectKey, pass.Lists, contextQuest: pass.Source.Quest);
                try
                {
                    var answer = read(fallbackSrc, [stripped], rowState);
                    if (answer.Count == 1 && answer[0].Known)
                        pass.Values[i] = answer[0] with { ResolvedRunOn = row.RunOn, ResolvedReference = row.Reference };
                }
                catch (RadicleException e)
                {
                    fault?.Invoke(fallbackSrc, e);
                }
            }
        }
    }
}
