using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Dialogs;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public sealed class DialogueConversation
{
    public const int TradeSlot = 3;
    public const byte PlayerCategory = 0;
    public const byte MiscCategory = 7;
    public const ushort StartSceneOnEndFlag = 0x1;
    public const ushort EndRunningSceneFlag = 0x40;
    public const string GreetingCode = BarkKindRules.GreetingCode;
    public const string HelloCode = BarkKindRules.HelloCode;
    public const string GoodbyeCode = BarkKindRules.GoodbyeCode;
    public const string CombatCode = BarkKindRules.CombatCode;
    public const string IdleCode = BarkKindRules.IdleCode;
    public const string PlayerSpeakerName = "Player";
    public static Func<string?>? PlayerDisplayNameReader { get; set; }
    public const string BarterKey = "$TRADE";
    public const string CommandKey = "$WNPC_Command";

    private static readonly int[] TopicSlots = [0, 2, 3];

    private readonly FormKey _npc;
    private readonly IDialogueRecords _records;
    private readonly bool _offersTrade;
    private readonly bool _offersCommand;
    private readonly string _speaker;
    private readonly FormKey? _voiceType;
    private readonly bool _barkOnly;
    private readonly BarkKind? _barkKind;
    private readonly bool _activated;
    private readonly PackageTopic? _forced;
    private List<DialogueTopicData> _topics;
    private bool _topicsFresh;
    private readonly HashSet<FormKey> _said = new();
    private readonly Dictionary<string, Func<int, DialogueNode?>> _next = new();
    private readonly DialogueEffectTracker _effects;
    private readonly DialogueSceneFlow _sceneFlow;
    private readonly FormKey? _reference;
    private readonly Dictionary<string, DialogueInfoData> _pendingBegin = new();
    private readonly Dictionary<string, (DialogueInfoData Info, DialogueMenuHolder Holder)> _pendingEnd = new();
    private int _serial;

    private sealed record HubOption(DialogueTopicData Topic, DialogueInfoData Info, string Text);

    public DialogueConversation(FormKey npc, IDialogueRecords records, DialogueConversationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        options ??= new DialogueConversationOptions();
        _npc = npc;
        _barkOnly = options.BarkOnly;
        _barkKind = options.BarkKind;
        _forced = options.Forced;
        _reference = options.Reference;
        _activated = !options.BarkOnly && options.BarkKind is null && options.Forced is null;
        _records = records;
        _offersTrade = options.OffersTrade;
        _offersCommand = options.OffersCommand;
        _effects = new DialogueEffectTracker(options.Effects);
        _sceneFlow = new DialogueSceneFlow(
            npc,
            options.Reference,
            records,
            options.Scenes,
            _effects,
            () => Trace,
            EndRunningSceneFlag,
            new DialogueSceneCallbacks(t => FirstSpoken(t), Speak, Silent, Hub, SetChallenge));
        _speaker = !string.IsNullOrWhiteSpace(options.SpeakerNameOverride)
            ? options.SpeakerNameOverride.Trim()
            : records.SpeakerName(npc);
        _voiceType = records.VoiceType(npc);
        _topics = records.Topics(npc, options.Reference, _forced).ToList();
        _topicsFresh = true;
        Trace?.Invoke($"npc={npc} speaker='{_speaker}' voiceType={(_voiceType is { } voice ? voice.ToString() : "none")} indexedTopics={_topics.Count} offersTrade={_offersTrade} offersCommand={_offersCommand}");
        First = OpeningNode();
    }

    public DialogueNode First { get; }

    public bool IsBarkOnly { get; private set; }

    public bool ForcedUnavailable { get; private set; }

    public bool? LastChallenge { get; private set; }

    public bool? ConsumeChallenge()
    {
        var result = LastChallenge;
        LastChallenge = null;
        return result;
    }

    public void SetChallenge(bool? result) => LastChallenge = result;

    public static bool HasPlayerChoices(IReadOnlyList<DialogueChoice> choices) =>
        choices.Any(c => c.Kind != DialogueChoiceKind.Exit);

    public List<(FormKey Info, EffectOutcome Outcome)> EffectLog => _effects.EffectLog;

    public event Action<FormKey, EffectOutcome>? EffectReported
    {
        add => _effects.EffectReported += value;
        remove => _effects.EffectReported -= value;
    }

    public static Action<string>? Trace { get; set; }

    public DialogueNode? Next(string nodeId, int slot)
    {
        NodeFinished(nodeId);
        return _next.TryGetValue(nodeId, out var pick) ? pick(slot) : null;
    }

    public IReadOnlyList<DialogueNode> Heard(DialogueNode first)
    {
        NodeStarted(first.Id);
        var lines = new List<DialogueNode> { first };
        while (lines[^1].ChoicesAfterFinish is null && Next(lines[^1].Id, 0) is { } next) lines.Add(next);
        return lines;
    }

    public void NodeStarted(string nodeId)
    {
        _topicsFresh = false;
        if (!_pendingBegin.Remove(nodeId, out var info))
            return;
        _records.Said(info);
        if (info.Result is not { Any: true } && info.Info.StartScene is null)
            return;
        _effects.RunTracked(info, false, Trace);
        if (info.Info.StartScene is { } sceneKey && _effects.MarkSceneStarted(sceneKey))
            _effects.Log(info.Key, _sceneFlow.StartScene(sceneKey), Trace);
    }

    public void NodeFinished(string nodeId)
    {
        _topicsFresh = false;
        if (_pendingEnd.Remove(nodeId, out var pending))
        {
            _effects.RunTracked(pending.Info, true, Trace);
            try
            {
                pending.Holder.Refresh();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _effects.Log(pending.Info.Key, DialogueEffectTracker.Failed("menu-rebuild", ex), Trace);
            }
        }
        _sceneFlow.FinishNode(nodeId);
    }

    public void Close() => _sceneFlow.Close();

    public void Abandon() => _sceneFlow.Abandon();

    public void Ended(DialogueOutcome outcome, bool speakerLoaded, bool speakerCanTalk)
    {
        if (!speakerLoaded || outcome == DialogueOutcome.Aborted && speakerCanTalk) Abandon();
        else Close();
    }

    public void BarkEnded(string nodeId, bool speakerLoaded)
    {
        if (!speakerLoaded) Abandon();
        NodeFinished(nodeId);
        if (speakerLoaded) Close();
        else Abandon();
    }

    private bool Ok(DialogueInfoData info) =>
        (_activated || (((info.Info.Flags ?? 0) | (info.GroupFlags ?? 0)) & DialogueRules.InfoNeedsActivation) == 0)
        && _records.Eligible(_npc, _reference, info);

    public static IReadOnlyList<DialogueInfoData> InChainOrder(IReadOnlyList<DialogueInfoData> infos)
    {
        var inTopic = infos.Select(i => i.Key).ToHashSet();
        var placed = new HashSet<FormKey>();
        var result = new List<DialogueInfoData>(infos.Count);
        var rest = infos.ToList();
        while (rest.Count > 0)
        {
            var ready = rest.Where(i => i.Info.PreviousInfo is not { } prev || !inTopic.Contains(prev) || placed.Contains(prev)).ToList();
            if (ready.Count == 0)
                ready = rest.ToList();
            foreach (var info in ready)
            {
                placed.Add(info.Key);
                result.Add(info);
                rest.Remove(info);
            }
        }
        return result;
    }

    private DialogueNode OpeningNode()
    {
        if (_barkKind is { } kind) return BarkNode(kind, out _);
        if (!_barkOnly && _forced is null && PlayerGreeting() is { } opener)
            return Speak(opener, () => new DialogueChoiceMenu([], _ => NpcOpening(out bool _)));
        var node = NpcOpening(out var only);
        IsBarkOnly = only;
        return node;
    }

    public BarkKind? RequestedBark => _barkKind;

    public DialogueCameraSettings CameraSettings => _records.CameraSettings;

    private DialogueNode BarkNode(BarkKind kind, out bool barkOnly)
    {
        barkOnly = false;
        if (BarkKindRules.IsShout(kind))
        {
            IsBarkOnly = barkOnly = true;
            // A shout has no dialogue host, so a line that would start a scene is not spoken.
            return BarkInfo(kind) is { Info.StartScene: null } shout ? Speak(shout, NoChoices) : Silent(NoChoices());
        }
        var info = BarkInfo(kind);
        if (info is null) return Silent(Hub());
        var node = Speak(info, Hub, out var endMenu);
        barkOnly = Spoken(info).Count == 1 && info.Info.StartScene is null && !HasPlayerChoices(endMenu.Choices);
        IsBarkOnly = barkOnly;
        return node;
    }

    private DialogueInfoData? BarkInfo(BarkKind kind) => BarkKindRules.CodeFor(kind) switch
    {
        GreetingCode => Greeting(GreetingCode) ?? Greeting(HelloCode),
        HelloCode => Greeting(HelloCode) ?? Greeting(GreetingCode),
        _ => Greeting(BarkKindRules.CodeFor(kind)),
    };

    private static DialogueChoiceMenu NoChoices() => new([], _ => null);

    private DialogueNode NpcOpening(out bool barkOnly)
    {
        barkOnly = false;
        var greeting = _forced is null ? Greeting(GreetingCode) ?? Greeting(HelloCode) : ForcedGreeting();
        if (greeting is null)
        {
            ForcedUnavailable = _forced is not null;
            return Silent(Hub());
        }
        var node = Speak(greeting, Hub, out var endMenu);
        barkOnly = _forced is null && Spoken(greeting).Count == 1 && greeting.Info.StartScene is null && !HasPlayerChoices(endMenu.Choices);
        return node;
    }

    private DialogueInfoData? Greeting(string code) =>
        Ranked(t => t.Category != PlayerCategory && t.Subtype == code).Select(t => FirstSpoken(t)).FirstOrDefault(i => i is { PlayerSpoken: false });

    private DialogueInfoData? ForcedGreeting() => _forced switch
    {
        { Form: { } key } => FirstNpcLine(_topics.Where(t => t.Key == key)),
        { Subtype: { } code } => FirstNpcLine(Ranked(t => t.Category != PlayerCategory && t.Subtype == code)),
        _ => null,
    };

    private DialogueInfoData? FirstNpcLine(IEnumerable<DialogueTopicData> topics) =>
        topics.Select(t => FirstSpoken(t, npcOnly: true)).FirstOrDefault(i => i is not null);

    private DialogueInfoData? PlayerGreeting() =>
        Ranked(t => t.Subtype == GreetingCode && t.Infos.Any(i => i.PlayerSpoken)).Select(t => FirstSpoken(t)).FirstOrDefault(i => i is { PlayerSpoken: true });

    private IEnumerable<DialogueTopicData> Ranked(Func<DialogueTopicData, bool> keep) =>
        _topics.Where(keep).Select((t, i) => (t, i)).OrderByDescending(x => x.t.Priority).ThenBy(x => x.i).Select(x => x.t);

    private DialogueInfoData? FirstSpoken(DialogueTopicData topic, bool npcOnly = false)
    {
        int rejected = 0;
        var samples = new List<string>();
        var lines = InChainOrder(topic.Infos).Where(info => Spoken(info).Count > 0 && !(npcOnly && info.PlayerSpoken)).ToList();
        var found = DialogueRules.SelectLine(lines, info =>
        {
            if (Ok(info)) return true;
            rejected++;
            if (Trace is not null && samples.Count < 12)
                samples.Add($"{info.Key}: {_records.WhyNot(_npc, _reference, info)}");
            return false;
        }, Random.Shared.Next, topic.DoAllBeforeRepeating ? SaidLines.Current : null, groups: SaidLines.Current);
        Trace?.Invoke($"topic {topic.Key} cat={topic.Category} sub={topic.Subtype} name='{topic.Name}' infos={topic.Infos.Count} eligible={(found is null ? "none" : found.Key.ToString())} rejected={rejected}{(samples.Count == 0 ? "" : " rejections=[" + string.Join("; ", samples) + "]")}");
        return found;
    }

    private static IReadOnlyList<int> Spoken(DialogueInfoData info) =>
        Enumerable.Range(0, Math.Min(info.Info.Responses.Count, info.Texts.Count)).Where(i => !string.IsNullOrWhiteSpace(info.Texts[i])).ToList();

    private DialogueChoiceMenu Hub()
    {
        if (_topicsFresh) _topicsFresh = false;
        else _topics = _records.Topics(_npc, _reference).ToList();
        bool trade = _offersTrade, command = _offersCommand;
        int extras = (trade ? 1 : 0) + (command ? 1 : 0);
        var options = Ranked(t => t.Category == PlayerCategory)
            .Select(t => (Topic: t, Info: FirstSpoken(t)))
            .Select(x => (x.Topic, x.Info, Text: string.IsNullOrWhiteSpace(x.Info?.Prompt) ? x.Topic.Name : x.Info!.Prompt))
            .Where(x => x.Info is not null && !string.IsNullOrWhiteSpace(x.Text))
            .Select(x => new HubOption(x.Topic, x.Info!, x.Text!))
            .OrderBy(o => _said.Contains(o.Topic.Key))
            .Take(TopicSlots.Length - extras)
            .ToList();
        var choices = options.Select((o, i) => new DialogueChoice(o.Text, Challenge: SpeechBands.ChallengeOf(_records.ChallengeDifficulty(o.Info)), Used: _said.Contains(o.Topic.Key), Slot: TopicSlots[i], FullText: DialogueChoice.FullLine(o.Info.Texts)) { SpeechTint = _records.SpeechTintOf(o.Info) }).ToList();
        if (command)
            choices.Add(new DialogueChoice(CommandKey, Kind: DialogueChoiceKind.Command, Slot: TopicSlots[^extras]));
        if (trade)
            choices.Add(new DialogueChoice(BarterKey, Kind: DialogueChoiceKind.Trade, Slot: TradeSlot));
        return new DialogueChoiceMenu(choices, slot =>
        {
            int index = Array.IndexOf(TopicSlots, slot);
            if (index < 0 || index >= options.Count)
                return null;
            _said.Add(options[index].Topic.Key);
            LastChallenge = _records.ChooseLine(options[index].Topic, options[index].Info);
            return Speak(options[index].Info, Hub);
        });
    }

    private DialogueNode Silent(DialogueChoiceMenu menu)
    {
        string id = NextId("hub");
        _next[id] = menu.Pick;
        _sceneFlow.TrackSilent(id, menu);
        return new DialogueNode(id, _speaker, "", menu.Choices, 0, true) { AutoAdvance = true };
    }

    private static string LivePlayerSpeakerName() =>
        PlayerDisplayNameReader?.Invoke() is { } name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : PlayerSpeakerName;

    private DialogueNode Speak(DialogueInfoData info, Func<DialogueChoiceMenu> after) => Speak(info, after, out _);

    private DialogueNode Speak(DialogueInfoData info, Func<DialogueChoiceMenu> after, out DialogueChoiceMenu endMenu)
    {
        var spoken = Spoken(info);
        Trace?.Invoke($"say info={info.Key} quest={info.Quest} startScene={info.Info.StartScene} lines={spoken.Count} result={info.Result}");
        Func<DialogueChoiceMenu> factory = info.Info.StartScene is { } sceneKey && !_sceneFlow.EndsRunningScene(info) && !_sceneFlow.RunsItself(sceneKey)
            ? () => _sceneFlow.SceneMenu(info, sceneKey) ?? after() with { EndsScene = sceneKey }
            : after;
        var holder = new DialogueMenuHolder(factory);
        endMenu = holder.Current;
        string speaker = info.PlayerSpoken ? LivePlayerSpeakerName() : _speaker;
        var voiceType = info.PlayerSpoken ? null : _voiceType;
        var nodes = new List<DialogueNode>(spoken.Count);
        for (int n = 0; n < spoken.Count; n++)
        {
            var response = info.Info.Responses[spoken[n]];
            string id = NextId(info.Key.LocalId.ToString("X8"));
            bool last = n == spoken.Count - 1;
            IReadOnlyList<DialogueChoice> choices = last ? holder.Current.Choices : [];
            nodes.Add(new DialogueNode(id, speaker, info.Texts[spoken[n]]!, choices, 0, true, true)
            {
                Voice = new VoiceRef(info.Key, response.Number, voiceType, info.PlayerSpoken, info.Info.SharedInfo,
                    response.SpeakerIdle, response.ListenerIdle),
                IsPlayerSpeaker = info.PlayerSpoken,
                ChoicesAfterFinish = last ? () => holder.Current.Choices : null,
                AutoAdvance = true,
            });
            if (n > 0)
            {
                var self = nodes[n];
                _next[nodes[n - 1].Id] = _ => self;
            }
        }
        _next[nodes[^1].Id] = slot => holder.Current.Pick(slot);
        _sceneFlow.TrackSpoken(nodes[^1].Id, holder, info.Key);
        _pendingEnd[nodes[^1].Id] = (info, holder);
        _pendingBegin[nodes[0].Id] = info;
        return nodes[0];
    }

    private string NextId(string stem) => $"{stem}.{_serial++}";
}

public sealed record DialogueConversationOptions
{
    public bool OffersTrade { get; init; } = false;
    public bool OffersCommand { get; init; } = false;
    public IDialogueEffects? Effects { get; init; } = null;
    public ISceneStarter? Scenes { get; init; } = null;
    public FormKey? Reference { get; init; } = null;
    public bool BarkOnly { get; init; } = false;
    public BarkKind? BarkKind { get; init; } = null;
    public PackageTopic? Forced { get; init; } = null;
    public string? SpeakerNameOverride { get; init; } = null;
}

internal static class BarkRun
{
    // Invariant: each later line waits out the one before it. done runs once, after the last line or when the run is cut, never once current turns false.
    // stops is the voice's stop count, null when the voice is gone.
    public static void Play(DialogueNode said, IReadOnlyList<DialogueNode> lines, Action<int, Action> after,
        Func<bool> current, Func<int?> stops, Func<DialogueNode, DialogueNode> say, Action done)
    {
        if (stops() is not { } before) { done(); return; }
        int next = 1;
        void Wait(DialogueNode line, int baseline)
        {
            after(line.SpeakingMs, () =>
            {
                if (!current()) return;
                if (next == lines.Count || stops() != baseline) { done(); return; }
                var played = say(lines[next++]);
                if (stops() is { } now) Wait(played, now);
                else done();
            });
        }
        Wait(said, before);
    }
}
