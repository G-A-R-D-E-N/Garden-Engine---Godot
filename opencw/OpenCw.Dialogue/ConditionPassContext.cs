using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal sealed class ConditionPassContext
{
    public ConditionPassContext(LiveStateStore store, IReadOnlyList<InfoCondition> conditions, bool playerSpoken, DialogueSource source)
    {
        Store = store;
        Conditions = conditions;
        PlayerSpoken = playerSpoken;
        Source = source;
        Values = new ConditionInput[conditions.Count];
        Targets = conditions.Select(c => DialogueRules.TargetOf(c.Rule.RunOn, c.ReferenceIsPlayer, playerSpoken)).ToArray();
        OwnSubject = new bool[conditions.Count];
        RowSubjectKeys = new string?[conditions.Count];
        RowSubjectRefs = new FormKey?[conditions.Count];
        RowTargetRefs = new FormKey?[conditions.Count];
        NpcKey = DialogueConditionValues.NpcKey(source.Npc);
        SpeakerIsPlayer = source.PlayerRef is { } playerRef && (source.NpcRef ?? source.Npc.Ref) == playerRef;
    }

    public LiveStateStore Store { get; }
    public IReadOnlyList<InfoCondition> Conditions { get; }
    public bool PlayerSpoken { get; }
    public DialogueSource Source { get; }
    public ConditionInput[] Values { get; }
    public ConditionTarget[] Targets { get; }
    public bool[] OwnSubject { get; }
    public string?[] RowSubjectKeys { get; }
    public FormKey?[] RowSubjectRefs { get; }
    public FormKey?[] RowTargetRefs { get; }
    public string NpcKey { get; }
    public bool SpeakerIsPlayer { get; }
    public Dictionary<int, string> AliasKeys { get; } = new();
    public string? TargetKey { get; set; }
    public Dictionary<(uint RunOn, FormKey? Reference, int Param3), string?> ResolvedSubjects { get; } = new();
    public IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? Lists { get; set; }
    public IConditionLiveState State { get; set; } = null!;

    public bool Facts(int i) => !ConditionFunctions.IsQuestFunction(Conditions[i].Rule.Function);

    public bool AsksSex(ConditionTarget target) => Enumerable.Range(0, Values.Length).Any(i =>
        (Conditions[i].Rule.Function == ConditionFunctions.GetIsSex || Conditions[i].Rule.Function == ConditionFunctions.SameSexAsPC) && Targets[i] == target);

    public string KeyOf(FormKey held) => held == Source.PlayerRef ? LiveStateStore.PlayerKey : held == (Source.NpcRef ?? Source.Npc.Ref) ? NpcKey : "ref:" + held;
}

internal static class ConditionSubjects
{
    private readonly record struct BaseSubjects(
        string BaseSubjectKey,
        FormKey? BaseSubjectRef,
        string BaseTargetKey,
        FormKey? BaseTargetRef,
        ActorFacts? BaseTargetFacts,
        FormKey? PlayerRef);

    private readonly record struct ResolvedRow(
        string? SubjectKey,
        FormKey? SubjectRef,
        string? TargetKey,
        FormKey? TargetRef,
        ActorFacts? Facts,
        bool OwnSubject);

    private delegate ResolvedRow SubjectResolver(ConditionPassContext pass, InfoCondition condition, int param3, BaseSubjects b);

    private static readonly Dictionary<ConditionRunOn, SubjectResolver> RunOnResolvers = new()
    {
        [ConditionRunOn.Subject] = (_, _, _, b) =>
            new(b.BaseSubjectKey, b.BaseSubjectRef, b.BaseTargetKey, b.BaseTargetRef, null, false),
        [ConditionRunOn.Target] = (pass, _, _, b) =>
        {
            var subjectKey = b.BaseTargetKey;
            var own = false;
            if (b.BaseTargetFacts is { Ref: { } targetHeld })
            {
                pass.TargetKey = pass.KeyOf(targetHeld);
                subjectKey = pass.TargetKey;
                own = true;
            }
            return new(subjectKey, b.BaseTargetRef, b.BaseSubjectKey, b.BaseSubjectRef, null, own);
        },
        [ConditionRunOn.Reference] = (pass, condition, _, b) =>
        {
            if (condition.ReferenceIsPlayer)
                return new(LiveStateStore.PlayerKey, b.PlayerRef, b.BaseTargetKey, b.BaseTargetRef, null, false);
            if (condition.Reference is { } explicitRef)
            {
                var key = pass.KeyOf(explicitRef);
                var facts = pass.Source.RefLookup?.Invoke(explicitRef) ?? pass.Store.Actor(key);
                return facts is not null
                    ? new(key, explicitRef, b.BaseTargetKey, b.BaseTargetRef, facts, true)
                    : new(null, explicitRef, b.BaseTargetKey, b.BaseTargetRef, null, false);
            }
            return new(null, null, b.BaseTargetKey, b.BaseTargetRef, null, false);
        },
        [ConditionRunOn.CombatTarget] = (pass, _, _, b) =>
        {
            var facts = b.BaseSubjectRef is { } combatSrc ? pass.Source.CombatTarget?.Invoke(combatSrc) : null;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, b.BaseSubjectKey, b.BaseSubjectRef, facts, own);
        },
        [ConditionRunOn.LinkedReference] = (pass, _, param3, b) =>
        {
            var facts = b.BaseSubjectRef is { } linkSrc ? pass.Source.LinkedRef?.Invoke(linkSrc, unchecked((uint)param3)) : null;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, null, null, facts, own);
        },
        [ConditionRunOn.QuestAlias] = (pass, condition, param3, _) =>
        {
            var facts = condition.Row is not null ? pass.Source.Alias?.Invoke(param3) : null;
            var (key, held, own) = BindResolved(pass, facts);
            if (key is not null) pass.AliasKeys[param3] = key;
            return new(key, held, null, null, facts, own);
        },
        [ConditionRunOn.PackageData] = (pass, condition, param3, _) =>
        {
            var facts = condition.Row is not null ? pass.Source.PackageDataRef?.Invoke(param3) : null;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, null, null, facts, own);
        },
        [ConditionRunOn.EventData] = (pass, condition, param3, _) =>
        {
            var facts = condition.Row is not null ? pass.Source.EventRef?.Invoke(param3) : null;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, null, null, facts, own);
        },
        [ConditionRunOn.CommandTarget] = (pass, _, _, b) =>
        {
            var facts = pass.Source.CommandTarget;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, b.BaseTargetKey, b.BaseTargetRef, facts, own);
        },
        [ConditionRunOn.EventCameraRef] = (pass, _, _, b) =>
        {
            var facts = pass.Source.EventCameraRef;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, b.BaseTargetKey, b.BaseTargetRef, facts, own);
        },
        [ConditionRunOn.MyKiller] = (pass, _, _, b) =>
        {
            var facts = b.BaseSubjectRef is { } victimRef ? pass.Source.Killer?.Invoke(victimRef) : null;
            var (key, held, own) = BindResolved(pass, facts);
            return new(key, held, b.BaseTargetKey, b.BaseTargetRef, facts, own);
        },
    };

    public static void Resolve(ConditionPassContext pass)
    {
        var source = pass.Source;
        var npcRef = source.NpcRef ?? source.Npc.Ref;
        var playerRef = source.PlayerRef;
        var baseSubjectKey = pass.PlayerSpoken ? LiveStateStore.PlayerKey : pass.NpcKey;
        var baseSubjectRef = pass.PlayerSpoken ? playerRef : npcRef;
        var baseTargetFacts = source.Target;
        var baseTargetRef = baseTargetFacts?.Ref ?? (pass.PlayerSpoken ? npcRef : playerRef);
        var baseTargetKey = baseTargetFacts?.Ref is { } tRef
            ? pass.KeyOf(tRef)
            : (pass.PlayerSpoken ? pass.NpcKey : LiveStateStore.PlayerKey);
        if (baseTargetFacts is { Ref: { } heldTarget })
        {
            var tKey = pass.KeyOf(heldTarget);
            if (tKey != LiveStateStore.PlayerKey && tKey != pass.NpcKey) pass.Store.PutActor(tKey, baseTargetFacts);
        }

        var baseSubjects = new BaseSubjects(baseSubjectKey, baseSubjectRef, baseTargetKey, baseTargetRef, baseTargetFacts, playerRef);

        for (int i = 0; i < pass.Values.Length; i++)
        {
            var condition = pass.Conditions[i];
            var runOn = (ConditionRunOn)condition.Rule.RunOn;
            var param3 = condition.Row?.Unknown3 ?? 0;

            var row = RunOnResolvers.TryGetValue(runOn, out var resolve)
                ? resolve(pass, condition, param3, baseSubjects)
                : new ResolvedRow(null, null, baseTargetKey, baseTargetRef, null, false);

            var subjectKey = row.SubjectKey;
            var subjectRef = row.SubjectRef;
            var targetKey = row.TargetKey;
            var targetRef = row.TargetRef;
            var resolvedFacts = row.Facts;
            var ownSubject = row.OwnSubject;

            if (resolvedFacts is not null && subjectKey is not null
                && subjectKey != LiveStateStore.PlayerKey && subjectKey != pass.NpcKey)
            {
                pass.Store.PutActor(subjectKey, resolvedFacts);
            }

            if ((condition.Rule.FlagsByte & CtdaEvaluator.FlagSwapSubjectAndTarget) != 0
                && subjectKey is not null
                && targetKey is not null)
            {
                (subjectKey, targetKey) = (targetKey, subjectKey);
                (subjectRef, targetRef) = (targetRef, subjectRef);
                ownSubject = true;
            }

            pass.RowSubjectKeys[i] = subjectKey;
            pass.RowSubjectRefs[i] = subjectRef;
            pass.RowTargetRefs[i] = targetRef;
            pass.OwnSubject[i] = ownSubject;
            pass.Targets[i] = subjectKey == LiveStateStore.PlayerKey
                ? ConditionTarget.Player
                : subjectKey == pass.NpcKey
                    ? ConditionTarget.Npc
                    : ConditionTarget.Unknown;

            if ((condition.Rule.FlagsByte & CtdaEvaluator.FlagSwapSubjectAndTarget) == 0 && subjectKey is not null)
                pass.ResolvedSubjects[(condition.Rule.RunOn, condition.Reference, param3)] = subjectKey;
        }
    }

    private static (string? Key, FormKey? Ref, bool Own) BindResolved(ConditionPassContext pass, ActorFacts? facts)
    {
        if (facts is null) return (null, null, false);
        if (facts.Ref is { } held)
        {
            var key = pass.KeyOf(held);
            return (key, held, true);
        }
        return (null, null, false);
    }
}
