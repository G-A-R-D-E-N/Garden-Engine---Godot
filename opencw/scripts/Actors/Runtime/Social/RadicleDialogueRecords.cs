using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth.Services.Dialogue;

public sealed class RadicleDialogueRecords : IDialogueRecords
{
    public const string ResponseTextSignature = RadicleDialogueReader.ResponseTextSignature;
    public const string PromptSignature = RadicleDialogueReader.PromptSignature;
    public static readonly int IndexParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    private readonly RecordSource _source;
    private readonly RadicleNpcRecords _npcs;
    private readonly RadicleDialogueReader _reader;
    private readonly RadicleDialogueIndex _index;
    private readonly Func<double> _hourOfDay;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<FormKey, double?> _levels = new();
    private readonly ConcurrentDictionary<FormKey, FormKey?> _voices = new();
    private readonly ConcurrentDictionary<RadicleRecord, byte> _faulted = new();
    private readonly BuildOnce _once = new();
    private NpcFacts? _player;
    private FormKey? _playerKey;

    public RadicleDialogueRecords(RecordSource source, Func<double> hourOfDay)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _npcs = RadicleNpcRecords.For(source);
        _reader = new RadicleDialogueReader(source);
        _index = new RadicleDialogueIndex(source, _reader);
        _hourOfDay = hourOfDay;
    }

    private RadicleEnvironment Env => _source.Environment;

    public LiveStateStore Store { get; } = EngineLiveState.Store;

    public IQuestState? Quests
    {
        get => DialogueBuildScope.PinnedQuests ?? Store.Quests;
        set => Store.Quests = value;
    }

    public IAliasState? Aliases
    {
        get => DialogueBuildScope.PinnedAliases ?? Store.Aliases;
        set => Store.Aliases = value;
    }

    public Dictionary<ushort, int> Unevaluable { get; } = new();

    public Exception? Failure => _once.Failure;

    public string UnevaluableSummary()
    {
        lock (_gate)
            return Unevaluable.Count == 0 ? "no skipped conditions" : "skipped condition functions " + string.Join(", ", Unevaluable.Select(pair => $"{pair.Key}x{pair.Value}"));
    }

    public void BuildIndex() => _once.Run(() => _index.Build(IndexParallelism));

    public string SpeakerName(FormKey npc) => _reader.SpeakerName(npc);

    public FormKey? VoiceType(FormKey npc) => _voices.GetOrAdd(npc, _npcs.VoiceType);

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => Topics(npc, null);

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference)
    {
        BuildIndex();
        return _index.TopicsFor(npc, reference, AddressKeys(npc), Quests, Aliases);
    }

    public bool Eligible(FormKey npc, DialogueInfoData info) => Eligible(npc, null, info);

    public bool Eligible(FormKey npc, FormKey? reference, DialogueInfoData info)
    {
        if (!DialogueRules.Admits(npc, info, Quests))
            return false;
        if (info.Conditions.Count == 0)
            return true;
        var (eligible, unevaluable) = DialogueConditionValues.Verdict(Env, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
        if (unevaluable is { } function)
            lock (_gate) Unevaluable[function] = Unevaluable.GetValueOrDefault(function) + 1;
        return eligible;
    }

    public string? WhyNot(FormKey npc, DialogueInfoData info) => WhyNot(npc, null, info);

    public string? WhyNot(FormKey npc, FormKey? reference, DialogueInfoData info)
    {
        if (!DialogueRules.Admits(npc, info, Quests))
            return info.Info.Speaker is { } speaker && speaker != npc ? $"speaker {speaker} is not this NPC" : $"quest {info.Quest} is not running";
        if (info.Conditions.Count == 0)
            return null;
        var (eligible, unevaluable) = DialogueConditionValues.Verdict(Env, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
        if (eligible) return null;
        if (unevaluable is { } function) return $"condition function {function} has no value (unevaluable)";
        var values = DialogueConditionValues.Values(Env, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
        return "a condition is false: " + string.Join(", ", info.Conditions.Select((c, i) =>
        {
            var v = values[i];
            return $"fn{c.Rule.Function}/flags{c.Rule.FlagsByte:X2}/runOn{c.Rule.RunOn}={(v.Known ? v.Value.ToString(CultureInfo.InvariantCulture) : "?")}";
        }));
    }

    public string? ResultActions(DialogueInfoData info) => _reader.ResultActions(info);

    public static InfoVmadParse FragmentsOf(RadicleEnvironment env, RadicleRecord info) => RadicleDialogueReader.FragmentsOf(env, info);

    public SceneData? SceneOf(FormKey key) => _index.SceneOf(key);

    public bool PhaseOpen(FormKey npc, FormKey? reference, SceneData scene, ScenePhaseData phase)
    {
        if (phase.StartConditions.Count == 0)
            return true;
        var (open, unevaluable) = DialogueConditionValues.Verdict(Env, Store, phase.StartConditions, false, SourceOf(npc, reference, _index.SceneQuest(scene)), fault: ReportFault);
        if (unevaluable is { } function)
            lock (_gate) Unevaluable[function] = Unevaluable.GetValueOrDefault(function) + 1;
        return open;
    }

    public bool SceneConditionsHold(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (RadicleNpcRecords.PlayerBaseKey(Env) is not { } player) return false;
        var playerRef = _index.RefreshPlayerRef();
        var rows = _reader.ConditionsOf(record, conditions, playerRef);
        if (rows.Any(row => !ConditionFunctions.IsQuestFunction(row.Rule.Function)
            && row.Rule.Function != ConditionFunctions.GetGlobalValue
            && row.Rule.Function != ConditionFunctions.GetCurrentTime
            && !row.ReferenceIsPlayer)) return false;
        return DialogueConditionValues.Verdict(Env, Store, rows, false,
            SourceOf(player, playerRef, Env.Scene(record).ParentQuest), fault: ReportFault).Eligible;
    }

    private IEnumerable<FormKey> AddressKeys(FormKey npc)
    {
        yield return npc;
        if (VoiceType(npc) is { } voice)
            yield return voice;
        if (FactsOf(npc).Race is { } race)
            yield return race;
    }

    private ActorFacts PlayerSubject()
    {
        NpcFacts player;
        FormKey? playerKey;
        lock (_gate)
        {
            if (_player is null)
            {
                var key = RadicleNpcRecords.PlayerBaseKey(Env);
                _player = key is { } resolved ? FactsOf(resolved) : NpcFacts.Unknown;
                _playerKey = key;
            }
            player = _player;
            playerKey = _playerKey;
        }
        var factions = player.Factions is { } known ? PlayerFactions.Current.Merge(known) : null;
        return new ActorFacts(playerKey, player.Race, factions, player.Keywords, PlayerLevelSource.Current, false,
            Items: item => PlayerItems.Current.CountOf(RecordKey.Format(item)),
            Cell: Store.Actor(LiveStateStore.PlayerKey)?.Cell);
    }

    private int? SexOf(FormKey? npc)
    {
        if (npc is not { } key || Env.Winner(key) is not { } record)
            return null;
        return Env.NpcVisual(record, 1, 0).Female ? 1 : 0;
    }

    private void ReportFault(RadicleRecord source, RadicleException error)
    {
        if (!_faulted.TryAdd(source, 0)) return;
        string name;
        try { name = Env.Info(source).FormKey.ToString(); }
        catch (RadicleException) { name = "a source record"; }
        Godot.GD.PrintErr($"[Dialogue] condition values unavailable for {name}: {error.Message}; infos using its conditions are not eligible.");
    }

    private NpcFacts FactsOf(FormKey npc) => _npcs.FactsOf(npc);

    private DialogueSource SourceOf(FormKey npc, FormKey? reference, FormKey? quest)
    {
        var facts = FactsOf(npc);
        var npcCell = reference is { } refKey ? Store.Actor(RecordKey.Format(refKey))?.Cell : null;
        return new DialogueSource(
            new ActorFacts(npc, facts.Race, facts.Factions, facts.Keywords, LevelOf(npc), false, VoiceType(npc), Cell: npcCell),
            _hourOfDay(),
            PlayerSubject,
            _index.PlayerRef,
            GlobalOf,
            av => ActorValues.RecordStoredByKey(_source, npc, av),
            () => SexOf(npc),
            reference,
            quest,
            () => Store.Actor(LiveStateStore.PlayerKey)?.Sex ?? SexOf(RadicleNpcRecords.PlayerBaseKey(Env)));
    }

    private double? LevelOf(FormKey npc) =>
        _levels.GetOrAdd(npc, key => ActorLevel.Read(_source, key) is { Unresolved: null } read ? read.Level : null);

    private double? GlobalOf(FormKey key) => _npcs.GlobalValue(key);
}
