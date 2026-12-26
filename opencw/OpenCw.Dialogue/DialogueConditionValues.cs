using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus;

namespace OpenCommonwealth.Services.Dialogue;

// Requires: Global, NpcValue, NpcSex and PlayerSex read the record source and are called only before the condition call; Player is called at most once and only when a row asks the player's facts.
public sealed record DialogueSource(ActorFacts Npc, double HourOfDay, Func<ActorFacts> Player, FormKey? PlayerRef,
    Func<FormKey, double?> Global, Func<FormKey, double?>? NpcValue = null, Func<int?>? NpcSex = null, FormKey? NpcRef = null, FormKey? Quest = null, Func<int?>? PlayerSex = null, Func<int, ActorFacts?>? Alias = null,
    Func<FormKey, bool>? PlayerHasPerk = null, int? SpeechSuccessLevel = null, ActorFacts? Target = null, IDialogueConditionState? Dialogue = null,
    Func<FormKey, ActorFacts?>? RefLookup = null,
    Func<FormKey, ActorFacts?>? CombatTarget = null,
    Func<FormKey, uint, ActorFacts?>? LinkedRef = null,
    Func<int, ActorFacts?>? PackageDataRef = null,
    Func<int, double?>? PackageDataValue = null,
    Func<int, ActorFacts?>? EventRef = null,
    ActorFacts? CommandTarget = null,
    ActorFacts? EventCameraRef = null,
    Func<FormKey, ActorFacts?>? Killer = null);

public static class DialogueConditionValues
{
    internal static string NpcKey(ActorFacts npc) => npc.Base?.ToString() ?? "npc";

    internal static IConditionLiveState StateFor(LiveStateStore store, bool playerSpoken, FormKey? playerRef, string npcKey,
        IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists = null, FormKey? quest = null, IReadOnlyDictionary<int, string>? aliasKeys = null, string? targetKey = null,
        IReadOnlyDictionary<(uint RunOn, FormKey? Reference, int Param3), string?>? resolvedSubjects = null) =>
        new StoreLiveState(store, who =>
        {
            if (resolvedSubjects is not null && resolvedSubjects.TryGetValue((who.RunOn, who.Reference, who.Param3), out var resolved))
                return resolved;
            return who.RunOn == (uint)ConditionRunOn.QuestAlias
                ? aliasKeys?.GetValueOrDefault(who.Param3)
                : who.RunOn == (uint)ConditionRunOn.Target && targetKey is not null ? targetKey
                : who.RunOn == (uint)ConditionRunOn.Reference && who.Reference is { } nonPlayerRef && playerRef != nonPlayerRef
                    ? "ref:" + nonPlayerRef
                : DialogueRules.TargetOf(who.RunOn, who.Reference is { } reference && playerRef == reference, playerSpoken) switch
                {
                    ConditionTarget.Npc => npcKey,
                    ConditionTarget.Player => LiveStateStore.PlayerKey,
                    _ => null,
                };
        }, lists, contextQuest: quest);

    // Invariant: a sex that cannot be read is unknown; the read happens before the condition call and a Radicle failure there must not escape.
    internal static int? SexOf(Func<int?>? read)
    {
        try { return read?.Invoke(); }
        catch (RadicleException) { return null; }
    }

    // Requires: each row is read with the source record it came from; a row without Source and Row is unknown.
    public static IReadOnlyList<ConditionInput> Values(IRecordEnvironment env, LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken,
        DialogueSource source, Action<Radicle.Interop.Record, RadicleException>? fault = null) =>
        ValuesFrom((record, rows, state) => env.ConditionInputs(record, rows, state), store, conditions, playerSpoken, source, fault,
            (cell, location) => CellLocations.IsIn(env, cell, location));

    internal static IReadOnlyList<ConditionInput> ValuesFrom(Func<Radicle.Interop.Record, IReadOnlyList<RadicleCondition>, IConditionLiveState, IReadOnlyList<ConditionInput>> read,
        LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken, DialogueSource source,
        Action<Radicle.Interop.Record, RadicleException>? fault = null, Func<FormKey, FormKey, bool?>? cellIsIn = null) =>
        CrimeGoldConditions.Fill(ConditionValuesPass.Run(read, store, conditions, playerSpoken, source, fault, cellIsIn), store, conditions, playerSpoken, source);

    // Invariant: an info with no conditions is eligible; any condition that cannot be decided makes the whole info not eligible and reports the first such function.
    public static (bool Eligible, ushort? Unevaluable) Verdict(IRecordEnvironment env, LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken,
        DialogueSource source, Action<Radicle.Interop.Record, RadicleException>? fault = null)
    {
        if (conditions.Count == 0)
            return (true, null);
        var outcome = RadicleCtdaAdapter.Evaluate(conditions.Select(c => c.Rule).ToArray(), Values(env, store, conditions, playerSpoken, source, fault).ToArray());
        return (outcome.Verdict == RuleVerdict.True, outcome.Verdict == RuleVerdict.Unevaluable ? (ushort?)outcome.FirstUnevaluableFunction : null);
    }
}
