namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

public static class CombatStateConditions
{
    private static ushort? _function;

    public static ushort Function => _function
        ??= Radicle.Interop.ConditionFunctions.Id("GetCombatState")
        ?? throw new InvalidOperationException("Radicle's condition table has no GetCombatState.");

    public static bool Answers(ushort function) =>
        Radicle.Interop.ConditionFunctions.Info(function)?.Name == "GetCombatState";

    // Requires: stateOf(i) is row i's subject combat state (0 none, 1 fighting, 2 searching), or null to leave the row unknown.
    public static void Fill(IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs, Func<int, int?> stateOf)
    {
        for (int i = 0; i < rules.Count && i < inputs.Length; i++)
            if (!inputs[i].Known && Answers(rules[i].Function) && stateOf(i) is { } state)
                inputs[i] = RadicleCtdaAdapter.Input(rules[i], state, () => null);
    }
}

public static class TeammateConditions
{
    public static bool Answers(ushort function) =>
        Radicle.Interop.ConditionFunctions.Info(function)?.Name is "GetPlayerTeammate" or "GetPlayerTeammateCount";

    // Requires: refOf(i) is row i's subject reference key, never its base form, or null to leave the row unknown.
    public static void Fill(IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs, LiveStateStore store, Func<int, string?> refOf, Func<int, double?> globalOf)
    {
        for (int i = 0; i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || !Answers(rules[i].Function)) continue;
            double? value = Radicle.Interop.ConditionFunctions.Info(rules[i].Function)?.Name == "GetPlayerTeammateCount"
                ? store.TeammateCount?.Invoke()
                : refOf(i) is { } key && store.IsTeammate is { } teammate ? (teammate(key) ? 1 : 0) : null;
            if (value is { } known) inputs[i] = RadicleCtdaAdapter.Input(rules[i], known, () => globalOf(i));
        }
    }

    public static string KeyOf(FormKey reference) => LimbRecordKey.Format(reference);
}

public static class CurrentLocationConditions
{
    private static ushort? _function;
    private static ushort? _worldspace;

    public static ushort Function => _function
        ??= Radicle.Interop.ConditionFunctions.Id("GetInCurrentLocation")
        ?? throw new InvalidOperationException("Radicle's condition table has no GetInCurrentLocation.");

    public static ushort Worldspace => _worldspace
        ??= Radicle.Interop.ConditionFunctions.Id("GetInWorldspace")
        ?? throw new InvalidOperationException("Radicle's condition table has no GetInWorldspace.");

    public static bool Answers(ushort function) =>
        Radicle.Interop.ConditionFunctions.Info(function)?.Name is "GetInCurrentLocation" or "GetInWorldspace";

    // Requires: asked(i) is row i's subject cell and wanted location, or null when either is unknown; a null answer leaves the row unknown.
    public static void Fill(IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs,
        Func<int, (FormKey Cell, FormKey Location)?> asked, Func<FormKey, FormKey, bool?> cellIsIn)
    {
        for (int i = 0; i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || !Answers(rules[i].Function) || asked(i) is not { } row
                || cellIsIn(row.Cell, row.Location) is not { } inside) continue;
            inputs[i] = RadicleCtdaAdapter.Input(rules[i], inside ? 1 : 0, () => null);
        }
    }
}

public static class CellLocations
{
    private const string ParentPath = "LCTN\\ParentLocation";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IRecordEnvironment,
        System.Collections.Concurrent.ConcurrentDictionary<FormKey, FormKey?>> Parents = new();

    // Invariant: a location is in itself and in every ancestor; the walk stops at the root or at a loop.
    public static bool IsIn(FormKey start, FormKey wanted, Func<FormKey, FormKey?> parentOf)
    {
        var seen = new HashSet<FormKey>();
        for (FormKey? at = start; at is { } key && seen.Add(key); at = parentOf(key))
            if (key == wanted) return true;
        return false;
    }

    // Constraint: wanted is a location or a worldspace; for a location, a cell without a location of its own is unknown; the worldspace location and the per-cell location map are not read (UNVERIFIED whether the engine falls back to them).
    public static bool? IsIn(IRecordEnvironment env, FormKey cell, FormKey wanted)
    {
        try
        {
            if (env.Winner(cell) is not { } record) return null;
            if (env.Winner(wanted) is { } place && env.Info(place).Signature == "WRLD") return InWorldspace(env, record, wanted);
            if (env.CellRecord(record).Location is not { LocalId: not 0 } start) return null;
            var parents = Parents.GetOrCreateValue(env);
            return IsIn(start, wanted, location => parents.GetOrAdd(location, key => ParentOf(env, key)));
        }
        catch (RadicleException) { return null; }
    }

    // Constraint: only the cell's own worldspace counts (UNVERIFIED whether a child worldspace counts as its parent).
    private static bool? InWorldspace(IRecordEnvironment env, Radicle.Interop.Record cell, FormKey wanted) =>
        env.ContainerRecord(cell).Worldspace is { LocalId: not 0 } own ? own == wanted
        : ((env.CellRecord(cell).Flags ?? 0) & 1) != 0 ? false : null;

    private static FormKey? ParentOf(IRecordEnvironment env, FormKey location) =>
        env.Winner(location) is { } record && env.GetField(record, ParentPath) is { Length: > 0 } text
            && Scenes.FormKeyComparer.TryParseKey(text, out var parent) && parent.LocalId != 0 ? parent : null;
}
}
