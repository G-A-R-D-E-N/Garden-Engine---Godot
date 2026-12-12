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
    Func<FormKey, bool>? PlayerHasPerk = null, int? SpeechSuccessLevel = null, ActorFacts? Target = null);

public static class DialogueConditionValues
{
    private static readonly ConditionInput Unknown = RadicleCtdaAdapter.Unknown;

    internal static string NpcKey(ActorFacts npc) => npc.Base?.ToString() ?? "npc";

    internal static IConditionLiveState StateFor(LiveStateStore store, bool playerSpoken, FormKey? playerRef, string npcKey,
        IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists = null, FormKey? quest = null, IReadOnlyDictionary<int, string>? aliasKeys = null, string? targetKey = null) =>
        new StoreLiveState(store, who => who.RunOn == (uint)ConditionRunOn.QuestAlias
            ? aliasKeys?.GetValueOrDefault(who.Param3)
            : who.RunOn == (uint)ConditionRunOn.Target && targetKey is not null ? targetKey
            : DialogueRules.TargetOf(who.RunOn, who.Reference is { } reference && playerRef == reference, playerSpoken) switch
            {
                ConditionTarget.Npc => npcKey,
                ConditionTarget.Player => LiveStateStore.PlayerKey,
                _ => null,
            }, lists, contextQuest: quest);

    // Invariant: a sex that cannot be read is unknown; the read happens before the condition call and a Radicle failure there must not escape.
    private static int? SexOf(Func<int?>? read)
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
        Action<Radicle.Interop.Record, RadicleException>? fault = null, Func<FormKey, FormKey, bool?>? cellIsIn = null)
    {
        var values = new ConditionInput[conditions.Count];
        Array.Fill(values, Unknown);
        var targets = conditions.Select(c => DialogueRules.TargetOf(c.Rule.RunOn, c.ReferenceIsPlayer, playerSpoken)).ToArray();
        var npcKey = NpcKey(source.Npc);
        var aliasKeys = new Dictionary<int, string>();
        string? targetKey = null;
        var ownSubject = new bool[conditions.Count];
        for (int i = 0; i < values.Length; i++)
        {
            if (conditions[i].Row is not { } row) continue;
            var runOn = (ConditionRunOn)conditions[i].Rule.RunOn;
            var subject = runOn switch
            {
                ConditionRunOn.QuestAlias => source.Alias?.Invoke((int)row.Unknown3),
                ConditionRunOn.Target => source.Target,
                _ => null,
            };
            if (subject is not { Ref: { } held }) continue;
            ownSubject[i] = true;
            var key = held == source.PlayerRef ? LiveStateStore.PlayerKey : held == (source.NpcRef ?? source.Npc.Ref) ? npcKey : "ref:" + held;
            if (runOn == ConditionRunOn.Target) targetKey = key;
            else aliasKeys[(int)row.Unknown3] = key;
            targets[i] = key == LiveStateStore.PlayerKey ? ConditionTarget.Player : key == npcKey ? ConditionTarget.Npc : ConditionTarget.Unknown;
            if (targets[i] == ConditionTarget.Unknown) store.PutActor(key, subject);
        }
        bool Facts(int i) => !ConditionFunctions.IsQuestFunction(conditions[i].Rule.Function);
        bool asksSameSex = Enumerable.Range(0, values.Length).Any(i => conditions[i].Rule.Function == ConditionFunctions.SameSexAsPC);
        bool AsksSex(ConditionTarget target) => Enumerable.Range(0, values.Length).Any(i =>
            (conditions[i].Rule.Function == ConditionFunctions.GetIsSex || conditions[i].Rule.Function == ConditionFunctions.SameSexAsPC) && targets[i] == target);
        bool speakerIsPlayer = source.PlayerRef is { } playerRef && (source.NpcRef ?? source.Npc.Ref) == playerRef;
        if (asksSameSex || (speakerIsPlayer && conditions.Any(c => c.Rule.Function == ConditionFunctions.HasKey))
            || Enumerable.Range(0, values.Length).Any(i => Facts(i) && targets[i] == ConditionTarget.Player))
        {
            var player = source.Player();
            bool wantsPlayerSex = asksSameSex || AsksSex(ConditionTarget.Player);
            store.PutActor(LiveStateStore.PlayerKey, player with { Ref = player.Ref ?? source.PlayerRef, Sex = wantsPlayerSex ? SexOf(source.PlayerSex) ?? player.Sex : player.Sex });
        }
        var npcSex = AsksSex(ConditionTarget.Npc) ? SexOf(source.NpcSex) : null;
        var globals = new HashSet<FormKey>();
        var actorValues = new Dictionary<FormKey, double?>();
        for (int i = 0; i < values.Length; i++)
        {
            var c = conditions[i];
            if (c.Rule.Function == ConditionFunctions.GetGlobalValue && c.Param is { } glob) globals.Add(glob);
            if ((c.Rule.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && c.ComparisonGlobal is { } comparison) globals.Add(comparison);
            if (c.Rule.Function == ConditionFunctions.GetValue && c.Param is { } actorValue && Facts(i) && targets[i] == ConditionTarget.Npc
                && source.NpcValue is { } valueOf && !actorValues.ContainsKey(actorValue))
                actorValues[actorValue] = valueOf(actorValue);
        }
        store.HourOfDay = source.HourOfDay;
        store.PrimeGlobals(globals, source.Global);
        store.PutActor(npcKey, source.Npc with { Values = actorValues.Count == 0 ? source.Npc.Values : actorValues, Sex = npcSex ?? source.Npc.Sex, Ref = source.NpcRef ?? source.Npc.Ref });
        var lists = conditions.Where(c => c.Param is not null && c.Members is not null).DistinctBy(c => c.Param!.Value).ToDictionary(c => c.Param!.Value, c => c.Members!);
        if (conditions.Any(c => c.Rule.Function == ConditionFunctions.GetIsAliasRef)) store.CurrentAliases?.Prime();
        var state = StateFor(store, playerSpoken, source.PlayerRef, npcKey, lists, source.Quest, aliasKeys, targetKey);
        foreach (var group in Enumerable.Range(0, values.Length).Where(i => conditions[i].Source is not null && conditions[i].Row is not null).GroupBy(i => conditions[i].Source!.Value))
        {
            var indexes = group.ToList();
            try
            {
                var inputs = read(group.Key, indexes.Select(i => conditions[i].Row!.Value).ToList(), state);
                for (int k = 0; k < indexes.Count; k++) values[indexes[k]] = inputs[k];
            }
            catch (RadicleException e)
            {
                fault?.Invoke(group.Key, e);
            }
        }
        (FormKey Cell, FormKey Location)? AskedLocation(int i)
        {
            var subject = targets[i] switch
            {
                ConditionTarget.Npc => store.Actor(npcKey),
                ConditionTarget.Player => store.Actor(LiveStateStore.PlayerKey),
                _ => null,
            };
            return conditions[i].Row is not null && subject?.Cell is { } cell && conditions[i].Param is { } location ? (cell, location) : null;
        }
        var rules = conditions.Select(c => c.Rule).ToArray();
        if (cellIsIn is not null)
            CurrentLocationConditions.Fill(rules, values, AskedLocation, cellIsIn);
        CombatStateConditions.Fill(rules, values,
            i => conditions[i].Row is not null && targets[i] == ConditionTarget.Npc ? store.Actor(npcKey)?.CombatState : null);
        for (int i = 0; i < values.Length; i++)
        {
            var c = conditions[i];
            if (c.Rule.Function == ConditionFunctions.GetSpeechChallengeSuccessLevel
                && (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) == 0 && source.SpeechSuccessLevel is { } level)
                values[i] = RadicleCtdaAdapter.Input(c.Rule, level, () => null);
            else if (!values[i].Known && c.Rule.Function == ConditionFunctions.GetVMQuestVariable && c.Param is { } quest
                && c.Row?.Parameter2String is { Length: > 0 } variable && store.CurrentQuests?.Variable(quest, variable) is { } held)
                values[i] = RadicleCtdaAdapter.Input(c.Rule, held, () => (c.Rule.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && c.ComparisonGlobal is { } g ? store.GlobalValue(g) : null);
            else if (!ConditionFunctions.IsQuestFunction(c.Rule.Function) && targets[i] == ConditionTarget.Unknown && !ownSubject[i]) values[i] = Unknown;
            else if (c.Rule.Function == ConditionFunctions.HasPerk && targets[i] == ConditionTarget.Player && c.Param is { } perk
                && (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) == 0 && source.PlayerHasPerk is { } has)
                values[i] = RadicleCtdaAdapter.Input(c.Rule, has(perk) ? 1 : 0, () => null);
        }
        // Constraint: runs after the loop above, because an alias, reference or target subject need not be the speaker or the player. A Target row stays unknown unless the line was given a target.
        string? LockedRef(int i) => conditions[i].Row is not { } row ? null : (ConditionRunOn)conditions[i].Rule.RunOn switch
        {
            ConditionRunOn.Reference => conditions[i].Reference?.ToString(),
            ConditionRunOn.QuestAlias => source.Alias?.Invoke((int)row.Unknown3)?.Ref?.ToString(),
            ConditionRunOn.Target => source.Target?.Ref?.ToString(),
            _ => null,
        };
        LockConditions.Fill(conditions.Select(c => c.Rule).ToArray(), values, store.Locks, LockedRef,
            i => conditions[i].ComparisonGlobal is { } global ? store.GlobalValue(global) : null);
        // Invariant: the game puts the line's target in HasKey's empty parameter, so the row asks whether the subject holds the key to the target's lock.
        for (int i = 0; i < values.Length; i++)
        {
            var c = conditions[i];
            if (c.Rule.Function != ConditionFunctions.HasKey || c.Row is not { Param1: 0, Param2: 0 }
                || (ConditionRunOn)c.Rule.RunOn != ConditionRunOn.Subject || targets[i] == ConditionTarget.Unknown
                || (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0
                || source.Target?.Ref is not { } aimedAt || store.Locks is not { } locks || !locks.TryKey(aimedAt.ToString(), out var key))
                continue;
            var holder = targets[i] == ConditionTarget.Player || speakerIsPlayer ? LiveStateStore.PlayerKey : npcKey;
            var held = key is { } item ? store.Actor(holder)?.Items?.Invoke(item) : 0;
            if (held is { } count)
                values[i] = RadicleCtdaAdapter.Input(c.Rule, count > 0 ? 1 : 0, () => c.ComparisonGlobal is { } global ? store.GlobalValue(global) : null);
        }
        return values;
    }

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
