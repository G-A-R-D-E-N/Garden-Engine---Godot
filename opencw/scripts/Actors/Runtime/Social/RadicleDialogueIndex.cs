using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

internal sealed class RadicleDialogueIndex(RecordSource source, RadicleDialogueReader reader)
{
    private readonly object _sceneGate = new();
    private readonly Dictionary<FormKey, SceneData?> _scenes = new();
    private Dictionary<FormKey, List<DialogueIndexEntry>>? _byNpc;
    private Dictionary<FormKey, List<DialogueIndexEntry>> _ownerlessByQuest = new();
    private FormKey? _playerKey;
    private FormKey? _playerRef;

    private RadicleEnvironment Env => source.Environment;

    private StringTables Strings => source.Strings;

    public FormKey? PlayerRef => _playerRef;

    public FormKey? RefreshPlayerRef()
    {
        _playerRef = GameLoader.TryParseKey(PlayerIdentity.PlayerRefKey, out var reference) ? reference : null;
        return _playerRef;
    }

    public void Build(int parallelism)
    {
        var kept = new List<DialogueTopicHeader>();
        foreach (var topic in Env.WinnersOf("DIAL"))
        {
            var data = Env.DialogueTopic(topic);
            if (data.Category is (DialogueConversation.PlayerCategory or DialogueConversation.MiscCategory) && data.InfoCount is not 0)
                kept.Add(reader.HeaderOf(topic, data));
        }
        RefreshPlayerRef();
        _playerKey = RadicleNpcRecords.PlayerBaseKey(Env);
        var playerRef = _playerRef;
        var perTopic = new List<DialogueIndexEntry>[kept.Count];
        Parallel.For(0, kept.Count, new ParallelOptions { MaxDegreeOfParallelism = parallelism },
            i => perTopic[i] = reader.EntriesOf(kept[i], playerRef));
        var byNpc = new Dictionary<FormKey, List<DialogueIndexEntry>>();
        var ownerlessByQuest = new Dictionary<FormKey, List<DialogueIndexEntry>>();
        var heads = perTopic.SelectMany(e => e).GroupBy(e => e.InfoKey).ToDictionary(g => g.Key, g => g.First());
        int ordinal = 0;
        foreach (var entries in perTopic)
        {
            foreach (var raw in entries)
            {
                var entry = reader.WithGroupHead(raw, heads, playerRef) with { Ordinal = ordinal++ };
                var owners = DialogueRules.OwnersOf(entry.Decoded.Speaker, entry.Conditions).ToList();
                if (entry.TopicHeader.Quest is { } quest && DialogueRules.KeepsOwnerless(entry.Decoded.Speaker, entry.Conditions, true))
                {
                    if (!ownerlessByQuest.TryGetValue(quest, out var qList))
                        ownerlessByQuest[quest] = qList = new List<DialogueIndexEntry>();
                    qList.Add(entry);
                }
                foreach (var owner in owners)
                {
                    if (!byNpc.TryGetValue(owner, out var list))
                        byNpc[owner] = list = new List<DialogueIndexEntry>();
                    list.Add(entry);
                }
            }
        }
        _ownerlessByQuest = ownerlessByQuest;
        _byNpc = byNpc;
    }

    public IReadOnlyList<DialogueTopicData> TopicsFor(
        FormKey npc,
        FormKey? reference,
        IEnumerable<FormKey> addressKeys,
        IQuestState? quests,
        IAliasState? aliases)
    {
        if (_byNpc is null)
            return [];
        var entries = DialogueRules.InRecordOrder(
            addressKeys.SelectMany(k => _byNpc.TryGetValue(k, out var list) ? list : [])
                .Concat(RunningOwnerless(npc, reference, quests, aliases)),
            e => e.Ordinal);
        return entries.GroupBy(e => e.TopicHeader.Key).Select(g => reader.TopicOf(g.Key, g.ToList(), false)).ToList();
    }

    public SceneData? SceneOf(FormKey key)
    {
        lock (_sceneGate)
        {
            if (!_scenes.TryGetValue(key, out var scene))
                _scenes[key] = scene = ReadScene(key);
            return scene;
        }
    }

    public FormKey? SceneQuest(SceneData scene) =>
        Env.Winner(scene.Key) is { } record ? Env.Scene(record).ParentQuest : null;

    private List<DialogueIndexEntry> RunningOwnerless(FormKey npc, FormKey? reference, IQuestState? quests, IAliasState? aliases)
    {
        var matches = new List<DialogueIndexEntry>();
        if (quests is null || _ownerlessByQuest.Count == 0)
            return matches;
        bool primed = false;
        Dictionary<(FormKey Quest, int Alias, bool IsPlayer), bool?>? aliasCache = null;
        foreach (var (quest, entries) in _ownerlessByQuest)
        {
            if (quests.StateOf(quest) != QuestState.Running)
                continue;
            if (!primed)
            {
                aliases?.Prime();
                primed = true;
            }
            if (aliases is not null)
                aliasCache ??= new Dictionary<(FormKey Quest, int Alias, bool IsPlayer), bool?>();
            foreach (var entry in entries)
            {
                if (DialogueRules.CanPassAliasConditions(entry.Conditions, c => ResolveOwnerlessAlias(entry, quest, c, npc, reference, aliases, aliasCache)))
                    matches.Add(entry);
            }
        }
        return matches;
    }

    private bool? ResolveOwnerlessAlias(
        DialogueIndexEntry entry,
        FormKey quest,
        InfoCondition condition,
        FormKey npc,
        FormKey? reference,
        IAliasState? aliases,
        Dictionary<(FormKey Quest, int Alias, bool IsPlayer), bool?>? aliasCache)
    {
        if (aliases is null || aliasCache is null || condition.RawParam1 < 0)
            return null;
        bool playerTopic = entry.TopicHeader.Category == DialogueConversation.PlayerCategory;
        bool playerSpoken = playerTopic && (entry.TopicHeader.MenuName(Strings) is not null || reader.HasNonEmptyPrompt(entry));
        var target = DialogueRules.TargetOf(condition.Rule.RunOn, condition.ReferenceIsPlayer, playerSpoken);
        if (target == ConditionTarget.Unknown)
            return null;
        bool isPlayer = target == ConditionTarget.Player;
        FormKey? targetRef = DialogueRules.AliasSubjectRef(npc, reference, isPlayer, _playerRef);
        if (targetRef is not { } resolvedRef)
            return null;
        FormKey? targetBase = isPlayer ? _playerKey : npc;
        var cacheKey = (quest, condition.RawParam1, isPlayer);
        if (!aliasCache.TryGetValue(cacheKey, out var matched))
            aliasCache[cacheKey] = matched = aliases.IsAliasRef(quest, condition.RawParam1, resolvedRef, targetBase);
        return matched;
    }

    private SceneData? ReadScene(FormKey key)
    {
        if (Env.Winner(key) is not { } record || Env.Info(record).Signature != "SCEN")
            return null;
        var scene = Env.Scene(record);
        var actions = scene.Actions.Select(a => (
            Action: a,
            Options: SceneOptions(a).ToList(),
            Npc: NpcTopicOf(a.Target) is { } topic ? TopicByKey(topic, false) : null)).ToList();
        var phases = new List<ScenePhaseData>();
        for (int i = 0; i < scene.Phases.Count; i++)
        {
            var inPhase = actions.Where(a => a.Action.StartPhase <= i && i <= a.Action.EndPhase).ToList();
            phases.Add(new ScenePhaseData(
                scene.Phases[i].Name,
                reader.ConditionsOf(record, scene.Phases[i].StartConditions, _playerRef),
                inPhase.SelectMany(a => a.Options).ToList(),
                inPhase.Select(a => a.Npc).FirstOrDefault(t => t is not null)));
        }
        return new SceneData(key, phases);
    }

    private static FormKey? NpcTopicOf(SceneActionTarget? target) => target switch
    {
        DialogueActionTarget dialogue => dialogue.Topic,
        RadioActionTarget radio => radio.Topic,
        _ => null,
    };

    private IEnumerable<SceneOption> SceneOptions(SceneAction action)
    {
        if (action.Target is not PlayerDialogueActionTarget target)
            yield break;
        (SceneBranch Branch, FormKey? Player, FormKey? Reply)[] slots =
        [
            (SceneBranch.Positive, target.PlayerResponses.Positive, target.NpcResponses.Positive),
            (SceneBranch.Negative, target.PlayerResponses.Negative, target.NpcResponses.Negative),
            (SceneBranch.Neutral, target.PlayerResponses.Neutral, target.NpcResponses.Neutral),
            (SceneBranch.Question, target.PlayerResponses.Question, target.NpcResponses.Question),
        ];
        foreach (var (branch, player, reply) in slots)
        {
            if (player is { } playerKey && reply is { } replyKey
                && TopicByKey(playerKey, true) is { } playerTopic
                && TopicByKey(replyKey, false) is { } replyTopic)
                yield return new SceneOption(branch, playerTopic, replyTopic);
        }
    }

    private DialogueTopicData? TopicByKey(FormKey key, bool player)
    {
        if (Env.Winner(key) is not { } topic || Env.Info(topic).Signature != "DIAL")
            return null;
        var own = reader.EntriesOf(reader.HeaderOf(topic, Env.DialogueTopic(topic)), _playerRef);
        var known = own.DistinctBy(e => e.InfoKey).ToDictionary(e => e.InfoKey);
        var entries = own.Select(e => reader.WithGroupHead(e, known, _playerRef)).ToList();
        return entries.Count == 0 ? null : reader.TopicOf(key, entries, player);
    }
}
