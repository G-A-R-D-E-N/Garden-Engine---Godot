using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using Radicle.Interop;

namespace OpenCommonwealth;

internal sealed class RadicleDialogueIndex
{
    private readonly RecordSource source;
    private readonly RadicleDialogueReader reader;
    private readonly object _sceneGate = new();
    private readonly Dictionary<FormKey, SceneData?> _scenes = new();
    private Dictionary<FormKey, List<DialogueIndexEntry>>? _byNpc;
    private Dictionary<FormKey, List<DialogueIndexEntry>> _ownerlessByQuest = new();
    private FormKey? _playerKey;

    public RadicleDialogueIndex(RecordSource source, RadicleDialogueReader reader)
    {
        this.source = source;
        this.reader = reader;
    }

    private StringTables Strings => source.Strings;

    public FormKey? PlayerRef { get; } = GameLoader.TryParseKey(PlayerIdentity.PlayerRefKey, out var reference) ? reference : null;

    public void Build(int parallelism)
    {
        var kept = CollectKeptTopics();
        _playerKey = source.PlayerBaseKey();
        var perTopic = BuildTopicEntries(kept, parallelism);
        var heads = BuildHeadLookup(perTopic);
        PopulateIndex(perTopic, heads);
    }

    private List<DialogueTopicHeader> CollectKeptTopics()
    {
        var kept = new List<DialogueTopicHeader>();
        foreach (var topic in source.WinnersOf("DIAL"))
        {
            var data = source.DialogueTopic(topic);
            if (data.InfoCount is 0) continue;
            var header = reader.HeaderOf(topic, data);
            if (header.Category is (DialogueConversation.PlayerCategory or DialogueConversation.MiscCategory) || SpeechSubtypes.IsSituational(header.Subtype))
                kept.Add(header);
        }
        return kept;
    }

    private List<DialogueIndexEntry>[] BuildTopicEntries(List<DialogueTopicHeader> kept, int parallelism)
    {
        var perTopic = new List<DialogueIndexEntry>[kept.Count];
        if (parallelism <= 1)
        {
            for (int i = 0; i < kept.Count; i++)
                perTopic[i] = reader.EntriesOf(kept[i]);
            return perTopic;
        }
        Parallel.For(0, kept.Count, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, i =>
        {
            bool lower = Thread.CurrentThread.IsThreadPoolThread;
            var workerPrev = lower ? Thread.CurrentThread.Priority : ThreadPriority.Normal;
            if (lower) Thread.CurrentThread.Priority = ThreadPriority.Lowest;
            try { perTopic[i] = reader.EntriesOf(kept[i]); }
            finally { if (lower) Thread.CurrentThread.Priority = workerPrev; }
        });
        return perTopic;
    }

    private static Dictionary<FormKey, DialogueIndexEntry> BuildHeadLookup(List<DialogueIndexEntry>[] perTopic)
    {
        int totalEntries = 0;
        for (int i = 0; i < perTopic.Length; i++)
            totalEntries += perTopic[i].Count;
        var heads = new Dictionary<FormKey, DialogueIndexEntry>(totalEntries);
        for (int i = 0; i < perTopic.Length; i++)
        {
            var entries = perTopic[i];
            for (int j = 0; j < entries.Count; j++)
                heads.TryAdd(entries[j].InfoKey, entries[j]);
        }
        return heads;
    }

    private void PopulateIndex(List<DialogueIndexEntry>[] perTopic, Dictionary<FormKey, DialogueIndexEntry> heads)
    {
        var byNpc = new Dictionary<FormKey, List<DialogueIndexEntry>>();
        var ownerlessByQuest = new Dictionary<FormKey, List<DialogueIndexEntry>>();
        int ordinal = 0;
        for (int i = 0; i < perTopic.Length; i++)
        {
            var entries = perTopic[i];
            for (int j = 0; j < entries.Count; j++)
                IndexSingleEntry(entries[j], heads, byNpc, ownerlessByQuest, ordinal++);
        }
        _ownerlessByQuest = ownerlessByQuest;
        _byNpc = byNpc;
    }

    private void IndexSingleEntry(
        DialogueIndexEntry raw,
        Dictionary<FormKey, DialogueIndexEntry> heads,
        Dictionary<FormKey, List<DialogueIndexEntry>> byNpc,
        Dictionary<FormKey, List<DialogueIndexEntry>> ownerlessByQuest,
        int ordinal)
    {
        var own = reader.WithGroupHead(raw, heads);
        bool shout = SpeechSubtypes.IsSituational(own.TopicHeader.Subtype);
        if (shout) own = reader.WithQuestConditions(own, true);
        bool ownerless = DialogueRules.KeepsOwnerless(own.Decoded.Speaker, own.Conditions, true);
        var entry = (shout ? own : reader.WithQuestConditions(own)) with { Ordinal = ordinal };
        if (entry.TopicHeader.Quest is { } quest && ownerless)
        {
            if (!ownerlessByQuest.TryGetValue(quest, out var qList))
                ownerlessByQuest[quest] = qList = new List<DialogueIndexEntry>();
            qList.Add(entry);
        }
        foreach (var owner in DialogueRules.OwnersOf(own.Decoded.Speaker, own.Conditions))
        {
            if (!byNpc.TryGetValue(owner, out var list))
                byNpc[owner] = list = new List<DialogueIndexEntry>();
            list.Add(entry);
        }
    }

    public IReadOnlyList<DialogueTopicData> TopicsFor(
        FormKey npc,
        FormKey? reference,
        IEnumerable<FormKey> addressKeys,
        IQuestState? quests,
        IAliasState? aliases,
        PackageTopic? named)
    {
        if (_byNpc is null)
            return [];
        var entries = DialogueRules.InRecordOrder(
            addressKeys.SelectMany(k => _byNpc.TryGetValue(k, out var list) ? list : [])
                .Where(e => Wanted(e, named))
                .Concat(RunningOwnerless(npc, reference, quests, aliases, named)),
            e => e.Ordinal);
        return entries.GroupBy(e => e.TopicHeader.Key).Select(g => reader.TopicOf(g.Key, g.ToList(), false)).ToList();
    }

    private static bool Wanted(DialogueIndexEntry entry, PackageTopic? named) =>
        SpeechAim.Wants(entry.TopicHeader.Key, entry.TopicHeader.Subtype, named);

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
        source.Winner(scene.Key) is { } record ? source.Scene(record).ParentQuest : null;

    private List<DialogueIndexEntry> RunningOwnerless(FormKey npc, FormKey? reference, IQuestState? quests, IAliasState? aliases, PackageTopic? named)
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
                if (Wanted(entry, named) && DialogueRules.CanPassAliasConditions(entry.Conditions, c => ResolveOwnerlessAlias(entry, quest, c, npc, reference, aliases, aliasCache)))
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
        bool playerSpoken = DialogueRules.IsPlayerSpoken(playerTopic, entry.TopicHeader.MenuName(Strings) is not null, reader.HasNonEmptyPrompt(entry),
            entry.TopicHeader.Subtype, entry.Conditions, _playerKey);
        var target = DialogueRules.TargetOf(condition.Rule.RunOn, condition.ReferenceIsPlayer, playerSpoken);
        if (target == ConditionTarget.Unknown)
            return null;
        bool isPlayer = target == ConditionTarget.Player;
        FormKey? targetRef = DialogueRules.AliasSubjectRef(npc, reference, isPlayer, PlayerRef);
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
        if (source.Winner(key) is not { } record || source.Info(record).Signature != "SCEN")
            return null;
        var scene = source.Scene(record);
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
                reader.ConditionsOf(record, scene.Phases[i].StartConditions),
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
            if (player is { } playerKey && TopicByKey(playerKey, true) is { } playerTopic)
                yield return new SceneOption(branch, playerTopic, reply is { } replyKey ? TopicByKey(replyKey, false) : null);
        }
    }

    private DialogueTopicData? TopicByKey(FormKey key, bool player)
    {
        if (source.Winner(key) is not { } topic || source.Info(topic).Signature != "DIAL")
            return null;
        var own = reader.EntriesOf(reader.HeaderOf(topic, source.DialogueTopic(topic)));
        var known = own.DistinctBy(e => e.InfoKey).ToDictionary(e => e.InfoKey);
        var entries = own.Select(e => reader.WithGroupHead(e, known)).ToList();
        return entries.Count == 0 ? null : reader.TopicOf(key, entries, player);
    }
}
