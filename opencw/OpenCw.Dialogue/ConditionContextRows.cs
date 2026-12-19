using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal static class LocationCombatRows
{
    public static void Fill(ConditionPassContext pass, Func<FormKey, FormKey, bool?>? cellIsIn)
    {
        var rules = pass.Conditions.Select(c => c.Rule).ToArray();
        if (cellIsIn is not null)
            CurrentLocationConditions.Fill(rules, pass.Values, i => AskedLocation(pass, i), cellIsIn);
        CombatStateConditions.Fill(rules, pass.Values,
            i => pass.Conditions[i].Row is not null ? SubjectActor(pass, i)?.CombatState : null);
    }

    private static (FormKey Cell, FormKey Location)? AskedLocation(ConditionPassContext pass, int i) =>
        pass.Conditions[i].Row is not null && SubjectActor(pass, i)?.Cell is { } cell && pass.Conditions[i].Param is { } location ? (cell, location) : null;

    private static ActorFacts? SubjectActor(ConditionPassContext pass, int i)
    {
        if (pass.Targets[i] == ConditionTarget.Npc) return pass.Store.Actor(pass.NpcKey);
        if (pass.Targets[i] == ConditionTarget.Player) return pass.Store.Actor(LiveStateStore.PlayerKey);
        if (!pass.OwnSubject[i] || pass.Conditions[i].Row is not { } row) return null;
        var key = (ConditionRunOn)pass.Conditions[i].Rule.RunOn == ConditionRunOn.Target ? pass.TargetKey : pass.AliasKeys.GetValueOrDefault((int)row.Unknown3);
        return key is null ? null : pass.Store.Actor(key);
    }
}

internal static class QuestVariableRow
{
    public static bool Try(ConditionPassContext pass, int i)
    {
        var c = pass.Conditions[i];
        if (pass.Values[i].Known || c.Rule.Function != ConditionFunctions.GetVMQuestVariable || c.Param is not { } quest
            || c.Row?.Parameter2String is not { Length: > 0 } variable || pass.Store.CurrentQuests?.Variable(quest, variable) is not { } held) return false;
        pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, held, () => ContextRows.ComparisonValue(pass, c));
        return true;
    }
}

internal static class ContextRows
{
    public static void Fill(ConditionPassContext pass)
    {
        for (int i = 0; i < pass.Values.Length; i++)
            if (!TrySpeechLevel(pass, i) && !QuestVariableRow.Try(pass, i) && !TryForgetUnknownTarget(pass, i)) TryPlayerPerk(pass, i);
    }

    public static double? ComparisonValue(ConditionPassContext pass, InfoCondition c) =>
        (c.Rule.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && c.ComparisonGlobal is { } global ? pass.Store.GlobalValue(global) : null;

    private static bool TrySpeechLevel(ConditionPassContext pass, int i)
    {
        var c = pass.Conditions[i];
        if (c.Rule.Function != ConditionFunctions.GetSpeechChallengeSuccessLevel
            || (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0 || pass.Source.SpeechSuccessLevel is not { } level) return false;
        pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, level, () => ComparisonValue(pass, c));
        return true;
    }

    private static bool TryForgetUnknownTarget(ConditionPassContext pass, int i)
    {
        if (ConditionFunctions.IsQuestFunction(pass.Conditions[i].Rule.Function) || pass.Targets[i] != ConditionTarget.Unknown || pass.OwnSubject[i]) return false;
        pass.Values[i] = RadicleCtdaAdapter.Unknown;
        return true;
    }

    private static void TryPlayerPerk(ConditionPassContext pass, int i)
    {
        var c = pass.Conditions[i];
        if (c.Rule.Function == ConditionFunctions.HasPerk && pass.Targets[i] == ConditionTarget.Player && c.Param is { } perk
            && (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) == 0 && pass.Source.PlayerHasPerk is { } has)
            pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, has(perk) ? 1 : 0, () => ComparisonValue(pass, c));
    }
}

internal static class LockRows
{
    public static void Fill(ConditionPassContext pass) =>
        LockConditions.Fill(pass.Conditions.Select(c => c.Rule).ToArray(), pass.Values, pass.Store.Locks, i => LockedRef(pass, i),
            i => pass.Conditions[i].ComparisonGlobal is { } global ? pass.Store.GlobalValue(global) : null);

    // Constraint: runs after ContextRows, because an alias, reference or target subject need not be the speaker or the player. A Target row stays unknown unless the line was given a target.
    private static string? LockedRef(ConditionPassContext pass, int i) => pass.Conditions[i].Row is not { } row ? null : (ConditionRunOn)pass.Conditions[i].Rule.RunOn switch
    {
        ConditionRunOn.Reference => pass.Conditions[i].Reference?.ToString(),
        ConditionRunOn.QuestAlias => pass.Source.Alias?.Invoke((int)row.Unknown3)?.Ref?.ToString(),
        ConditionRunOn.Target => pass.Source.Target?.Ref?.ToString(),
        _ => null,
    };
}

internal static class TeammateRows
{
    // Constraint: runs after ContextRows, which clears Reference rows whose target is Unknown, so a live teammate answer must be written after that cleanup.
    public static void Fill(ConditionPassContext pass)
    {
        var asked = Enumerable.Range(0, pass.Values.Length).Where(i => pass.Conditions[i].Source is not null && pass.Conditions[i].Row is not null).ToArray();
        var values = asked.Select(i => pass.Values[i]).ToArray();
        TeammateConditions.Fill(asked.Select(i => pass.Conditions[i].Rule).ToArray(), values, pass.Store, k => AskedReference(pass, asked[k]),
            k => pass.Conditions[asked[k]].ComparisonGlobal is { } global ? pass.Store.GlobalValue(global) : null);
        for (int k = 0; k < asked.Length; k++) pass.Values[asked[k]] = values[k];
    }

    // Invariant: the speaker is keyed by its reference here, because NpcKey is the base form and the teammate roster holds references.
    private static string? AskedReference(ConditionPassContext pass, int i)
    {
        if (pass.Conditions[i].Row is not { } row) return null;
        var reference = (ConditionRunOn)pass.Conditions[i].Rule.RunOn switch
        {
            ConditionRunOn.Reference => pass.Conditions[i].Reference,
            ConditionRunOn.QuestAlias => pass.Source.Alias?.Invoke((int)row.Unknown3)?.Ref,
            ConditionRunOn.Target => pass.Source.Target?.Ref,
            _ => null,
        };
        if (reference is null && pass.Targets[i] == ConditionTarget.Player) return LiveStateStore.PlayerKey;
        if (reference is null && pass.Targets[i] == ConditionTarget.Npc) reference = pass.Source.NpcRef ?? pass.Source.Npc.Ref;
        return reference is { } held ? held == pass.Source.PlayerRef ? LiveStateStore.PlayerKey : TeammateConditions.KeyOf(held) : null;
    }
}

internal static class TargetKeyRows
{
    // Invariant: the game puts the line's target in HasKey's empty parameter, so the row asks whether the subject holds the key to the target's lock.
    public static void Fill(ConditionPassContext pass)
    {
        for (int i = 0; i < pass.Values.Length; i++)
        {
            var c = pass.Conditions[i];
            if (!AsksTargetKey(pass, i) || pass.Source.Target?.Ref is not { } aimedAt || pass.Store.Locks is not { } locks || !locks.TryKey(aimedAt.ToString(), out var key))
                continue;
            var holder = pass.Targets[i] == ConditionTarget.Player || pass.SpeakerIsPlayer ? LiveStateStore.PlayerKey : pass.NpcKey;
            var held = key is { } item ? pass.Store.Actor(holder)?.Items?.Invoke(item) : 0;
            if (held is { } count)
                pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, count > 0 ? 1 : 0, () => c.ComparisonGlobal is { } global ? pass.Store.GlobalValue(global) : null);
        }
    }

    private static bool AsksTargetKey(ConditionPassContext pass, int i)
    {
        var c = pass.Conditions[i];
        return c.Rule.Function == ConditionFunctions.HasKey && c.Row is { Param1: 0, Param2: 0 }
            && (ConditionRunOn)c.Rule.RunOn == ConditionRunOn.Subject && pass.Targets[i] != ConditionTarget.Unknown
            && (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) == 0;
    }
}
