using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using GmstView = OpenCommonwealth.Services.GmstView;
using RecordSource = OpenCommonwealth.Services.RecordSource;
using Radicle.Interop;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth;

public sealed class RadicleDialogueRecords : IDialogueRecords
{
    public const string PromptSignature = RadicleDialogueReader.PromptSignature;
    public static readonly int IndexParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    private readonly OpenCommonwealth.Services.RecordSource _source;
    private readonly RadicleNpcRecords _npcs;
    private readonly RadicleDialogueReader _reader;
    private readonly RadicleDialogueIndex _index;
    private readonly IRecordReader _records;
    private readonly Func<double> _hourOfDay;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<FormKey, double?> _levels = new();
    private readonly ConcurrentDictionary<FormKey, FormKey?> _voices = new();
    private readonly ConcurrentDictionary<RadicleRecord, byte> _faulted = new();
    private readonly ConcurrentDictionary<FormKey, byte> _speechXpAwarded = new();
    private readonly ConcurrentDictionary<RadicleRecord, FormKey?> _sceneParentQuests = new();
    private readonly BuildOnce _once = new();
    private NpcFacts? _player;
    private FormKey? _playerKey;
    private double? _maxDistance;
    private bool _maxDistanceRead;

    public RadicleDialogueRecords(OpenCommonwealth.Services.RecordSource source, Func<double> hourOfDay)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _npcs = RadicleNpcRecords.For(source);
        _reader = new RadicleDialogueReader(source);
        _index = new RadicleDialogueIndex(source, _reader);
        _records = new RadicleRecordReader(source);
        _hourOfDay = hourOfDay;
    }

    private RadicleEnvironment Env => _source.Environment;

    private IRecordEnvironment RecordEnv => RecordEnvironmentAdapter.Of(Env);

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

    public FormKey? VoiceType(FormKey npc)
    {
        if (VoiceFiles.LivePlayerFemale is { } liveFemale && IsPlayerBase(npc))
            return ResolvePlayerVoiceKey(liveFemale) ?? _voices.GetOrAdd(npc, _npcs.VoiceType);
        return _voices.GetOrAdd(npc, _npcs.VoiceType);
    }

    private bool IsPlayerBase(FormKey npc)
    {
        var key = _playerKey ?? RadicleNpcRecords.PlayerBaseKey(Env);
        return key is { } resolved && resolved == npc;
    }

    private FormKey? ResolvePlayerVoiceKey(bool female) =>
        DialogueRecordReads.PlayerVoiceKey(_records, female, VoiceFiles.PlayerVoiceMale, VoiceFiles.PlayerVoiceFemale);

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc) => Topics(npc, null);

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference)
    {
        BuildIndex();
        return _index.TopicsFor(npc, reference, AddressKeys(npc), Quests, Aliases);
    }

    internal DialogueIndexEntry GroupedLine(RadicleRecord record, DialogueInfo info) =>
        _reader.WithGroupHead(new DialogueIndexEntry(default!, record, Env.Info(record).FormKey, info, _reader.ConditionsOf(record, info.Conditions)),
            System.Collections.Immutable.ImmutableDictionary<FormKey, DialogueIndexEntry>.Empty);

    internal DialogueInfoData SceneLineOf(DialogueIndexEntry line, FormKey? quest)
    {
        var (spoken, texts) = _reader.ResponsesOf(line.Info, line.Decoded);
        return new DialogueInfoData(line.InfoKey, spoken, texts, null, line.Conditions, quest, false, null);
    }

    public bool Eligible(FormKey npc, DialogueInfoData info) => Eligible(npc, null, info);

    public bool Eligible(FormKey npc, FormKey? reference, DialogueInfoData info)
    {
        if (!DialogueRules.Admits(npc, info, Quests))
            return false;
        if (info.Conditions.Count == 0)
            return true;
        var (eligible, unevaluable) = DialogueConditionValues.Verdict(RecordEnv, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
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
        var (eligible, unevaluable) = DialogueConditionValues.Verdict(RecordEnv, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
        if (eligible) return null;
        if (unevaluable is { } function) return $"condition function {function} has no value (unevaluable)";
        var values = DialogueConditionValues.Values(RecordEnv, Store, info.Conditions, info.PlayerSpoken, SourceOf(npc, reference, info.Quest), fault: ReportFault);
        return "a condition is false: " + string.Join(", ", info.Conditions.Select((c, i) =>
        {
            var v = values[i];
            return $"fn{c.Rule.Function}/flags{c.Rule.FlagsByte:X2}/runOn{c.Rule.RunOn}={(v.Known ? v.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?")}";
        }));
    }

    public string? ResultActions(DialogueInfoData info) => _reader.ResultActions(info);

    public int SettingsVersion => _settingsVersion;

    private int _settingsVersion;
    private DialogueCameraSettings? _cachedCameraSettings;

    public DialogueCameraSettings CameraSettings
    {
        get
        {
            if (_cachedCameraSettings is { } cached) return cached;
            _cachedCameraSettings = DialogueCameraSettings.Read(name =>
                _source.FindEditorId(name, "GMST") is { } gmst ? new GmstView(_source, gmst).FloatValue : EngineSettingDefaults.Number(name));
            return _cachedCameraSettings;
        }
    }

    public static InfoVmadParse FragmentsOf(OpenCommonwealth.Services.RecordSource records, RadicleRecord info) => RadicleDialogueReader.FragmentsOf(records, info);

    public static InfoVmadParse FragmentsOf(RadicleEnvironment env, RadicleRecord info) => RadicleDialogueReader.FragmentsOf(PlayRecordAccess.WrapEnvironment(env), info);

    public SceneData? SceneOf(FormKey key) => _index.SceneOf(key);

    public bool PhaseOpen(FormKey npc, FormKey? reference, SceneData scene, ScenePhaseData phase)
    {
        if (phase.StartConditions.Count == 0)
            return true;
        var (open, unevaluable) = DialogueConditionValues.Verdict(RecordEnv, Store, phase.StartConditions, false, SourceOf(npc, reference, _index.SceneQuest(scene)), fault: ReportFault);
        if (unevaluable is { } function)
            lock (_gate) Unevaluable[function] = Unevaluable.GetValueOrDefault(function) + 1;
        return open;
    }

    private FormKey? CachedPlayerBaseKey()
    {
        if (_playerKey is { } cached) return cached;
        var key = RadicleNpcRecords.PlayerBaseKey(Env);
        if (key is not null) _playerKey = key;
        return key;
    }

    private FormKey? SceneParentQuest(RadicleRecord record) =>
        _sceneParentQuests.GetOrAdd(record, r => Env.Scene(r).ParentQuest);

    public bool SceneConditionsHold(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (CachedPlayerBaseKey() is not { } player) return false;
        var playerRef = _index.PlayerRef;
        var rows = _reader.ConditionsOf(record, conditions);
        if (rows.Any(row => !ConditionFunctions.IsQuestFunction(row.Rule.Function)
            && row.Rule.Function != ConditionFunctions.GetGlobalValue
            && row.Rule.Function != ConditionFunctions.GetCurrentTime
            && row.Rule.Function != ConditionFunctions.GetSpeechChallengeSuccessLevel
            && !row.ReferenceIsPlayer)) return false;
        return DialogueConditionValues.Verdict(RecordEnv, Store, rows, false,
            SourceOf(player, playerRef, SceneParentQuest(record)), fault: ReportFault).Eligible;
    }

    public SpeechTint SpeechTintOf(DialogueInfoData info)
    {
        var difficulty = ChallengeDifficulty(info);
        if (SpeechSettings.ChallengeOf(difficulty) == DialogueChallenge.None)
            return SpeechTint.None;
        if (SpeechChance(difficulty) is not { } chance)
            return SpeechTint.None;
        return SpeechSettings.TintFor(chance);
    }

    public IReadOnlyList<ConditionInput>? SceneConditionInputs(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (CachedPlayerBaseKey() is not { } player) return null;
        var raw = DialogueConditionValues.Values(RecordEnv, Store, _reader.ConditionsOf(record, conditions), true,
            SourceOf(player, _index.PlayerRef, SceneParentQuest(record)), fault: ReportFault);
        var values = raw as ConditionInput[] ?? raw.ToArray();
        for (int i = 0; i < values.Length; i++)
            if (conditions[i].RunOn == (uint)ConditionRunOn.Target) values[i] = OpenCommonwealth.Services.Papyrus.RadicleCtdaAdapter.Unknown;
        return values;
    }

    public bool? ChooseLine(DialogueTopicData topic, DialogueInfoData info)
    {
        var difficulty = DialogueRecordReads.Difficulty(_records, info.Key);
        var clock = EnvironmentController.Active?.Clock;
        if (clock is null && difficulty > 0)
            Godot.GD.PushWarning($"[Dialogue] speech challenge {info.Key} not rolled: no game clock is running.");
        var passed = SpeechChallenges.Current.Choose(info.Key.ToString(), topic.Infos.Select(line => line.Key.ToString()), clock is null ? 0 : difficulty,
            clock?.TotalHours ?? 0, () => SpeechChance(difficulty), () => Random.Shared.Next(100));
        if (passed is { } result)
        {
            Godot.GD.Print($"[Dialogue] speech challenge {info.Key} (difficulty {difficulty}): {(result ? "passed" : "failed")}");
            if (result && difficulty > 0)
                AwardSpeechXpOnce(info.Key, SpeechSettings.ChallengeOf(difficulty));
        }
        return passed;
    }

    public int ChallengeDifficulty(DialogueInfoData info) => DialogueRecordReads.Difficulty(_records, info.Key);

    public double? DialogueMaxDistanceFo4Units
    {
        get
        {
            lock (_gate)
            {
                if (!_maxDistanceRead)
                {
                    _maxDistance = ReadMaxDistance();
                    _maxDistanceRead = true;
                }
                return _maxDistance;
            }
        }
    }

    private double? ReadMaxDistance() => _source.FindEditorId("fDialogueMaxDistance", "GMST") is { } gmst
        ? new GmstView(_source, gmst).FloatValue
        : _source.FindEditorId("fPipboyDialogueDistance", "GMST") is { } pipboy
            ? new GmstView(_source, pipboy).FloatValue
            : null;

    private double? SpeechChance(int difficulty)
    {
        if (PlayerWeaponRecords.PlayerStatValue(ActorValues.Charisma) is not { } charisma)
        {
            Godot.GD.PushWarning("[Dialogue] speech challenge not rolled: the player's Charisma cannot be read.");
            return null;
        }
        var odds = SpeechOdds.Read(name => DialogueRecordReads.GmstFloat(_records, name));
        if (odds is null)
        {
            Godot.GD.PushWarning("[Dialogue] speech challenge not rolled: a fAVDCharisma GMST cannot be read.");
            return null;
        }
        var perks = new RadicleBarterPerks(_source, PlayerPerks.Current, string.Empty,
            new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => _records, keywords: () => EngineLiveState.Store.Keywords));
        return PlayerPerkValues.Apply(perks, SpeechOdds.PerkEntryPoint, odds.Chance(difficulty, charisma));
    }

    private void AwardSpeechXpOnce(FormKey infoKey, DialogueChallenge challenge) =>
        DialogueSpeechPort.TryAwardXpOnce(_speechXpAwarded, infoKey, _records, challenge, AwardSpeechXp);

    private static void AwardSpeechXp(int xp)
    {
        if (DialogueSpeechPort.XpOverride is { } award)
            award(xp);
        else
            PlayerXp.Reward(xp, true);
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
        var factions = player.Factions is { } known ? OpenCommonwealth.Services.Ui.Character.PlayerFactions.Current.Merge(known) : null;
        var playerVoice = playerKey is { } resolvedKey ? VoiceType(resolvedKey) : null;
        return new ActorFacts(playerKey, player.Race, factions, player.Keywords, PlayerLevelSource.Current, false,
            playerVoice,
            Items: item => OpenCommonwealth.Services.Ui.Trade.PlayerItems.Current.CountOf(RecordKey.Format(item)),
            Cell: Store.Actor(LiveStateStore.PlayerKey)?.Cell);
    }

    private int? SexOf(FormKey? npc)
    {
        if (npc is not { } key)
            return null;
        if (VoiceFiles.LivePlayerFemale is { } liveFemale && IsPlayerBase(key))
            return liveFemale ? 1 : 0;
        if (Env.Winner(key) is not { } record)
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
        var actorKey = reference is { } refKey ? RecordKey.Format(refKey) : null;
        return new DialogueSource(
            new ActorFacts(npc, facts.Race, facts.Factions, facts.Keywords, LevelOf(npc), false, VoiceType(npc),
                Cell: Store.Actor(actorKey)?.Cell, CombatState: actorKey is null ? null : Store.CombatState(actorKey)),
            _hourOfDay(),
            PlayerSubject,
            _index.PlayerRef,
            GlobalOf,
            av => ActorValues.RecordStoredByKey(_source, npc, av),
            () => SexOf(npc),
            reference,
            quest,
            () => VoiceFiles.LivePlayerFemale is { } liveFemale
                ? (liveFemale ? 1 : 0)
                : Store.Actor(LiveStateStore.PlayerKey)?.Sex ?? SexOf(RadicleNpcRecords.PlayerBaseKey(Env)),
            quest is { } owner ? alias => AliasActor(owner, alias) : null,
            perk => OpenCommonwealth.Services.Ui.Character.PlayerPerks.Current.Has(RecordKey.Format(perk)),
            SpeechChallenges.Current.SuccessLevel,
            DialogueAim.Target is { } aimed && OpenCommonwealth.Services.GameLoader.TryParseKey(aimed, out var target) ? RefActor(target) : null);
    }

    private ActorFacts? AliasActor(FormKey quest, int alias) =>
        Aliases?.ReferenceIn(quest, alias) is { } reference ? RefActor(reference) : null;

    private ActorFacts RefActor(FormKey reference)
    {
        var key = RecordKey.Format(reference);
        var stored = Store.Actor(key);
        var storedDead = stored?.Dead;
        var combatState = Store.CombatState(key);
        var bare = new ActorFacts(null, null, null, null, null, storedDead, Ref: reference, Cell: stored?.Cell, CombatState: combatState);
        if (reference == _index.PlayerRef || ActorRegistry.Find(key) is not { } actor || !OpenCommonwealth.Services.GameLoader.TryParseKey(actor.NpcKey, out var npc))
            return bare;
        try
        {
            var facts = FactsOf(npc);
            return new ActorFacts(npc, facts.Race, facts.Factions, facts.Keywords, LevelOf(npc), storedDead, VoiceType(npc),
                Sex: SexOf(npc), Ref: reference, Cell: stored?.Cell, CombatState: combatState);
        }
        catch (RadicleException)
        {
            return bare;
        }
    }

    private double? LevelOf(FormKey npc) =>
        _levels.GetOrAdd(npc, key => ActorLevel.Read(_source, key) is { Unresolved: null } read ? read.Level : null);

    private double? GlobalOf(FormKey key) => _npcs.GlobalValue(key);
}
