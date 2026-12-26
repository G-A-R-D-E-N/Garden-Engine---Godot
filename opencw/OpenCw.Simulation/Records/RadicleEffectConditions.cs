using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public static class RadicleEffectConditions
{
    public static IReadOnlyList<IReadOnlyList<RecordCondition>>? Read(IRecordSource records, string id) => Read(records.Environment, id);

    public static bool SupportsMagicEffects(string? signature) =>
        signature is not null && (
            signature.Equals("ALCH", StringComparison.OrdinalIgnoreCase)
            || signature.Equals("ENCH", StringComparison.OrdinalIgnoreCase)
            || signature.Equals("INGR", StringComparison.OrdinalIgnoreCase)
            || signature.Equals("SPEL", StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<IReadOnlyList<RecordCondition>>? Read(RadicleEnvironment environment, string id)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!RecordKey.TryParse(id, out var plugin, out var local) || environment.Winner(new FormKey(plugin, local)) is not { } record) return null;
        if (!SupportsMagicEffects(environment.Info(record).Signature)) return null;
        return Enumerable.Range(0, environment.MagicEffects(record).Count)
            .Select(effect => Typed(environment, record, environment.Conditions(record, $"Effects[{effect}].Conditions"))).ToArray();
    }

    private static IReadOnlyList<RecordCondition> Typed(RadicleEnvironment environment, Record record, IReadOnlyList<RadicleCondition> rows)
    {
        if (rows.Count == 0) return [];
        var typed = environment.ConditionParameters(record, rows);
        return rows.Select((row, i) =>
            new RecordCondition(row, typed[i].Comparison.Form, typed[i].Param1.Form, typed[i].Param2.Form, typed[i].Reference.Form)).ToArray();
    }
}
