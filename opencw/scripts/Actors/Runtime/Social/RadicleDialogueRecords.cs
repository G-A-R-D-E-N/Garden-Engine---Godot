using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Navigation;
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
using Radicle.Interop;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using RadicleRecord = Radicle.Interop.Record;

namespace OpenCommonwealth;

public sealed class RadicleDialogueRecords : IDialogueRecords
{
    public const string PromptSignature = RadicleDialogueReader.PromptSignature;
    public static readonly int IndexParallelism = Math.Clamp(Environment.ProcessorCount / 8, 1, 2);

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
    private sealed record CachedConditionList(RadicleRecord Record, DialogueCondition[] Snapshot, IReadOnlyList<InfoCondition> Rows);

    private readonly ConcurrentDictionary<RadicleRecord, FormKey?> _sceneParentQuests = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<DialogueCondition>, CachedConditionList> _sceneConditions = new();
    private readonly BuildOnce _once = new();
    private NpcFacts? _player;
    private FormKey? _playerKey;
    private double? _maxDistance;
    private bool _maxDistanceRead;
    private double? _sceneMaxDistance;
    private bool _sceneMaxDistanceRead;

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

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference) => Topics(npc, reference, null);

    public IReadOnlyList<DialogueTopicData> Topics(FormKey npc, FormKey? reference, PackageTopic? named)
    {
        BuildIndex();
        return _index.TopicsFor(npc, reference, AddressKeys(npc), Quests, Aliases, named);
    }

    internal DialogueIndexEntry GroupedLine(RadicleRecord record, DialogueInfo info) =>
        _reader.WithGroupHead(new DialogueIndexEntry(default!, record, Env.Info(record).FormKey, info, _reader.ConditionsOf(record, info.Conditions)),
            System.Collections.Immutable.ImmutableDictionary<FormKey, DialogueIndexEntry>.Empty);

    internal DialogueInfoData SceneLineOf(DialogueIndexEntry line, FormKey? quest)
    {
        var (spoken, texts) = _reader.ResponsesOf(line.Info, line.Decoded);
        return new DialogueInfoData(line.InfoKey, spoken, texts, null, line.Conditions, quest, false, null, line.GroupFlags, line.GroupChain);
    }

    public bool Eligible(FormKey npc, DialogueInfoData info) => Eligible(npc, null, info);

    public bool Eligible(FormKey npc, FormKey? reference, DialogueInfoData info)
    {
        if (!DialogueRules.Admits(npc, info, Quests) || Spent(info))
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
        if (Spent(info)) return "already said (say once or reset time)";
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

    private static double? GameHours() => EnvironmentController.Active?.Clock?.TotalHours;

    internal bool Spent(DialogueInfoData info)
    {
        var said = SaidLines.Current;
        if (info.GroupChain is { Count: > 0 } chain)
        {
            for (var i = 0; i < chain.Count; i++)
                if ((chain[i].Flags & DialogueRules.InfoSayOnce) != 0 && said.Said(chain[i].Key))
                    return true;
        }
        else if (((info.GroupFlags ?? 0) & DialogueRules.InfoSayOnce) != 0 && info.Info.InfoGroup is { } group && said.Said(group))
            return true;
        if (!said.Said(info.Key)) return false;
        return ((info.Info.Flags ?? 0) & (DialogueRules.InfoSayOnce | DialogueRules.InfoNoSaidMark)) == DialogueRules.InfoSayOnce
            || said.SaidWithin(info.Key, ResetPeriodHours(info), GameHours());
    }

    // Constraint: the INFO reset global is in days; the INFO's own reset time is already in hours.
    private double ResetPeriodHours(DialogueInfoData info) =>
        _source.Winner(info.Key) is { } record && _source.LinkKey(record, "INFO\\ResetGlobal") is { } global && GlobalOf(global) is { } days
            ? days * 24
            : info.Info.ResetHours ?? 0;

    public void Said(DialogueInfoData info) => SaidLines.Current.Speak(info, GameHours());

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

    private IReadOnlyList<InfoCondition> CachedConditionsOf(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (_sceneConditions.TryGetValue(conditions, out var cached)
            && cached.Record.Equals(record)
            && ConditionsMatch(cached.Snapshot, conditions))
            return cached.Rows;
        var snapshot = new DialogueCondition[conditions.Count];
        for (int i = 0; i < snapshot.Length; i++) snapshot[i] = conditions[i];
        var built = _reader.ConditionsOf(record, conditions);
        _sceneConditions.AddOrUpdate(conditions, new CachedConditionList(record, snapshot, built));
        return built;
    }

    private static bool ConditionsMatch(DialogueCondition[] snapshot, IReadOnlyList<DialogueCondition> current)
    {
        if (snapshot.Length != current.Count) return false;
        for (int i = 0; i < snapshot.Length; i++)
            if (!Equals(snapshot[i], current[i])) return false;
        return true;
    }

    public bool SceneConditionsHold(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (CachedPlayerBaseKey() is not { } player) return false;
        var playerRef = _index.PlayerRef;
        var rows = CachedConditionsOf(record, conditions);
        if (rows.Any(row => !ConditionFunctions.IsQuestFunction(row.Rule.Function)
            && row.Rule.Function != ConditionFunctions.GetGlobalValue
            && row.Rule.Function != ConditionFunctions.GetCurrentTime
            && row.Rule.Function != ConditionFunctions.GetSpeechChallengeSuccessLevel
            && !row.ReferenceIsPlayer)) return false;
        return DialogueConditionValues.Verdict(RecordEnv, Store, rows, false,
            SourceOf(player, playerRef, SceneParentQuest(record)), fault: ReportFault).Eligible;
    }

    public SpeechTint SpeechTintOf(DialogueInfoData info) => SpeechSettings.TintForDifficulty(ChallengeDifficulty(info));

    public IReadOnlyList<ConditionInput>? SceneConditionInputs(RadicleRecord record, IReadOnlyList<DialogueCondition> conditions)
    {
        if (CachedPlayerBaseKey() is not { } player) return null;
        var raw = DialogueConditionValues.Values(RecordEnv, Store, CachedConditionsOf(record, conditions), true,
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

    public int ChallengeDifficulty(DialogueInfoData info) =>
        SpeechChallenges.Current.IsAttempted(info.Key.ToString(), EnvironmentController.Active?.Clock?.TotalHours ?? double.NaN)
            ? 0
            : DialogueRecordReads.Difficulty(_records, info.Key);

    public double? DialogueMaxDistanceFo4Units
    {
        get
        {
            lock (_gate)
            {
                if (!_maxDistanceRead)
                {
                    _maxDistance = ReadGmstMaxDistance();
                    _maxDistanceRead = true;
                }
                return _maxDistance;
            }
        }
    }

    public double? SceneDialogueMaxDistanceFo4Units
    {
        get
        {
            if (DialogueMaxDistanceFo4Units is { } gmstMax)
                return gmstMax;
            lock (_gate)
            {
                if (!_sceneMaxDistanceRead)
                {
                    var fallback = DialogueRules.ResolveMaxDistanceFo4Units(null, null, Services.EngineDefaultSettings.Number("fDialogueMaxDistance"));
                    if (fallback is not null)
                    {
                        _sceneMaxDistance = fallback;
                        _sceneMaxDistanceRead = true;
                    }
                    return fallback;
                }
                return _sceneMaxDistance;
            }
        }
    }

    private double? ReadGmstMaxDistance() => DialogueRules.ResolveMaxDistanceFo4Units(
        _source.FindEditorId("fDialogueMaxDistance", "GMST") is { } gmst ? new GmstView(_source, gmst).FloatValue : null,
        _source.FindEditorId("fPipboyDialogueDistance", "GMST") is { } pipboy ? new GmstView(_source, pipboy).FloatValue : null,
        null);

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
            PlayerXp.Speech(xp);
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
        var vitals = OpenCommonwealth.Services.Combat.PlayerHealth.Current;
        var healthPct = vitals is { MaxHealth: > 0 } ? vitals.Health / vitals.MaxHealth : (double?)null;
        var staminaPct = vitals is { MaxActionPoints: > 0 } ? vitals.ActionPoints / vitals.MaxActionPoints : (double?)null;
        var playerSample = DialogueActorSnapshot.ReadPlayer();
        var storedPlayer = Store.Actor(LiveStateStore.PlayerKey);
        return new ActorFacts(playerKey, player.Race, factions, player.Keywords, PlayerLevelSource.Current, vitals is { Health: <= 0 },
            playerVoice,
            Items: item => OpenCommonwealth.Services.Ui.Trade.PlayerItems.Current.CountOf(RecordKey.Format(item)),
            Cell: storedPlayer?.Cell,
            CombatState: Store.CombatState(LiveStateStore.PlayerKey),
            HasPerk: perk => PlayerPerks.Current.Has(RecordKey.Format(perk)),
            Position: playerSample.Position,
            IsSneaking: playerSample.IsSneaking,
            IsWeaponOut: playerSample.IsWeaponOut,
            HealthPercentage: healthPct,
            StaminaPercentage: staminaPct,
            IsRidingMount: playerSample.IsRidingMount ?? storedPlayer?.IsRidingMount,
            IsFlying: playerSample.IsFlying ?? storedPlayer?.IsFlying,
            FlyingState: playerSample.FlyingState ?? storedPlayer?.FlyingState);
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
        var storedActor = actorKey is not null ? Store.Actor(actorKey) : null;
        var sample = actorKey is not null ? DialogueActorSnapshot.ReadActor(actorKey) : null;
        return new DialogueSource(
            new ActorFacts(npc, facts.Race, facts.Factions, facts.Keywords, LevelOf(npc), sample?.IsDead ?? false, VoiceType(npc),
                Cell: storedActor?.Cell,
                CombatState: actorKey is null ? null : Store.CombatState(actorKey),
                Position: sample?.Position,
                HealthPercentage: sample?.HealthPercentage,
                IsBleedingOut: sample?.IsBleedingOut,
                TalkedToPC: actorKey is not null ? Store.HasTalkedToPC(actorKey) : null,
                IsRidingMount: sample?.IsRidingMount ?? storedActor?.IsRidingMount,
                IsFlying: sample?.IsFlying ?? storedActor?.IsFlying,
                FlyingState: sample?.FlyingState ?? storedActor?.FlyingState),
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
            DialogueAim.Target is { } aimed && OpenCommonwealth.Services.GameLoader.TryParseKey(aimed, out var target) ? RefActor(target) : null,
            RefLookup: RefActor,
            CombatTarget: subjectRef => ResolveKeyedActor(Store.CombatTargetOf?.Invoke(RecordKey.Format(subjectRef))),
            LinkedRef: (subjectRef, keywordId) => ResolveLinkedRefActor(subjectRef, keywordId),
            PackageDataRef: actorKey is not null
                ? uid => ResolveKeyedActor(Store.PackageDataRefOf?.Invoke(actorKey, quest?.ToString(), unchecked((byte)uid)))
                : null,
            PackageDataValue: actorKey is not null
                ? uid => Store.PackageDataValueOf?.Invoke(actorKey, unchecked((byte)uid))?.ToDouble()
                : null,
            EventRef: eventIndex => ResolveKeyedActor(Store.EventRefOf?.Invoke(eventIndex)),
            CommandTarget: ResolveKeyedActor(Store.CommandTargetRef?.Invoke()),
            EventCameraRef: ResolveKeyedActor(Store.EventCameraRef?.Invoke()),
            Killer: subjectRef => ResolveKeyedActor(Store.KillerOf?.Invoke(RecordKey.Format(subjectRef))));
    }

    private ActorFacts? ResolveKeyedActor(string? refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && OpenCommonwealth.Services.GameLoader.TryParseKey(refKey, out var parsed)
            ? RefActor(parsed)
            : null;

    private ActorFacts? ResolveLinkedRefActor(FormKey subjectRef, uint keywordId)
    {
        var subjectKey = RecordKey.Format(subjectRef);
        if (Store.LinkedRefOf?.Invoke(subjectKey, keywordId) is { } fromStore)
            return ResolveKeyedActor(fromStore);
        string? keywordKey = null;
        if (keywordId != 0)
        {
            if (_source.Winner(subjectRef) is not { } record
                || _source.ResolveFormId(record, keywordId) is not { } resolvedKw)
                return null;
            keywordKey = RecordKey.Format(resolvedKw);
        }
        return ResolveKeyedActor(RadicleLinkedRefs.Read(subjectKey, keywordKey));
    }

    private ActorFacts? AliasActor(FormKey quest, int alias) =>
        Aliases?.ReferenceIn(quest, alias) is { } reference ? RefActor(reference) : null;

    private ActorFacts RefActor(FormKey reference)
    {
        var key = RecordKey.Format(reference);
        var stored = Store.Actor(key);
        var storedDead = stored?.Dead;
        var combatState = Store.CombatState(key);
        var bare = new ActorFacts(null, null, null, null, null, storedDead, Ref: reference, Cell: stored?.Cell, CombatState: combatState, TalkedToPC: Store.HasTalkedToPC(key),
            IsRidingMount: stored?.IsRidingMount, IsFlying: stored?.IsFlying, FlyingState: stored?.FlyingState);
        if (reference == _index.PlayerRef || !DialogueActorSnapshot.TryReadActor(key, out var sample)
            || !OpenCommonwealth.Services.GameLoader.TryParseKey(sample.NpcKey, out var npc))
            return bare;
        try
        {
            var facts = FactsOf(npc);
            return new ActorFacts(npc, facts.Race, facts.Factions, facts.Keywords, LevelOf(npc), sample.IsDead ?? storedDead, VoiceType(npc),
                Sex: SexOf(npc), Ref: reference, Cell: stored?.Cell, CombatState: combatState,
                Position: sample.Position, HealthPercentage: sample.HealthPercentage, IsBleedingOut: sample.IsBleedingOut, TalkedToPC: Store.HasTalkedToPC(key),
                IsRidingMount: sample.IsRidingMount ?? stored?.IsRidingMount,
                IsFlying: sample.IsFlying ?? stored?.IsFlying,
                FlyingState: sample.FlyingState ?? stored?.FlyingState);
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

internal sealed class DialogueActorSnapshot
{
    internal readonly record struct ActorSample(
        string NpcKey,
        OpenCommonwealth.Core.EngineVector3? Position,
        double? HealthPercentage,
        bool? IsDead,
        bool? IsBleedingOut,
        bool? IsRidingMount = null,
        bool? IsFlying = null,
        int? FlyingState = null);

    internal readonly record struct PlayerSample(
        OpenCommonwealth.Core.EngineVector3? Position,
        bool? IsSneaking,
        bool? IsWeaponOut,
        bool? IsRidingMount = null,
        bool? IsFlying = null,
        int? FlyingState = null);

    [ThreadStatic]
    private static DialogueActorSnapshot? _current;

    private readonly PlayerSample _player;
    private readonly Dictionary<string, ActorSample> _actors;

    private DialogueActorSnapshot(PlayerSample player, Dictionary<string, ActorSample> actors)
    {
        _player = player;
        _actors = actors;
    }

    internal static bool IsOnMainThread() =>
        Godot.OS.GetThreadCallerId() == Godot.OS.GetMainThreadId();

    internal static DialogueActorSnapshot? Capture()
    {
        if (!IsOnMainThread())
            return null;
        var player = SamplePlayerLive();
        var npcs = ActorRegistry.Npcs(includeDisabled: true);
        var actors = new Dictionary<string, ActorSample>(npcs.Length, StringComparer.Ordinal);
        for (int i = 0; i < npcs.Length; i++)
        {
            var identity = npcs[i];
            if (string.IsNullOrEmpty(identity.RefKey))
                continue;
            actors[identity.RefKey] = SampleNodeLive(identity.RefKey, identity.NpcKey, identity.Node);
        }
        return new DialogueActorSnapshot(player, actors);
    }

    internal static IDisposable Pin(DialogueActorSnapshot? snapshot)
    {
        var previous = _current;
        _current = snapshot;
        return new RestoreScope(previous);
    }

    internal static PlayerSample ReadPlayer()
    {
        if (_current is { } snapshot)
            return snapshot._player;
        return IsOnMainThread() ? SamplePlayerLive() : default;
    }

    internal static ActorSample? ReadActor(string refKey) =>
        TryReadActor(refKey, out var sample) ? sample : null;

    internal static bool TryReadActor(string refKey, out ActorSample sample)
    {
        if (_current is { } snapshot)
            return snapshot._actors.TryGetValue(refKey, out sample);
        if (IsOnMainThread() && ActorRegistry.Find(refKey) is { } actor)
        {
            sample = SampleNodeLive(refKey, actor.NpcKey, actor.Node);
            return true;
        }
        sample = default;
        return false;
    }

    private static PlayerSample SamplePlayerLive()
    {
        var pcKey = ActorRegistry.Player?.RefKey ?? ActorRegistry.PlayerKey;
        bool isRiding = ActorMountState.Current.IsPlayerRiding();
        bool isFlying = ActorMountState.Current.IsFlying(pcKey);
        int flyingState = ActorMountState.Current.FlyingStateInt(pcKey);
        var pcNode = ActorRegistry.Player?.Node as PlayerController;
        if (pcNode is null || !Godot.GodotObject.IsInstanceValid(pcNode))
            return new PlayerSample(null, null, null, isRiding, isFlying, flyingState);
        var gp = pcNode.GlobalPosition;
        return new PlayerSample(
            new OpenCommonwealth.Core.EngineVector3(gp.X, gp.Y, gp.Z),
            pcNode.PlayerSneaking,
            pcNode.IsWeaponDrawn,
            isRiding,
            isFlying,
            flyingState);
    }

    private static ActorSample SampleNodeLive(string refKey, string npcKey, Godot.Node3D node)
    {
        bool isRiding = ActorMountState.Current.IsRidingMount(refKey);
        bool isFlying = ActorMountState.Current.IsFlying(refKey);
        int flyingState = ActorMountState.Current.FlyingStateInt(refKey);
        if (!Godot.GodotObject.IsInstanceValid(node))
            return new ActorSample(npcKey, null, null, null, null, isRiding, isFlying, flyingState);
        var combat = ActorCombat.Of(node)?.State;
        var healthPct = combat?.MaxHealth is > 0 and { } maxHp ? combat.Health / maxHp : (double?)null;
        var gp = node.GlobalPosition;
        return new ActorSample(
            npcKey,
            new OpenCommonwealth.Core.EngineVector3(gp.X, gp.Y, gp.Z),
            healthPct,
            combat?.IsDead,
            combat?.IsEssentialDown,
            isRiding,
            isFlying,
            flyingState);
    }

    private sealed class RestoreScope(DialogueActorSnapshot? previous) : IDisposable
    {
        public void Dispose() => _current = previous;
    }
}
