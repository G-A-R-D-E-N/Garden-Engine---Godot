using System;
using System.Collections.Generic;
using System.Linq;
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
        LocationCombatRows.Fill(pass, cellIsIn);
        ContextRows.Fill(pass);
        TeammateRows.Fill(pass);
        LockRows.Fill(pass);
        TargetKeyRows.Fill(pass);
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
            if (conditions[i].Source is not { } src || conditions[i].Row is null) continue;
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
        foreach (var group in Enumerable.Range(0, count).Where(i => conditions[i].Source is not null && conditions[i].Row is not null).GroupBy(i => conditions[i].Source!.Value))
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
}
