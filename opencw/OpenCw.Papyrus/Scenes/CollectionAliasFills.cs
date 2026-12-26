namespace OpenCommonwealth.Services.Papyrus.Scenes;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

public sealed record CollectionCondition(ConditionRule Rule, string? Function, string? Form);

public sealed record CollectionFillDef(string Quest, int AliasId, int Max, IReadOnlyList<CollectionCondition> Conditions,
    int SourceAlias = -1, string? RefType = null, string? Create = null, bool Disabled = false, bool Single = false);

internal static class CollectionAliasFills
{
    internal static IReadOnlyList<string> Select(CollectionFillDef fill, IEnumerable<string> candidates, Func<CollectionCondition, string, bool?> holds)
    {
        var rules = fill.Conditions.Select(condition => condition.Rule).ToArray();
        bool Passes(string reference) => RadicleCtdaAdapter.Evaluate(rules, fill.Conditions.Select(condition =>
            RadicleCtdaAdapter.Input(condition.Rule, condition.Rule.RunOn == 0 && holds(condition, reference) is { } held ? (held ? 1d : 0d) : null, () => null)).ToArray())
            .Verdict == RuleVerdict.True;
        /* Ordering: the position becomes a script-visible index, so it must not depend on the order the candidates arrive in. */
        var members = candidates.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(key => key, StringComparer.OrdinalIgnoreCase).Where(Passes);
        return (fill.Max > 0 ? members.Take(fill.Max) : members).ToArray();
    }

    /* Invariant: only a row that every member must satisfy may narrow the search, so OR groups and negations are skipped. */
    internal static CollectionCondition? Anchor(IReadOnlyList<CollectionCondition> conditions) => conditions
        .Where((condition, index) => condition is { Function: "HasKeyword" or "GetIsID", Form: not null }
            && condition.Rule.RunOn == 0 && condition.Rule.FlagsByte == 0 && condition.Rule.ComparisonRaw == BitConverter.SingleToUInt32Bits(1f)
            && (index == 0 || (conditions[index - 1].Rule.FlagsByte & 1) == 0))
        .FirstOrDefault();

    internal static IReadOnlyList<string>? Members(IRecordEnvironment env, CollectionFillDef fill)
    {
        if (Anchor(fill.Conditions) is not { } anchor || !FormKeyComparer.TryParseKey(anchor.Form!, out var form)) return null;
        IEnumerable<FormKey> bases = anchor.Function == "GetIsID" ? [form] : LinkingThrough(env, form, "KWDA");
        return Select(fill, bases.SelectMany(basis => LinkingThrough(env, basis, "NAME")).Select(key => key.ToString()),
            (condition, reference) => Holds(env, condition, reference));
    }

    internal static IReadOnlyList<string>? OfRefType(IRecordEnvironment env, CollectionFillDef fill, string location)
    {
        if (!FormKeyComparer.TryParseKey(fill.RefType!, out var type) || !FormKeyComparer.TryParseKey(location, out var key)
            || env.Winner(key) is not { } record || env.Info(record).Signature != "LCTN") return null;
        return Select(fill, env.LocationRefTypes(record).SpecialRefs.Where(entry => !entry.Removed && entry.RefType == type).Select(entry => entry.Reference.ToString()),
            (condition, reference) => Holds(env, condition, reference));
    }

    private static IEnumerable<FormKey> LinkingThrough(IRecordEnvironment env, FormKey form, string subrecord) =>
        env.ReferencedBy(form).Where(hit => hit.Subrecord == subrecord).Select(hit => hit.Record).Distinct();

    private static bool? Holds(IRecordEnvironment env, CollectionCondition condition, string reference)
    {
        if (condition.Form is not { } text || !FormKeyComparer.TryParseKey(text, out var form)
            || !FormKeyComparer.TryParseKey(reference, out var key) || env.Winner(key) is not { } record
            || env.Info(record) is not { Deleted: false, Signature: "REFR" or "ACHR" }) return false;
        var placed = env.PlacedReference(record);
        bool Carries(FormKey? holder) => holder is { } held && env.Winner(held) is { } found && env.FormLinks(found, "KWDA").Contains(form);
        return condition.Function switch
        {
            "GetIsID" => placed.Base == form,
            "HasKeyword" => Carries(placed.Base),
            "LocationHasKeyword" => Carries(placed.LocationReference ?? CellLocation(env, env.ContainerRecord(record).Cell)),
            _ => null,
        };
    }

    private static FormKey? CellLocation(IRecordEnvironment env, FormKey? cell) =>
        cell is { } key && env.Winner(key) is { } record ? env.CellRecord(record).Location : null;
}
