using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

internal readonly record struct SelectedSceneLine(DialogueInfoData Data, List<int> Spoken, string Speaker, FormKey? VoiceType, bool Recorded = false);

internal sealed class SceneDialogueSelector
{
    private readonly GameSession _session;
    private readonly CustomSceneTopics _customTopics = new();
    private RadicleDialogueRecords? _records;
    private object? _recordsEnv;

    public SceneDialogueSelector(GameSession session)
    {
        _session = session;
    }

    public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions) =>
        PlayHost.TryReadRecords(records =>
        {
            var env = records.Environment;
            return GameLoader.TryParseKey(scene, out var key) && env.Winner(key) is { } record
                && Records(env).SceneConditionsHold(record, conditions);
        }, out var holds, ex => GD.PushWarning($"SceneWorld.StartConditionsHold record read failed: {ex.Message}")) && holds;

    public List<Record>? OrderedCustomTopics(RadicleEnvironment env, FormKey keywordKey)
    {
        var byKeyword = _customTopics.ByKeyword(env);
        if (!byKeyword.TryGetValue(keywordKey, out var candidates) || candidates.Count == 0)
            return null;
        return _customTopics.Order(candidates, env, _session);
    }

    public bool TrySelectLine(
        RadicleEnvironment env,
        StringTables? strings,
        Record topicRecord,
        string speakerKey,
        FormKey npc,
        QuestAliasResolver aliases,
        Func<FormKey?, FormKey> speakerOf,
        out SelectedSceneLine selected,
        out SpeechResult failure)
    {
        var layer = Records(env);
        var topicData = env.DialogueTopic(topicRecord);
        var infos = env.TopicChildren(topicRecord);
        var why = new List<string>();
        foreach (var info in infos)
        {
            var decoded = env.DialogueInfo(info);
            var who = speakerOf(decoded.Speaker);
            var rows = decoded.Conditions;
            var conditions = rows.Count == 0 ? new List<InfoCondition>()
                : env.ConditionParameters(info, rows.Select(c => ConditionFunctions.ToRadicle(c)).ToArray())
                    .Select((typed, i) => DialogueRules.ConditionFrom(rows[i], typed, _ => null, null, info))
                    .ToList();
            var texts = decoded.Responses.Select(r => r.Text.Kind == Radicle.Interop.Native.NameKind.Inline ? r.Text.Text
                : strings?.ResolveDialogueText(info, RadicleDialogueRecords.ResponseTextSignature, r.Text) is { } bytes ? GameLoader.Cp1252.GetString(bytes) : null).ToList();
            var data = new DialogueInfoData(env.Info(info).FormKey, decoded, texts, null, conditions, topicData.Quest);
            if (!layer.Eligible(who, data)) { why.Add($"{data.Key}: {layer.WhyNot(who, data)}"); continue; }
            var spoken = Enumerable.Range(0, texts.Count).Where(i => !string.IsNullOrWhiteSpace(texts[i])).ToList();
            if (spoken.Count == 0) { why.Add($"{data.Key}: no response text"); continue; }
            string speaker = (who == npc ? SceneActorLookup.ResolveAliasDisplayName(aliases, _session, env, strings, speakerKey) : null)
                ?? NpcHeadParts.ResolveDisplayName(env, strings, who)
                ?? layer.SpeakerName(who);
            selected = new SelectedSceneLine(data, spoken, speaker, layer.VoiceType(who), who != npc);
            failure = default!;
            return true;
        }
        selected = default;
        failure = new SpeechResult(SpeechStatus.NoLine, 0, infos.Count == 0 ? "the topic has no INFO" : "no INFO is eligible: " + string.Join("; ", why));
        return false;
    }

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, FormKey?> questOf, Func<string, QuestState> stateOf) =>
        candidates.OrderByDescending(topic => questOf(topic) is { } quest
            && stateOf(RecordKey.Format(quest)) == QuestState.Running).ToList();

    private RadicleDialogueRecords Records(RadicleEnvironment env)
    {
        if (_records is null || !ReferenceEquals(_recordsEnv, env))
        {
            _records = new RadicleDialogueRecords(GameLoader.Records, () => EnvironmentController.Active?.Clock.HourOfDay ?? 12.0);
            _recordsEnv = env;
        }
        _records.Quests = SessionQuestState.From(_session);
        return _records;
    }
}

internal sealed class CustomSceneTopics
{
    private Dictionary<FormKey, List<Record>>? _byKeyword;
    private RadicleEnvironment? _environment;

    public Dictionary<FormKey, List<Record>> ByKeyword(RadicleEnvironment env)
    {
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

    public List<Record> Order(IReadOnlyList<Record> candidates, RadicleEnvironment env, GameSession session) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, topic => env.DialogueTopic(topic).Quest, session.QuestStages.StateOf);
}
