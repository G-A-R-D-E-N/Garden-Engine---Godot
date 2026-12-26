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
        if (pass.RowSubjectKeys[i] is { } resolvedKey) return pass.Store.Actor(resolvedKey);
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
        const byte paramFlags = OpenCommonwealth.Services.Conditions.CtdaEvaluator.FlagUseAliases
            | OpenCommonwealth.Services.Conditions.CtdaEvaluator.FlagUsePackageData;
        if ((c.Rule.Function == ConditionFunctions.HasPerk || c.Rule.Function == ConditionFunctions.DialogueHasPerk)
            && pass.Targets[i] == ConditionTarget.Player && c.Param is { } perk
            && (c.Rule.FlagsByte & paramFlags) == 0 && pass.Source.PlayerHasPerk is { } has)
            pass.Values[i] = RadicleCtdaAdapter.InputResolved(c.Rule, has(perk) ? 1 : 0, () => ComparisonValue(pass, c));
    }
}

internal static class LockRows
{
    public static void Fill(ConditionPassContext pass) =>
        LockConditions.Fill(pass.Conditions.Select(c => c.Rule).ToArray(), pass.Values, pass.Store.Locks, i => LockedRef(pass, i),
            i => pass.Conditions[i].ComparisonGlobal is { } global ? pass.Store.GlobalValue(global) : null);

    // Constraint: runs after ContextRows, because an alias, reference or target subject need not be the speaker or the player. A Target row stays unknown unless the line was given a target.
    private static string? LockedRef(ConditionPassContext pass, int i) => pass.Conditions[i].Row is not { } row ? null
        : pass.RowSubjectRefs[i]?.ToString() ?? (ConditionRunOn)pass.Conditions[i].Rule.RunOn switch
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
        var reference = pass.RowSubjectRefs[i] ?? (ConditionRunOn)pass.Conditions[i].Rule.RunOn switch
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

internal static class DialogueStateRows
{
    public static void Fill(ConditionPassContext pass)
    {
        var dialogue = pass.Source.Dialogue ?? pass.Store.Dialogue;
        for (int i = 0; i < pass.Values.Length; i++)
        {
            if (pass.Values[i].Known) continue;
            var c = pass.Conditions[i];
            if ((c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0) continue;
            if (TryEvaluate(pass, dialogue, i, c, out var value))
                pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, value, () => ContextRows.ComparisonValue(pass, c));
        }
    }

    private static bool TryEvaluate(ConditionPassContext pass, IDialogueConditionState? dialogue, int i, InfoCondition c, out double value)
    {
        var fn = c.Rule.Function;
        if (ConditionFunctions.IsPlayerListening is { } listening && fn == listening)
        {
            var radius = BitConverter.Int32BitsToSingle(c.RawParam1);
            value = dialogue is not null && dialogue.IsPlayerListening(radius) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.IsTalking is { } talking && fn == talking)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            value = dialogue is not null && dialogue.IsTalking(actor) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.IsInDialogueWithPlayer is { } inDialogue && fn == inDialogue)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            value = dialogue is not null && dialogue.IsInDialogueWithPlayer(actor) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.IsPlayerInConversation is { } inConversation && fn == inConversation)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            value = dialogue is not null && dialogue.IsPlayerInConversation(actor) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.IsMyDialogueTargetPlayer is { } targetPlayer && fn == targetPlayer)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            var target = dialogue?.DialogueTargetOf(actor);
            value = target is not null && IsPlayerKey(pass, target) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.IsMyDialogueTargetActor is { } targetActor && fn == targetActor)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            var target = dialogue?.DialogueTargetOf(actor);
            value = target is not null && (IsPlayerKey(pass, target) || dialogue!.IsActorReference(target)) ? 1.0 : 0.0;
            return true;
        }
        if (ConditionFunctions.GetMyDialogueTargetDistance is { } targetDistance && fn == targetDistance)
        {
            if (SubjectRefKey(pass, i) is not { } actor) { value = 0.0; return false; }
            var target = dialogue?.DialogueTargetOf(actor);
            value = target is not null && dialogue!.Distance(actor, target) is { } distance && double.IsFinite(distance) ? distance : 0.0;
            return true;
        }
        value = 0.0;
        return false;
    }

    private static string? SubjectRefKey(ConditionPassContext pass, int i)
    {
        if (pass.RowSubjectRefs[i] is { } resolved)
            return resolved.ToString();
        var c = pass.Conditions[i];
        var runOn = (ConditionRunOn)c.Rule.RunOn;
        if (runOn == ConditionRunOn.Reference)
            return c.Reference?.ToString() ?? (c.ReferenceIsPlayer ? PlayerRefKey(pass) : null);
        if (runOn == ConditionRunOn.QuestAlias && c.Row is { } row)
            return pass.Source.Alias?.Invoke((int)row.Unknown3)?.Ref?.ToString();
        if (runOn == ConditionRunOn.Target && pass.Source.Target?.Ref is { } targetRef)
            return targetRef.ToString();
        if (pass.Targets[i] == ConditionTarget.Player)
            return PlayerRefKey(pass);
        if (pass.Targets[i] == ConditionTarget.Npc)
            return (pass.Source.NpcRef ?? pass.Source.Npc.Ref)?.ToString();
        return null;
    }

    private static string PlayerRefKey(ConditionPassContext pass) =>
        pass.Source.PlayerRef?.ToString() ?? Papyrus.Scenes.SceneRuntime.PlayerRefKey;

    private static bool IsPlayerKey(ConditionPassContext pass, string key) =>
        string.Equals(key, PlayerRefKey(pass), StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, LiveStateStore.PlayerKey, StringComparison.OrdinalIgnoreCase);
}

internal static class GeneratedLiveRows
{
    public static void Fill(ConditionPassContext pass, Func<FormKey, FormKey, bool?>? cellIsIn)
    {
        for (int i = 0; i < pass.Values.Length; i++)
        {
            if (pass.Values[i].Known) continue;
            var c = pass.Conditions[i];
            if (c.Row is not { } row || (c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0) continue;
            if (!GeneratedCtdaEvaluators.IsLiveBacked(c.Rule.Function)) continue;

            var (subjectKey, subjectRefKey) = ResolveSubject(pass, i, c, row);
            var dialogue = pass.Source.Dialogue ?? pass.Store.Dialogue;
            var inDialogueWithPlayer = dialogue is not null
                && subjectRefKey is { Length: > 0 }
                && dialogue.IsInDialogueWithPlayer(subjectRefKey);
            var ctx = new CtdaEvalContext(
                pass.Store,
                subjectKey,
                c.Param,
                c.RawParam1,
                c.Param2,
                pass.Source.Quest,
                InDialogueWithPlayer: inDialogueWithPlayer,
                Quests: pass.Store.CurrentQuests,
                Aliases: pass.Store.CurrentAliases,
                Param2String: row.Parameter2String,
                FormListMembers: c.Members,
                CellIsIn: cellIsIn,
                SubjectRefKey: subjectRefKey,
                Param1String: row.Parameter1String);

            if (GeneratedCtdaEvaluators.TryEvaluateLive(c.Rule.Function, in ctx, out var liveValue))
                pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, liveValue, () => ContextRows.ComparisonValue(pass, c));
        }
    }

    private static (string? SubjectKey, string? SubjectRefKey) ResolveSubject(ConditionPassContext pass, int i, InfoCondition c, RadicleCondition row)
    {
        if (pass.RowSubjectKeys[i] is { } resolvedKey)
            return (resolvedKey, pass.RowSubjectRefs[i]?.ToString() ?? pass.Store.Actor(resolvedKey)?.Ref?.ToString());
        if (pass.Targets[i] == ConditionTarget.Npc)
            return (pass.NpcKey, (pass.Source.NpcRef ?? pass.Source.Npc.Ref)?.ToString());
        if (pass.Targets[i] == ConditionTarget.Player)
            return (LiveStateStore.PlayerKey, pass.Source.PlayerRef?.ToString() ?? Papyrus.Scenes.SceneRuntime.PlayerRefKey);
        if (pass.OwnSubject[i])
        {
            var key = (ConditionRunOn)c.Rule.RunOn == ConditionRunOn.Target
                ? pass.TargetKey
                : pass.AliasKeys.GetValueOrDefault((int)row.Unknown3);
            return (key, key is not null ? pass.Store.Actor(key)?.Ref?.ToString() : null);
        }
        if ((ConditionRunOn)c.Rule.RunOn == ConditionRunOn.Reference && c.Reference is { } refForm)
            return ("ref:" + refForm, refForm.ToString());
        return (null, null);
    }
}

public static class MountFlightRows
{
    public static bool Answers(ushort functionId) =>
        (ConditionFunctions.IsRidingMount is { } riding && functionId == riding)
        || (ConditionFunctions.GetIsFlying is { } flying && functionId == flying)
        || (ConditionFunctions.GetFlyingState is { } flightState && functionId == flightState)
        || (ConditionFunctions.IsPlayerRiding is { } playerRiding && functionId == playerRiding);

    public static bool TryEvaluate(ushort functionId, ActorFacts? subject, ActorFacts? player, out double value)
    {
        if (ConditionFunctions.IsPlayerRiding is { } playerRiding && functionId == playerRiding)
        {
            if (player?.IsRidingMount is { } pr) { value = pr ? 1.0 : 0.0; return true; }
            value = 0.0;
            return false;
        }
        if (ConditionFunctions.IsRidingMount is { } riding && functionId == riding)
        {
            if (subject?.IsRidingMount is { } r) { value = r ? 1.0 : 0.0; return true; }
            value = 0.0;
            return false;
        }
        if (ConditionFunctions.GetIsFlying is { } flying && functionId == flying)
        {
            if (subject?.IsFlying is { } f) { value = f ? 1.0 : 0.0; return true; }
            value = 0.0;
            return false;
        }
        if (ConditionFunctions.GetFlyingState is { } flightState && functionId == flightState)
        {
            if (subject?.FlyingState is { } st) { value = st; return true; }
            value = 0.0;
            return false;
        }
        value = 0.0;
        return false;
    }

    internal static void Fill(ConditionPassContext pass)
    {
        var player = pass.Store.Actor(LiveStateStore.PlayerKey);
        for (int i = 0; i < pass.Values.Length; i++)
        {
            if (pass.Values[i].Known) continue;
            var c = pass.Conditions[i];
            if ((c.Rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0) continue;
            if (!Answers(c.Rule.Function)) continue;
            var subjectKey = SubjectKey(pass, i, c);
            var subject = subjectKey is not null ? pass.Store.Actor(subjectKey) : null;
            if (TryEvaluate(c.Rule.Function, subject, player, out var value))
                pass.Values[i] = RadicleCtdaAdapter.Input(c.Rule, value, () => ContextRows.ComparisonValue(pass, c));
        }
    }

    private static string? SubjectKey(ConditionPassContext pass, int i, InfoCondition c)
    {
        if (pass.RowSubjectKeys[i] is { } resolved) return resolved;
        if (pass.Targets[i] == ConditionTarget.Npc) return pass.NpcKey;
        if (pass.Targets[i] == ConditionTarget.Player) return LiveStateStore.PlayerKey;
        if (pass.OwnSubject[i] && c.Row is { } row)
            return (ConditionRunOn)c.Rule.RunOn == ConditionRunOn.Target ? pass.TargetKey : pass.AliasKeys.GetValueOrDefault((int)row.Unknown3);
        return null;
    }
}
