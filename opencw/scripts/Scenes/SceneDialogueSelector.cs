using Godot;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

internal readonly record struct SelectedSceneLine(DialogueInfoData Data, List<int> Spoken, string Speaker, FormKey? VoiceType, bool Recorded = false);

internal sealed class SceneLineQuery
{
    public required IRecordSource Source { get; init; }
    public required Record TopicRecord { get; init; }
    public required string SpeakerKey { get; init; }
    public required FormKey Npc { get; init; }
    public required QuestAliasResolver Aliases { get; init; }
    public required Func<FormKey?, FormKey> SpeakerOf { get; init; }
    public bool ActorIsPlayer { get; init; }
    public FormKey? AliasVoiceType { get; init; }
}

internal sealed class SceneDialogueSelector
{
    private readonly GameSession _session;
    private readonly CustomSceneTopics _customTopics = new();
    private RadicleDialogueRecords? _records;
    private int _recordsSession = -1;

    public SceneDialogueSelector(GameSession session)
    {
        _session = session;
    }

    public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions)
    {
        if (PlayRecordAccess.TryReadRecords<bool?>(records =>
            {
                var env = records.Environment;
                if (!GameLoader.TryParseKey(scene, out var key) || env.Winner(key) is not { } record) return null;
                return AllVmQuestVariables(conditions)
                    ? RadiclePackageSource.VmQuestConditionsHold(env, _session.Host, record, conditions)
                    : RecordsFor().SceneConditionsHold(record, conditions);
            }, out var holds, ex => GD.PushWarning($"SceneWorld.StartConditionsHold record read failed: {ex.Message}")) && holds is { } result)
            return result;
        GD.PushWarning($"[Scene] {scene}: its conditions could not be checked, so they count as not met.");
        return false;
    }

    public IReadOnlyList<CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions) =>
        PlayRecordAccess.TryReadRecords<IReadOnlyList<CtdaInput>?>(records =>
                GameLoader.TryParseKey(scene, out var key) && records.Environment.Winner(key) is { } record
                    ? FillVmVariables(records, record, conditions, RecordsFor().SceneConditionInputs(record, conditions))
                    : null,
            out var inputs, ex => GD.PushWarning($"SceneWorld.ConditionInputs record read failed: {ex.Message}")) ? inputs : null;

    private IReadOnlyList<CtdaInput>? FillVmVariables(IRecordSource source, Record record, IReadOnlyList<DialogueCondition> conditions, IReadOnlyList<Radicle.Interop.ConditionInput>? values)
    {
        var env = source.Environment;
        if (values is null) return null;
        var rows = conditions.Select(row => ConditionFunctions.ToRadicle(row)).ToArray();
        var rules = rows.Select(row => new Radicle.Interop.ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var copy = values.ToArray();
        RadiclePackageSource.FillVmQuestVariables(_session.Host, rows, env.ConditionParameters(record, rows), rules, copy);
        return copy.Select(RadicleCtdaAdapter.ToInput).ToList();
    }

    public List<Record>? OrderedCustomTopics(IRecordSource source, FormKey keywordKey)
    {
        var byKeyword = _customTopics.ByKeyword(source);
        if (!byKeyword.TryGetValue(keywordKey, out var candidates) || candidates.Count == 0)
            return null;
        return _customTopics.Order(candidates, source, _session);
    }

    public bool TrySelectLine(
        SceneLineQuery query,
        out SelectedSceneLine selected,
        out SpeechResult failure)
    {
        var source = query.Source;
        var env = source.Environment;
        var recordsSource = AsRecordSource(source);
        var reader = new RadicleRecordReader(recordsSource);
        var layer = RecordsFor();
        using var pinned = PinAliases(query.Aliases);
        var topicData = env.DialogueTopic(query.TopicRecord);
        var infos = env.TopicChildren(query.TopicRecord);
        FormKey? speakerRef = GameLoader.TryParseKey(query.SpeakerKey, out var parsedRef) ? parsedRef : null;
        var why = new List<string>();
        SelectedSceneLine? fallback = null;
        foreach (var info in infos)
        {
            var decoded = layer.GroupedLine(info, env.DialogueInfo(info)).Decoded;
            var who = query.SpeakerOf(decoded.Speaker);
            if (!query.ActorIsPlayer && DialogueRules.SharesVoice(query.Npc, decoded.Speaker, layer.VoiceType))
                decoded = decoded with { Speaker = query.Npc };
            var data = layer.SceneLineOf(info, decoded, topicData.Quest);
            if (!layer.Eligible(who, speakerRef, data)) { why.Add($"{data.Key}: {layer.WhyNot(who, speakerRef, data)}"); continue; }
            var spoken = new List<int>(data.Texts.Count);
            for (int i = 0; i < data.Texts.Count; i++)
                if (!string.IsNullOrWhiteSpace(data.Texts[i])) spoken.Add(i);
            if (spoken.Count == 0) { why.Add($"{data.Key}: no response text"); continue; }
            string speaker = (who == query.Npc ? SceneActorLookup.ResolveAliasDisplayName(query.Aliases, _session, source, query.SpeakerKey) : null)
                ?? NpcHeadParts.ResolveDisplayName(env, source.Strings, who)
                ?? layer.SpeakerName(who);
            var voiceKey = layer.VoiceType(who) ?? query.AliasVoiceType;
            var candidate = new SelectedSceneLine(data, spoken, speaker, voiceKey, who != query.Npc);
            if (HasVoiceAudio(recordsSource, reader, candidate, query.ActorIsPlayer && who == query.Npc))
            {
                selected = candidate;
                failure = default!;
                return true;
            }
            fallback ??= candidate;
        }
        if (fallback is { } unvoiced)
        {
            selected = unvoiced;
            failure = default!;
            return true;
        }
        selected = default;
        failure = new SpeechResult(SpeechStatus.NoLine, 0, infos.Count == 0 ? "the topic has no INFO" : "no INFO is eligible: " + string.Join("; ", why));
        return false;
    }

    internal bool WalkedBeyondSceneSpeaker(string speakerKey)
    {
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            return false;
        if (SceneActorLookup.FindActor(speakerKey)?.Node is not { } speaker || !GodotObject.IsInstanceValid(speaker) || !speaker.IsInsideTree())
            return false;
        double? maxFo4 = null;
        if (PlayRecordAccess.TryReadRecords(r => maxFo4 = RecordsFor().DialogueMaxDistanceFo4Units, ex => GD.PushWarning($"[Scene] dialogue distance unreadable: {ex.Message}")))
            return maxFo4 is { } max && player.GlobalPosition.DistanceTo(speaker.GlobalPosition) * (double)WorldScale.Fo4UnitsPerMeter > max;
        return false;
    }

    private static bool HasVoiceAudio(RecordSource records, IRecordReader reader, SelectedSceneLine line, bool isPlayerLine)
    {
        if (line.Spoken.Count == 0) return false;
        string? voiceTypeEditorId = isPlayerLine
            ? VoiceFiles.PlayerVoiceType(records)
            : line.VoiceType is { } vt
                ? SceneRecordReads.VoiceTypeEditorId(reader, RecordKey.Format(vt))
                : null;
        if (string.IsNullOrWhiteSpace(voiceTypeEditorId)) return false;
        var response = line.Data.Info.Responses[line.Spoken[0]];
        var voiceRef = new VoiceRef(line.Data.Key, response.Number, isPlayerLine ? null : line.VoiceType, isPlayerLine, line.Data.Info.SharedInfo);
        var candidates = VoiceFiles.Candidates(voiceRef, voiceTypeEditorId);
        return candidates.Count > 0 && GameAudio.HasVoice(candidates);
    }

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, FormKey?> questOf, Func<string, QuestState> stateOf)
    {
        var ordered = new List<T>(candidates.Count);
        List<T>? nonRunning = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            var topic = candidates[i];
            if (questOf(topic) is { } quest && stateOf(RecordKey.Format(quest)) == QuestState.Running)
                ordered.Add(topic);
            else
                (nonRunning ??= new List<T>()).Add(topic);
        }
        if (nonRunning is not null)
            ordered.AddRange(nonRunning);
        return ordered;
    }

    private static bool AllVmQuestVariables(IReadOnlyList<DialogueCondition> conditions)
    {
        for (int i = 0; i < conditions.Count; i++)
            if (conditions[i].Function != ConditionFunctions.GetVMQuestVariable) return false;
        return true;
    }

    internal IDisposable? PinAliases(QuestAliasResolver aliases)
    {
        var quests = SessionQuestState.From(_session);
        return DialogueBuildScope.Pin(quests, new LiveAliasState(aliases.Inspect, quests, new NpcDialogueBuild.BinderAliases(quests)));
    }

    private static RecordSource AsRecordSource(IRecordSource source) =>
        source as RecordSource ?? new RecordSource(source.Environment, source.Strings);

    internal RadicleDialogueRecords RecordsFor()
    {
        var session = PlayRecordAccess.RecordSessionId;
        if (_records is null || _recordsSession != session)
        {
            _records = DialogueRecordDoorway.Live(() => EnvironmentController.Active?.Clock.HourOfDay ?? 12.0);
            _recordsSession = session;
        }
        _records.Quests = SessionQuestState.From(_session);
        return _records;
    }

    internal List<SceneReply> Replies(SceneWorld world, string scene, int phase, FormKey npc, FormKey? reference)
    {
        using var read = new RecordReadScope();
        var records = RecordsFor();
        using var pinned = PinAliases(world.Aliases);
        var replies = new List<SceneReply>();
        if (!GameLoader.TryParseKey(scene, out var key) || records.SceneOf(key) is not { } data || phase < 0 || phase >= data.Phases.Count)
            return replies;
        foreach (var option in data.Phases[phase].Options)
        {
            var slot = (int)option.Branch;
            if (SlotTaken(replies, slot)) continue;
            var line = FirstEligibleLine(option.Player.Infos, records, npc, reference);
            if (line is null) continue;
            var label = SceneChoiceRules.ResolveReplyLabel(line.Prompt, option.Player.Name, line.Key.ToString());
            var choice = new DialogueChoice(label, Challenge: SpeechBands.ChallengeOf(records.ChallengeDifficulty(line)),
                Slot: slot, FullText: DialogueChoice.FullLine(line.Texts));
            replies.Add(new SceneReply(choice, option, line));
        }
        return replies;
    }

    private static bool SlotTaken(List<SceneReply> replies, int slot)
    {
        for (int i = 0; i < replies.Count; i++)
            if (replies[i].Choice.Slot == slot) return true;
        return false;
    }

    private static DialogueInfoData? FirstEligibleLine(IReadOnlyList<DialogueInfoData> infos, RadicleDialogueRecords records, FormKey npc, FormKey? reference)
    {
        for (int i = 0; i < infos.Count; i++)
        {
            var info = infos[i];
            if (SceneChoiceRules.HasSpokenText(info.Texts) && records.Eligible(npc, reference, info))
                return info;
        }
        return null;
    }

    internal bool? ChooseReply(SceneOption option, DialogueInfoData line)
    {
        bool? challenge = null;
        PlayRecordAccess.TryReadRecords(r => challenge = RecordsFor().ChooseLine(option.Player, line),
            ex => Godot.GD.PushWarning($"[Scene] player reply: speech challenge not rolled: {ex.Message}"));
        return challenge;
    }
}

internal sealed class CustomSceneTopics
{
    private Dictionary<FormKey, List<Record>>? _byKeyword;
    private object? _environment;

    public Dictionary<FormKey, List<Record>> ByKeyword(IRecordSource source)
    {
        var env = source.Environment;
        if (_byKeyword is not null && ReferenceEquals(_environment, env)) return _byKeyword;
        var map = new Dictionary<FormKey, List<Record>>();
        foreach (var topic in env.WinnersOf("DIAL"))
        {
            var data = env.DialogueTopic(topic);
            if (data.Keyword is not { } keyword || data.InfoCount is 0) continue;
            if (!map.TryGetValue(keyword, out var list)) map[keyword] = list = new List<Record>();
            list.Add(topic);
        }
        _environment = env;
        return _byKeyword = map;
    }

    public List<Record> Order(IReadOnlyList<Record> candidates, IRecordSource source, GameSession session) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, topic => source.Environment.DialogueTopic(topic).Quest, session.QuestStages.StateOf);
}
