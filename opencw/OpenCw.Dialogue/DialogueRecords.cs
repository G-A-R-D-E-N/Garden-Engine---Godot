using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus;
using static OpenCommonwealth.ConditionFunctions;
using QuestState = OpenCommonwealth.Services.Papyrus.Quest.QuestState;

namespace OpenCommonwealth.Services.Dialogue;

public sealed record InfoCondition(ConditionRule Rule, FormKey? Param, FormKey? ComparisonGlobal, int Param2 = 0, bool ReferenceIsPlayer = false,
    IReadOnlyList<FormKey>? Members = null, int RawParam1 = 0, Radicle.Interop.Record? Source = null, RadicleCondition? Row = null, FormKey? Reference = null);

public sealed record InfoResult(int? StageOnBegin, int? StageOnEnd, bool HasVmad, string? StartScenePhase = null, InfoVmadParse? Vmad = null)
{
    public static readonly InfoResult None = new(null, null, false);

    public bool Any => StageOnBegin is not null || StageOnEnd is not null || HasVmad;
}

public enum ConditionTarget
{
    Unknown,
    Npc,
    Player,
}

public readonly record struct InfoGroupLevel(FormKey Key, ushort Flags);

public sealed record DialogueInfoData(FormKey Key, DialogueInfo Info, IReadOnlyList<string?> Texts, string? Prompt,
    IReadOnlyList<InfoCondition> Conditions, FormKey? Quest = null, bool PlayerSpoken = false, InfoResult? Result = null,
    ushort? GroupFlags = null, IReadOnlyList<InfoGroupLevel>? GroupChain = null);

public sealed record DialogueTopicData(FormKey Key, string? Name, byte Category, string Subtype, float Priority,
    IReadOnlyList<DialogueInfoData> Infos, bool DoAllBeforeRepeating = false);

public enum SceneBranch
{
    Positive,
    Negative,
    Neutral,
    Question,
}

public sealed record SceneOption(SceneBranch Branch, DialogueTopicData Player, DialogueTopicData? Reply);

public sealed record ScenePhaseData(string? Name, IReadOnlyList<InfoCondition> StartConditions, IReadOnlyList<SceneOption> Options, DialogueTopicData? NpcTopic);

public sealed record SceneData(FormKey Key, IReadOnlyList<ScenePhaseData> Phases);

public enum SpeechTint
{
    None,
    Yellow,
    Orange,
    Red,
}

public interface IDialogueRecords
{
    string SpeakerName(FormKey npc);

    FormKey? VoiceType(FormKey npc);

    IReadOnlyList<DialogueTopicData> Topics(FormKey npc);

    IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference) => Topics(npc);

    IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference, PackageTopic? named) => Topics(npc, reference);

    bool Eligible(FormKey npc, DialogueInfoData info);

    string? WhyNot(FormKey npc, DialogueInfoData info) => null;

    string? ResultActions(DialogueInfoData info) => null;

    DialogueCameraSettings CameraSettings => DialogueCameraSettings.Default;

    bool Eligible(FormKey npc, FormKey? reference, DialogueInfoData info) => Eligible(npc, info);

    string? WhyNot(FormKey npc, FormKey? reference, DialogueInfoData info) => WhyNot(npc, info);

    SceneData? SceneOf(FormKey scene) => null;

    bool PhaseOpen(FormKey npc, FormKey? reference, SceneData scene, ScenePhaseData phase) => true;

    // Requires: called once for each line the player picks, before any reply to it is selected.
    bool? ChooseLine(DialogueTopicData topic, DialogueInfoData info) => null;

    int ChallengeDifficulty(DialogueInfoData info) => 0;

    SpeechTint SpeechTintOf(DialogueInfoData info) => SpeechTint.None;

    double? DialogueMaxDistanceFo4Units => null;

    void Said(DialogueInfoData info) { }
}

public static partial class DialogueRules
{
    public static double? ResolveMaxDistanceFo4Units(double? dialogueMax, double? pipboyMax, double? engineDefault) =>
        new[] { dialogueMax, pipboyMax, engineDefault }.FirstOrDefault(v => v is { } x && double.IsFinite(x) && x > 0.0);

    public static bool IsSceneSpeakerOutOfRange(bool speakerLoaded, double distanceMeters, double? maxFo4Units, double fo4UnitsPerMeter) =>
        !speakerLoaded || (maxFo4Units is { } max && max > 0.0 && double.IsFinite(distanceMeters) && distanceMeters * fo4UnitsPerMeter > max);

    public const ushort InfoSayOnce = 0x4;
    public const ushort InfoNoSaidMark = 0x10;
    public const ushort GroupMarksSaid = 0x100;
    public const ushort GroupRepeats = 0x800;

    private static readonly Lazy<IReadOnlyList<EditorSchemaFlagEntry>> ReplyFlags =
        new(() => EditorSchemas.FlagTable("dialogueReplyFlags") ?? []);

    public static ushort InfoRandom => ReplyFlag("Random");
    public static ushort InfoNeedsActivation => ReplyFlag("Only the player can start the child replies");
    public static ushort InfoRandomEnd => ReplyFlag("Random end");

    private static ushort ReplyFlag(string label) =>
        (ushort)ReplyFlags.Value.FirstOrDefault(flag => flag.Label == label).Bit;

    // Invariant: lines are in record order; a group's members are judged together at the place of its first member.
    public static DialogueInfoData? SelectLine(IReadOnlyList<DialogueInfoData> lines, Func<DialogueInfoData, bool> eligible,
        Func<int, int> roll, SaidLines? round = null, Func<DialogueInfoData, bool>? preferred = null, SaidLines? groups = null)
    {
        if (round is null) return SelectPreferred(lines, eligible, preferred, roll, groups);
        if (SelectPreferred(lines, line => !round.InRound(line.Key) && eligible(line), preferred, roll, groups) is { } fresh) return fresh;
        if (SelectPreferred(lines, eligible, preferred, roll, groups) is not { } again) return null;
        round.NewRound(lines.Select(line => line.Key));
        return again;
    }

    private static DialogueInfoData? SelectPreferred(IReadOnlyList<DialogueInfoData> lines, Func<DialogueInfoData, bool> eligible,
        Func<DialogueInfoData, bool>? preferred, Func<int, int> roll, SaidLines? groups) =>
        (preferred is null ? null : SelectFrom(lines, line => eligible(line) && preferred(line), roll, 0, groups))
        ?? SelectFrom(lines, eligible, roll, 0, groups);

    private static (bool IsGroup, FormKey Key, ushort Flags) GroupAtDepth(DialogueInfoData line, int depth)
    {
        if (line.GroupChain is { Count: > 0 } chain)
        {
            if (depth < chain.Count)
                return (true, chain[depth].Key, chain[depth].Flags);
            return (false, line.Key, line.Info.Flags ?? 0);
        }
        if (depth == 0 && line.GroupFlags is { } flags && line.Info.InfoGroup is { } group)
            return (true, group, flags);
        return (false, line.Key, line.Info.Flags ?? 0);
    }

    private static DialogueInfoData? SelectFrom(IReadOnlyList<DialogueInfoData> lines, Func<DialogueInfoData, bool> eligible,
        Func<int, int> roll, int depth, SaidLines? groups)
    {
        var pool = new List<(bool Group, List<DialogueInfoData> Lines, IEnumerable<FormKey>? Spent)>();
        foreach (var unit in lines.GroupBy(line => GroupAtDepth(line, depth).Key))
        {
            var held = unit.Where(eligible).ToList();
            if (held.Count == 0) continue;
            var (group, _, flags) = GroupAtDepth(unit.First(), depth);
            bool random = (flags & InfoRandom) != 0;
            if (pool.Count > 0 && !random) break;
            IEnumerable<FormKey>? spent = null;
            if (group && groups is not null && (flags & GroupRepeats) == 0)
            {
                var unsaid = held.Where(line => !groups.HeldInGroup(line.Key)).ToList();
                if (unsaid.Count > 0) held = unsaid;
                else spent = unit.Select(line => line.Key);
            }
            pool.Add((group, held, spent));
            if (!random || (flags & InfoRandomEnd) != 0) break;
        }
        if (pool.Count == 0) return null;
        var picked = pool[pool.Count == 1 ? 0 : roll(pool.Count)];
        if (picked.Spent is { } spentLines) groups!.EmptyGroup(spentLines);
        return picked.Group ? SelectFrom(picked.Lines, _ => true, roll, depth + 1, groups) : picked.Lines[0];
    }

    public static bool AddressesBy(ushort function) => function == GetIsID || function == GetIsRace || function == GetIsVoiceType;

    public static IEnumerable<FormKey> OwnersOf(FormKey? speaker, IEnumerable<InfoCondition> conditions)
    {
        var owners = new HashSet<FormKey>();
        if (speaker is { } own)
            owners.Add(own);
        foreach (var c in conditions.Where(c => AddressesBy(c.Rule.Function) && (ConditionRunOn)c.Rule.RunOn != ConditionRunOn.Reference && !Excludes(c)))
        {
            if (c.Members is { } members)
                owners.UnionWith(members);
            else if (c.Param is { } param)
                owners.Add(param);
        }
        return owners;
    }

    public static bool KeepsOwnerless(FormKey? speaker, IReadOnlyList<InfoCondition> conditions, bool hasQuest) =>
        hasQuest && !OwnersOf(speaker, conditions).Any() && conditions.Any(c => c.Rule.Function == GetIsAliasRef && !Excludes(c));

    public static bool TakesQuestConditions(FormKey? speaker, IReadOnlyList<InfoCondition> conditions, bool questAsksCrimeGold = false) =>
        questAsksCrimeGold || KeepsOwnerless(speaker, conditions, true) || (!OwnersOf(speaker, conditions).Any() && conditions.Any(c => CrimeGoldConditions.Answers(c.Rule.Function)));

    public static List<DialogueCondition> EndingGroup(IEnumerable<DialogueCondition> rows)
    {
        var closed = rows.ToList();
        if (closed.Count > 0) closed[^1] = closed[^1] with { FlagsByte = (byte)(closed[^1].FlagsByte & ~FlagOr) };
        return closed;
    }

    // Invariant: a row excludes when it holds for a non-match; a row whose operands are unknown here is never called an exclusion.
    public static bool Excludes(InfoCondition condition) =>
        (condition.Rule.FlagsByte & (FlagUseGlobal | FlagsNeedingMoreContext)) == 0 && Holds(condition.Rule, 0);

    private static bool Holds(ConditionRule rule, double value) =>
        RadicleCtdaAdapter.Evaluate([rule], [new ConditionInput(true, value, false, 0, rule.RunOn, rule.Reference)]).Verdict == RuleVerdict.True;

    // Requires: ordinal is the position Radicle listed the entry in, so entries gathered under several owners keep their record order.
    public static IReadOnlyList<T> InRecordOrder<T>(IEnumerable<T> entries, Func<T, int> ordinal) => entries.Distinct().OrderBy(ordinal).ToList();

    public static FormKey? AliasSubjectRef(FormKey npc, FormKey? placedRef, bool isPlayer, FormKey? playerRef) =>
        isPlayer ? playerRef : placedRef ?? npc;

    public static bool CanPassAliasConditions(IReadOnlyList<InfoCondition> conditions, Func<InfoCondition, bool?> resolveAlias)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(resolveAlias);
        bool groupPossible = false;
        for (int i = 0; i < conditions.Count; i++)
        {
            var c = conditions[i];
            if (c.Rule.Function != GetIsAliasRef || (c.Rule.FlagsByte & (FlagUseGlobal | FlagsNeedingMoreContext)) != 0)
            {
                groupPossible = true;
            }
            else if (resolveAlias(c) is { } matched && Holds(c.Rule, matched ? 1 : 0))
            {
                groupPossible = true;
            }
            bool closesGroup = (c.Rule.FlagsByte & 0x01) == 0 || i + 1 == conditions.Count;
            if (closesGroup)
            {
                if (!groupPossible)
                    return false;
                groupPossible = false;
            }
        }
        return true;
    }

    // Invariant: an INFO with no response of its own speaks its shared INFO's responses, and their text is read from the record that stores them.
    public static (TRecord Source, DialogueInfo Info) WithSharedResponses<TRecord>(TRecord own, DialogueInfo info,
        Func<FormKey, (TRecord Record, DialogueInfo Info)?> read)
    {
        if (info.Responses.Count > 0 || info.SharedInfo is not { } key || read(key) is not { } shared || shared.Info.Responses.Count == 0)
            return (own, info);
        return (shared.Record, info with { Responses = shared.Info.Responses });
    }

    public static (DialogueInfo Info, List<string?> Texts) ResponsesOf<TRecord>(TRecord own, DialogueInfo info,
        Func<FormKey, (TRecord Record, DialogueInfo Info)?> read, Func<TRecord, DialogueText, string?> textOf)
    {
        var (source, spoken) = WithSharedResponses(own, info, read);
        return (spoken, spoken.Responses.Select(r => textOf(source, r.Text)).ToList());
    }

    public static InfoCondition ConditionFrom(DialogueCondition c, RadicleTypedCondition typed,
        Func<FormKey, IReadOnlyList<FormKey>?> listMembers, Radicle.Interop.Record? source = null)
    {
        var rule = new ConditionRule(c.FlagsByte, c.ComparisonRaw, c.Function, c.RunOn, c.Reference);
        var param = FormOf(typed.Param1);
        var comparison = FormOf(typed.Comparison);
        var members = param is { } listed && AddressesBy(c.Function) ? listMembers(listed) : null;
        bool referenceIsPlayer = (ConditionRunOn)c.RunOn == ConditionRunOn.Reference
            && string.Equals(FormOf(typed.Reference)?.ToString(), Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase);
        return new InfoCondition(rule, param, comparison, c.Param2, referenceIsPlayer, members, c.Param1, source, source is null ? null : ToRadicle(c), FormOf(typed.Reference));
    }

    public static bool Admits(FormKey npc, DialogueInfoData info, IQuestState? quests) =>
        (info.Info.Speaker is not { } speaker || speaker == npc) && QuestAllows(quests, info.Quest);

    public static bool SharesVoice(FormKey npc, FormKey? infoSpeaker, Func<FormKey, FormKey?> voiceOf) =>
        infoSpeaker is { } recorded && recorded != npc && voiceOf(recorded) is { } voice && voiceOf(npc) == voice;

    public static FormKey SpeakerOf(FormKey actor, FormKey? infoSpeaker, bool sceneLine, bool actorIsPlayer, bool onRadio) =>
        sceneLine && actorIsPlayer && !onRadio && infoSpeaker is { } recorded ? recorded : actor;

    public static FormKey? VoiceOnlySpeaker(FormKey actor, IReadOnlyList<FormKey?> infoSpeakers) =>
        infoSpeakers.Count > 0 && infoSpeakers[0] is { } voiced && voiced != actor && infoSpeakers.All(s => s == voiced) ? voiced : null;

    public static string FallbackPlayerSpeakerName(string? resolved, bool actorIsPlayer, bool speakerMatchesActor, string? playerName, string defaultPlayerName) =>
        !string.IsNullOrWhiteSpace(resolved)
            ? resolved
            : actorIsPlayer && speakerMatchesActor
                ? (!string.IsNullOrWhiteSpace(playerName) ? playerName.Trim() : defaultPlayerName)
                : "";

    public static bool QuestAllows(IQuestState? state, FormKey? quest) =>
        state is null || quest is null || state.StateOf(quest.Value) == QuestState.Running;

    public static bool IsPlayerSpoken(bool playerTopic, bool named, bool prompted, string subtype, IReadOnlyList<InfoCondition> conditions, FormKey? player) =>
        (playerTopic && (named || prompted)) || GreetsAsPlayer(subtype, conditions, player);

    public static bool GreetsAsPlayer(string subtype, IReadOnlyList<InfoCondition> conditions, FormKey? player) =>
        subtype == "GREE" && player is { } pc && conditions.Any(c =>
            c.Rule.Function == GetIsID && (ConditionRunOn)c.Rule.RunOn == ConditionRunOn.Subject && c.Param == pc && !Excludes(c));

    public static ConditionTarget TargetOf(uint runOn, bool referenceIsPlayer, bool playerSpoken) => (ConditionRunOn)runOn switch
    {
        ConditionRunOn.Subject => playerSpoken ? ConditionTarget.Player : ConditionTarget.Npc,
        ConditionRunOn.Target => playerSpoken ? ConditionTarget.Npc : ConditionTarget.Player,
        ConditionRunOn.Reference => referenceIsPlayer ? ConditionTarget.Player : ConditionTarget.Unknown,
        _ => ConditionTarget.Unknown,
    };

    [GeneratedRegex("[a-z][A-Z]")]
    private static partial Regex LowerThenUpper();

    public static string? MenuName(string? name, string? editorId)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("***", StringComparison.Ordinal))
            return null;
        if (editorId is { Length: > 0 } && string.Equals(name, editorId, StringComparison.OrdinalIgnoreCase))
            return null;
        return !name.Any(char.IsWhiteSpace) && (name.Contains('_') || name.Any(char.IsDigit) || LowerThenUpper().IsMatch(name)) ? null : name;
    }

    public static (IReadOnlyList<InfoCondition> Conditions, FormKey? Speaker) WithGroupHead(
        IReadOnlyList<InfoCondition> own, FormKey? speaker, IReadOnlyList<InfoCondition>? headConditions, FormKey? headSpeaker) =>
        headConditions is null ? (own, speaker) : (headConditions.Concat(own).ToList(), speaker ?? headSpeaker);
}
