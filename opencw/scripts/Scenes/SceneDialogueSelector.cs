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

namespace OpenCommonwealth;

internal readonly record struct SelectedSceneLine(DialogueInfoData Data, List<int> Spoken, string Speaker, Radicle.Interop.FormKey? VoiceType, bool Recorded = false);

internal readonly record struct SceneLineSelectionRequest
{
    public required RecordSource Records { get; init; }
    public Radicle.Interop.StringTables? Strings { get; init; }
    public required Radicle.Interop.Record TopicRecord { get; init; }
    public required string SpeakerKey { get; init; }
    public Radicle.Interop.FormKey Npc { get; init; }
    public required QuestAliasResolver Aliases { get; init; }
    public required Func<Radicle.Interop.FormKey?, Radicle.Interop.FormKey> SpeakerOf { get; init; }
    public bool ActorIsPlayer { get; init; }
    public Radicle.Interop.FormKey? AliasVoiceType { get; init; }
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

    public bool StartConditionsHold(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions)
    {
        if (PlayRecordAccess.TryReadRecords<bool?>(records =>
            {
                if (!GameLoader.TryParseKey(scene, out var key) || records.Winner(key) is not { } record) return null;
                return AllVmQuestVariables(conditions)
                    ? records.VmQuestConditionsHold(_session.Host, record, conditions)
                    : RecordsFor().SceneConditionsHold(record, conditions);
            }, out var holds, ex => GD.PushWarning($"SceneWorld.StartConditionsHold record read failed: {ex.Message}")) && holds is { } result)
            return result;
        GD.PushWarning($"[Scene] {scene}: its conditions could not be checked, so they count as not met.");
        return false;
    }

    public IReadOnlyList<CtdaInput>? ConditionInputs(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) =>
        PlayRecordAccess.TryReadRecords<IReadOnlyList<CtdaInput>?>(records =>
                GameLoader.TryParseKey(scene, out var key) && records.Winner(key) is { } record
                    ? FillVmVariables(records, record, conditions, RecordsFor().SceneConditionInputs(record, conditions))
                    : null,
            out var inputs, ex => GD.PushWarning($"SceneWorld.ConditionInputs record read failed: {ex.Message}")) ? inputs : null;

    private IReadOnlyList<CtdaInput>? FillVmVariables(RecordSource records, Radicle.Interop.Record record, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions, IReadOnlyList<Radicle.Interop.ConditionInput>? values)
    {
        if (values is null) return null;
        var hasVmVar = false;
        for (var i = 0; i < conditions.Count; i++)
        {
            if (conditions[i].Function == ConditionFunctions.GetVMQuestVariable)
            {
                hasVmVar = true;
                break;
            }
        }
        if (!hasVmVar)
        {
            var direct = new CtdaInput[values.Count];
            for (var i = 0; i < values.Count; i++) direct[i] = RadicleCtdaAdapter.ToInput(values[i]);
            return direct;
        }
        var rows = conditions.Select(row => ConditionFunctions.ToRadicle(row)).ToArray();
        var rules = rows.Select(row => new Radicle.Interop.ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var copy = values.ToArray();
        RadiclePackageSource.FillVmQuestVariables(_session.Host, rows, records.ConditionParameters(record, rows), rules, copy);
        return copy.Select(RadicleCtdaAdapter.ToInput).ToList();
    }

    public List<Radicle.Interop.Record>? OrderedCustomTopics(RecordSource records, Radicle.Interop.FormKey keywordKey)
    {
        var byKeyword = _customTopics.ByKeyword(records);
        if (!byKeyword.TryGetValue(keywordKey, out var candidates) || candidates.Count == 0)
            return null;
        return _customTopics.Order(candidates, records, _session);
    }

    public bool TrySelectLine(
        in SceneLineSelectionRequest request,
        out SelectedSceneLine selected,
        out SpeechResult failure)
    {
        var records = request.Records;
        var layer = RecordsFor();
        using var pinned = PinAliases(request.Aliases);
        var topicData = records.DialogueTopic(request.TopicRecord);
        var infos = records.TopicChildren(request.TopicRecord);
        Radicle.Interop.FormKey? speakerRef = GameLoader.TryParseKey(request.SpeakerKey, out var parsedRef) ? parsedRef : null;
        var why = new List<string>();
        SelectedSceneLine? fallback = null;
        var scan = new TopicScanContext(layer, topicData.Quest, speakerRef, why);
        foreach (var info in infos)
        {
            if (!TryBuildCandidate(request, scan, info, out var candidate, out var who))
                continue;
            if (HasVoiceAudio(records, new RadicleRecordReader(records), candidate, request.ActorIsPlayer && who == request.Npc))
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

    private readonly record struct TopicScanContext(
        RadicleDialogueRecords Layer,
        Radicle.Interop.FormKey? Quest,
        Radicle.Interop.FormKey? SpeakerRef,
        List<string> Why);

    private bool TryBuildCandidate(
        in SceneLineSelectionRequest request,
        in TopicScanContext scan,
        Radicle.Interop.Record info,
        out SelectedSceneLine candidate,
        out Radicle.Interop.FormKey who)
    {
        var layer = scan.Layer;
        var line = layer.GroupedLine(info, request.Records.DialogueInfo(info));
        var decoded = line.Decoded;
        who = request.SpeakerOf(decoded.Speaker);
        if (!request.ActorIsPlayer && DialogueRules.SharesVoice(request.Npc, decoded.Speaker, layer.VoiceType))
            decoded = decoded with { Speaker = request.Npc };
        var data = layer.SceneLineOf(line with { Decoded = decoded }, scan.Quest);
        if (!layer.Eligible(who, scan.SpeakerRef, data))
        {
            scan.Why.Add($"{data.Key}: {layer.WhyNot(who, scan.SpeakerRef, data)}");
            candidate = default;
            return false;
        }
        var spoken = CollectSpokenIndices(data.Texts);
        if (spoken.Count == 0)
        {
            scan.Why.Add($"{data.Key}: no response text");
            candidate = default;
            return false;
        }
        string speaker = (who == request.Npc ? SceneActorLookup.ResolveAliasDisplayName(request.Aliases, _session, request.Records, request.Strings, request.SpeakerKey) : null)
            ?? request.Records.NpcDisplayName(who, request.Strings)
            ?? layer.SpeakerName(who);
        var voiceKey = layer.VoiceType(who) ?? request.AliasVoiceType;
        candidate = new SelectedSceneLine(data, spoken, speaker, voiceKey, who != request.Npc);
        return true;
    }

    private static List<int> CollectSpokenIndices(IReadOnlyList<string> texts)
    {
        var spoken = new List<int>(texts.Count);
        for (int i = 0; i < texts.Count; i++)
            if (!string.IsNullOrWhiteSpace(texts[i])) spoken.Add(i);
        return spoken;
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

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, Radicle.Interop.FormKey?> questOf, Func<string, QuestState> stateOf)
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

    private static bool AllVmQuestVariables(IReadOnlyList<Radicle.Interop.DialogueCondition> conditions)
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

    internal List<SceneReply> Replies(SceneWorld world, string scene, int phase, Radicle.Interop.FormKey npc, Radicle.Interop.FormKey? reference)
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

    private static DialogueInfoData? FirstEligibleLine(IReadOnlyList<DialogueInfoData> infos, RadicleDialogueRecords records, Radicle.Interop.FormKey npc, Radicle.Interop.FormKey? reference)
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
    private Dictionary<Radicle.Interop.FormKey, List<Radicle.Interop.Record>>? _byKeyword;
    private RecordSource? _source;

    public Dictionary<Radicle.Interop.FormKey, List<Radicle.Interop.Record>> ByKeyword(RecordSource records)
    {
        if (_byKeyword is not null && ReferenceEquals(_source, records)) return _byKeyword;
        var map = new Dictionary<Radicle.Interop.FormKey, List<Radicle.Interop.Record>>();
        foreach (var topic in records.WinnersOf("DIAL"))
        {
            var data = records.DialogueTopic(topic);
            if (data.Keyword is not { } keyword || data.InfoCount is 0) continue;
            if (!map.TryGetValue(keyword, out var list)) map[keyword] = list = new List<Radicle.Interop.Record>();
            list.Add(topic);
        }
        _source = records;
        return _byKeyword = map;
    }

    public List<Radicle.Interop.Record> Order(IReadOnlyList<Radicle.Interop.Record> candidates, RecordSource records, GameSession session) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, topic => records.DialogueTopic(topic).Quest, session.QuestStages.StateOf);
}
