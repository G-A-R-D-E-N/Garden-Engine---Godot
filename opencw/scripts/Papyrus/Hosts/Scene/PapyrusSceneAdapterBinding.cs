using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusSceneAdapterBinding
{
    private static GameSession? _aliasEssentialOwner;
    private static SceneRuntime? _activeScenes;
    private static QuestAliasResolver? _activeAliases;
    private static int _packageCacheSession = -1;
    private static readonly ConcurrentDictionary<string, string> LiveCombatTargets = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> LiveKillers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (Radicle.Interop.PackageProcedureTree Tree, Radicle.Interop.FormKey? OwnerQuest)?> PackageTreeCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<StoryEventData?> ActiveStoryEvent = new();

    private static void OnCombatTargetChanged(ActorIdentity actor, string? targetRefKey, int combatState)
    {
        if (string.IsNullOrWhiteSpace(actor.RefKey)) return;
        if (string.IsNullOrWhiteSpace(targetRefKey) || combatState == 0)
            LiveCombatTargets.TryRemove(actor.RefKey, out _);
        else
            LiveCombatTargets[actor.RefKey] = targetRefKey;
    }

    private static void OnActorKilled(ActorCombat victim, string? killerRefKey)
    {
        if (string.IsNullOrWhiteSpace(victim.Identity.RefKey)) return;
        if (!string.IsNullOrWhiteSpace(killerRefKey))
            LiveKillers[victim.Identity.RefKey] = killerRefKey;
    }

    internal static bool? AreActorsObservingCombat(IReadOnlyList<string> actors, LiveStateStore state)
    {
        for (var i = 0; i < actors.Count; i++)
            if (state.CombatState(actors[i]) == 2)
                return true;
        return false;
    }

    private static void OnDialogueActiveChanged(string? previous, string? next)
    {
        if (_activeScenes is not { } scenes) return;
        foreach (var scene in scenes.ActiveScenes.ToArray())
        {
            var actors = scenes.ActorsOf(scene);
            if (actors.Count == 0) continue;
            var prevInScene = !string.IsNullOrEmpty(previous) && !scenes.IsHostDialogue(scene, previous) && actors.Any(a => FormKeyComparer.Instance.Equals(a, previous));
            var nextInScene = !string.IsNullOrEmpty(next) && !scenes.IsHostDialogue(scene, next) && actors.Any(a => FormKeyComparer.Instance.Equals(a, next));
            if (nextInScene)
                scenes.Pause(scene, ScenePauseReason.Dialogue, true);
            else if (prevInScene)
                scenes.Pause(scene, ScenePauseReason.Dialogue, false);
        }
    }

    private static void OnCombatStateChangedForScenes(ActorIdentity actor, string? targetRefKey, int state)
    {
        OnCombatTargetChanged(actor, targetRefKey, state);
        if (_activeScenes is not { } scenes || string.IsNullOrWhiteSpace(actor.RefKey)) return;
        var store = EngineLiveState.Store;
        foreach (var scene in scenes.ActiveScenes.ToArray())
        {
            var actors = scenes.ActorsOf(scene);
            if (!actors.Any(a => FormKeyComparer.Instance.Equals(a, actor.RefKey))) continue;
            var anyCombat = state == 1 || actors.Any(a => !FormKeyComparer.Instance.Equals(a, actor.RefKey) && store.CombatState(a) == 1);
            var anyObserve = state == 2 || actors.Any(a => !FormKeyComparer.Instance.Equals(a, actor.RefKey) && store.CombatState(a) == 2);
            if (anyObserve) scenes.Pause(scene, ScenePauseReason.ObserveCombat, true);
            if (anyCombat) scenes.Pause(scene, ScenePauseReason.Combat, true);
            if (!anyCombat) scenes.Pause(scene, ScenePauseReason.Combat, false);
            if (!anyObserve) scenes.Pause(scene, ScenePauseReason.ObserveCombat, false);
        }
    }

    private static string? ResolveLiveLinkedRef(string subjectKey, uint keywordId)
    {
        string? keywordKey = null;
        if (keywordId != 0)
        {
            if (!GameLoader.TryParseKey(subjectKey, out var subjectForm)) return null;
            if (!PlayRecordAccess.TryReadRecords(records =>
                records.Winner(subjectForm) is { } record ? records.ResolveFormId(record, keywordId) : null,
                out var resolvedKeyword,
                ex => GD.PushWarning($"[Scene] linked-ref keyword resolve failed for {subjectKey}: {ex.Message}"))
                || resolvedKeyword is not { } keyword)
                return null;
            keywordKey = RecordKey.Format(keyword);
        }
        return ReferenceOverrides.Current.TryGetLink(subjectKey, keywordKey, out var held)
            ? held
            : RadicleLinkedRefs.Read(subjectKey, keywordKey);
    }

    private static (Radicle.Interop.PackageProcedureTree Tree, Radicle.Interop.FormKey? OwnerQuest)? ReadActivePackageTree(string actorKey)
    {
        var packageId = ActorRegistry.Find(actorKey) is { } identity && GodotObject.IsInstanceValid(identity.Node)
            ? identity.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.Current?.Id
            : null;
        if (string.IsNullOrWhiteSpace(packageId)) return null;
        var sessionId = GameLoader.SessionId;
        if (_packageCacheSession != sessionId)
        {
            PackageTreeCache.Clear();
            _packageCacheSession = sessionId;
        }
        return PackageTreeCache.GetOrAdd(packageId, key =>
        {
            if (!GameLoader.TryParseKey(key, out var form)) return null;
            return PlayRecordAccess.TryReadRecords(records =>
            {
                var env = records.Environment;
                if (env.Winner(form) is not { } record || env.Info(record).Signature != "PACK") return null;
                var pack = env.Package(record);
                var tree = PackageTemplateRouting.Resolve(form, env.PackageProcedure(record), template =>
                {
                    if (env.Winner(template) is not { } source || env.Info(source).Signature != "PACK"
                        || env.Package(source).Data?.Type != 0x13) return null;
                    return (true, env.PackageProcedure(source));
                });
                return ((Radicle.Interop.PackageProcedureTree, Radicle.Interop.FormKey?)?)(tree, pack.OwnerQuest);
            }, out var loaded, ex => GD.PushWarning($"[Scene] package data read failed for {key}: {ex.Message}"))
                ? loaded
                : null;
        });
    }

    private static string? ResolveLivePackageDataRef(string actorKey, string? questKey, byte uid)
    {
        if (ReadActivePackageTree(actorKey) is not { } active) return null;
        var effectiveQuest = !string.IsNullOrWhiteSpace(questKey) ? questKey : active.OwnerQuest?.ToString();
        return PackageDataConditions.SubjectKey(active.Tree, uid, actorKey, target => PackageRecordMap.TargetAnchorOf(target) switch
        {
            { AliasId: { } alias } => effectiveQuest is not null ? _activeAliases?.Resolve(effectiveQuest, alias) : null,
            { LinkedRef: true } link => PackageAnchorResolver.ResolveLinkedRef(actorKey, link.LinkedKeyword),
            var anchor => anchor?.RefKey,
        });
    }

    private static CtdaPackageValue? ResolveLivePackageDataValue(string actorKey, byte uid)
    {
        if (ReadActivePackageTree(actorKey) is not { } active) return null;
        var input = active.Tree.Inputs.FirstOrDefault(candidate => candidate.Index == uid);
        if (input is null) return null;
        if (input.Kind == Radicle.Interop.Native.PackageInputValueKind.Integer)
            return new CtdaPackageValue(CtdaPackageValueKind.Int, input.Integer, 0f, false);
        if (input.Kind == Radicle.Interop.Native.PackageInputValueKind.Real)
            return new CtdaPackageValue(CtdaPackageValueKind.Float, 0, input.Real, false);
        if (input.Kind == Radicle.Interop.Native.PackageInputValueKind.Boolean)
            return new CtdaPackageValue(CtdaPackageValueKind.Bool, 0, 0f, input.Boolean);
        return null;
    }

    internal static (SceneWorld SceneHost, SceneRuntime Scenes) Bind(
        GameSession session,
        SceneWorld.PlaySoundDelegate playSound,
        Action<AdapterReport> printUnbound,
        Action<string> onQuestStarted,
        Action<string> onQuestStopped)
    {
        var ops = new SceneWorldOps(session, playSound);
        var sceneHost = new SceneWorld(session, ops);
        session.ReadHeldScripts = UnloadedReferenceScripts.Read;
        sceneHost.Aliases.OnReferenceHeld = session.HoldReference;
        session.ResolveQuestAlias = sceneHost.Aliases.Resolve;
        session.ProbeQuestAlias = sceneHost.Aliases.Probe;
        session.QuestHoldsAliases = sceneHost.Aliases.HoldsAny;
        session.ForceQuestAlias = sceneHost.Aliases.ForceRefTo;
        session.ClearQuestAliases = sceneHost.Aliases.ClearQuest;
        session.HoldQuestPlacements = sceneHost.Aliases.HoldPlacements;
        session.EventAliasFills = ReadEventFills;
        session.RequiredQuestAliases = quest => PlayRecordAccess.TryReadRecords(records => RadicleSceneSource.ReadRequiredAliases(RecordEnvironmentAdapter.Of(records.Environment), quest), out var aliases, ex => GD.PushWarning($"[Scene] required aliases read failed for {quest}: {ex.Message}")) ? aliases : null;
        session.QuestStages.IsRunOnce = quest => !RadicleSceneSource.TryParseKey(quest, out var form)
            || !PlayRecordAccess.TryReadRecords(records => StoryQuestRules.IsRunOnce(RecordEnvironmentAdapter.Of(records.Environment), form), out var runOnce, ex => GD.PushWarning($"[Scene] run-once flag read failed for {quest}: {ex.Message}"))
            || runOnce;
        session.QuestStages.IsMiscellaneous = quest => PlayRecordAccess.TryReadRecords(records => RecordQuestLog.IsMiscellaneous(new RadicleRecordReader(records), quest), out var miscellaneous, ex => GD.PushWarning($"[Scene] quest type read failed for {quest}: {ex.Message}"))
            && miscellaneous;
        _aliasEssentialOwner = session;
        _activeAliases = sceneHost.Aliases;
        LiveCombatTargets.Clear();
        LiveKillers.Clear();
        PackageTreeCache.Clear();
        NpcCombatDriver.CombatTargetChanged -= OnCombatTargetChanged;
        NpcCombatDriver.CombatTargetChanged += OnCombatTargetChanged;
        NpcCombatDriver.CombatStateChanged -= OnCombatStateChangedForScenes;
        NpcCombatDriver.CombatStateChanged += OnCombatStateChangedForScenes;
        NpcDialogue.ActiveChanged -= OnDialogueActiveChanged;
        NpcDialogue.ActiveChanged += OnDialogueActiveChanged;
        ActorCombat.Killed -= OnActorKilled;
        ActorCombat.Killed += OnActorKilled;
        EngineLiveState.Store.CombatTargetOf = refKey => LiveCombatTargets.TryGetValue(refKey, out var target) ? target : null;
        EngineLiveState.Store.KillerOf = refKey => LiveKillers.TryGetValue(refKey, out var killer) ? killer : null;
        EngineLiveState.Store.LinkedRefOf = ResolveLiveLinkedRef;
        EngineLiveState.Store.PackageDataRefOf = ResolveLivePackageDataRef;
        EngineLiveState.Store.PackageDataValueOf = ResolveLivePackageDataValue;
        EngineLiveState.Store.CommandTargetRef = () => SettlerCommands.Session.Active;
        EngineLiveState.Store.EventCameraRef = () => DialogueAim.Target ?? session.DialogueHost?.DialogueTargetOf(SceneRuntime.PlayerRefKey);
        EngineLiveState.Store.EventRefOf = memberId => ActiveStoryEvent.Value is { } ev
            && ev.TryGet(unchecked((uint)memberId), out var val)
            && val.Kind == PapyrusValueKind.Object
            && val.Reference is EngineObjectReference
                ? NativeReferenceKeys.ObjectKey(val)
                : null;
        ActorCombat.AliasEssentialReader = refKey => QuestAliasProtection.EssentialOf(sceneHost.Aliases, session.QuestStages.RunningOrStoppingQuests(),
            quest => PlayRecordAccess.TryReadRecords(records => records.ProtectedAliases(quest), out var found, ex => GD.PushWarning($"[Scene] alias flags read failed for {quest}: {ex.Message}")) ? found : Array.Empty<ProtectedAlias>(),
            refKey);
        var scenes = new SceneRuntime(
            key => PlayRecordAccess.TryReadRecords(records => RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(records.Environment), key), out var scene, ex => GD.PushWarning($"[Scene] scene read failed for {key}: {ex.Message}")) ? scene : null,
            sceneHost,
            message => GD.Print($"[Scene] {message}"),
            quest => PlayRecordAccess.TryReadRecords(records => RadicleSceneSource.ReadBeginOnQuestStartScenes(RecordEnvironmentAdapter.Of(records.Environment), quest), out var questScenes, ex => GD.PushWarning($"[Scene] quest-start scenes read failed for {quest}: {ex.Message}")) ? questScenes : Array.Empty<string>(),
            (scene, quest, fragments, script, function) =>
                session.RunSceneFragment(scene, quest, fragments, script, function),
            () => session.InScriptCall);
        ops.LineStartsScene = scenes.LineStartsScene;
        ops.Aliases = sceneHost.Aliases;
        session.QuestStages.QuestStarted -= onQuestStarted;
        session.QuestStages.QuestStarted += onQuestStarted;
        session.QuestStages.QuestStopped -= onQuestStopped;
        session.QuestStages.QuestStopped += onQuestStopped;
        session.HostScenes(scenes);
        _activeScenes = scenes;
        session.QuestStages.QuestRestarting -= ForgetSaidLines;
        session.QuestStages.QuestRestarting += ForgetSaidLines;
        session.QuestStages.QuestReset -= ForgetSaidLines;
        session.QuestStages.QuestReset += ForgetSaidLines;
        Action<string> sceneLog = message => GD.Print($"[Scene] {message}");
        session.SceneWorld = sceneHost;
        session.SceneLog = sceneLog;
        printUnbound(new SceneNativeAdapters(
            session.Host,
            session.Gate,
            scenes,
            sceneHost,
            sceneLog,
            sceneHost.Aliases.Resolve).Bind());
        var locations = new LoadedAliasLocations();
        var references = new AliasReferenceCallbacks(PapyrusReferenceLookup.MemberHandle);
        session.AliasReferenceHost = references;
        session.AliasLocations = locations;
        printUnbound(new AliasNativeAdapters(session.Host, session.Gate, sceneHost.Aliases, references)
        {
            Locations = locations,
        }.Bind());
        printUnbound(new CollectionAliasNativeAdapters(
            session.Host,
            session.Gate,
            sceneHost.Aliases,
            references).Bind());
        return (sceneHost, scenes);
    }

    private static void ForgetSaidLines(string quest)
    {
        if (RadicleSceneSource.TryParseKey(quest, out var form)) SaidLines.Current.ForgetQuest(form);
    }

    private static IReadOnlyDictionary<int, string> ReadEventFills(string quest, StoryEventData data)
    {
        var previous = ActiveStoryEvent.Value;
        ActiveStoryEvent.Value = data;
        try
        {
            return PlayRecordAccess.TryReadRecords(records =>
            {
                var env = RecordEnvironmentAdapter.Of(records.Environment);
                var context = new QuestConditionContext(EngineLiveState.Store,
                    global => GlobalVariables.Current.Get(global.ToString()) ?? env.GlobalValue(global));
                return RadicleSceneSource.ReadEventFills(env, quest, data, context);
            }, out var fills, ex => GD.PushWarning($"[Scene] story event aliases read failed for {quest}: {ex.Message}"))
                && fills is not null ? fills : new Dictionary<int, string>();
        }
        finally
        {
            ActiveStoryEvent.Value = previous;
        }
    }

    internal static void UnhookQuestStart(GameSession? session, Action<string> onQuestStarted, Action<string> onQuestStopped)
    {
        if (session is not null)
        {
            session.QuestStages.QuestStarted -= onQuestStarted;
            session.QuestStages.QuestStopped -= onQuestStopped;
        }
        if (session is null || !ReferenceEquals(session, _aliasEssentialOwner)) return;
        NpcCombatDriver.CombatTargetChanged -= OnCombatTargetChanged;
        NpcCombatDriver.CombatStateChanged -= OnCombatStateChangedForScenes;
        NpcDialogue.ActiveChanged -= OnDialogueActiveChanged;
        ActorCombat.Killed -= OnActorKilled;
        LiveCombatTargets.Clear();
        LiveKillers.Clear();
        PackageTreeCache.Clear();
        EngineLiveState.Store.CombatTargetOf = null;
        EngineLiveState.Store.KillerOf = null;
        EngineLiveState.Store.LinkedRefOf = null;
        EngineLiveState.Store.PackageDataRefOf = null;
        EngineLiveState.Store.PackageDataValueOf = null;
        EngineLiveState.Store.CommandTargetRef = null;
        EngineLiveState.Store.EventCameraRef = null;
        EngineLiveState.Store.EventRefOf = null;
        ActorCombat.AliasEssentialReader = null;
        _activeScenes = null;
        _activeAliases = null;
        _aliasEssentialOwner = null;
    }

    private sealed class SceneWorldOps : ISceneWorldOps
    {
        private readonly GameSession _session;
        private readonly SceneWorld.PlaySoundDelegate _playSound;
        private readonly SceneDialogueSelector _dialogue;
        private readonly SceneSpeechPlayer _speech;

        internal SceneWorldOps(GameSession session, SceneWorld.PlaySoundDelegate playSound)
        {
            _session = session;
            _playSound = playSound;
            _dialogue = new SceneDialogueSelector(session);
            _speech = new SceneSpeechPlayer((string sound, string? source, out AudioStreamPlayer? player) => _playSound(sound, source, out player),
                quest => SceneWorld.RouteAt(quest, Distance, Position2D) == RadioRoute.Broadcast);
        }

        public Action<string, string?>? LineStartsScene { get; set; }

        public QuestAliasResolver? Aliases { get; set; }

        public string? LiveOf(AliasFillDef fill) => SceneActorLookup.LiveOf(fill);

        public bool IsPlayerLive() => ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node);

        public bool IsActorLive(string key) => SceneActorLookup.FindActor(key) is not null || SceneActorLookup.IsLiveReference(key);

        public double? Distance(string from, string to) =>
            PositionOf(from) is { } start && PositionOf(to) is { } end ? start.DistanceTo(end) : null;

        (double X, double Y)? ISceneWorldOps.PositionOf(string key) => Position2D(key);

        private (double X, double Y)? Position2D(string key) =>
            RawPositionOf(key) is { } at ? (at.X, at.Y) : null;

        private Godot.Vector3? PositionOf(string key) =>
            RawPositionOf(key) is { } at ? new Godot.Vector3((float)at.X, (float)at.Y, (float)at.Z) : null;

        private (double X, double Y, double Z)? RawPositionOf(string key) =>
            Engine.GetMainLoop() is SceneTree tree
            && (PapyrusReferenceLookup.ReferencePosition(tree, _session, PapyrusSessionHost.IsPlayerReference, key)
                ?? PapyrusReferenceLookup.RecordPosition(key)) is { } at
                ? at
                : null;

        public bool HasLiveSpeaker(string? actor, bool inPlayersHead, out SpeechResult failure) =>
            SceneActorLookup.TryResolveSpeaker(actor, inPlayersHead, out _, out _, out _, out failure);

        public bool HasPackageRunner(string actor) => RunnerOf(actor) is not null;

        public PackageMotion MotionOf(string actor, ActivePackage package) => RunnerOf(actor)?.MotionOf(package) ?? PackageMotion.Settled;

        private static PackageRunner? RunnerOf(string actor) =>
            ActorRegistry.Find(actor) is { } identity && GodotObject.IsInstanceValid(identity.Node)
                ? identity.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)
                : null;

        public ActivePackage? ReadForcedPackage(string package, string actor) => RadiclePackageSource.Instance.Forced(package, actor);

        public void SyncRadioQuest(GameSession gameSession, string? radioQuest) => UiRuntimeHost.SyncRadioQuest(gameSession, radioQuest);

        public bool StartConditionsHold(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions)
        {
            using var pinned = Pinned();
            return _dialogue.StartConditionsHold(scene, conditions);
        }

        public double? MaxDialogueDistance => _dialogue.MaxDialogueDistance();

        public double? GlobalValue(string global) => _dialogue.GlobalValue(global);

        public OpenCommonwealth.Services.Conditions.CtdaOutcome JudgeStartConditions(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions)
        {
            using var pinned = Pinned();
            return _dialogue.JudgeStartConditions(scene, conditions);
        }

        public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions)
        {
            using var pinned = Pinned();
            return _dialogue.ConditionInputs(scene, conditions);
        }

        private IDisposable? Pinned() => Aliases is { } aliases ? _dialogue.PinAliases(aliases) : null;

        public SpeechResult PlaySound(string context, string sound) => _speech.PlaySound(context, sound);

        public SpeechResult BroadcastSound(string context, string sound, string radioQuest) => _speech.BroadcastSound(context, sound, radioQuest);

        public void TickSpeech(double delta) => _speech.Tick(delta);

        public void PauseSpeech(string context, string actor, bool paused) => _speech.PauseSpeech(context, actor, paused);

        public void StopSpeech(string context, string actor) => _speech.StopSpeech(context, actor);

        public void ClearSpeech() => _speech.ClearAll();

        public SpeechResult SpeakTopic(SpeakTopicRequest request)
        {
            var records = (RecordSource)request.Records;
            if (!RecordKey.TryParse(request.TopicId, out var plugin, out var local) || records.Winner(new Radicle.Interop.FormKey(plugin, local)) is not { } topicRecord)
                return new SpeechResult(SpeechStatus.NoLine, 0, $"topic {request.TopicId} does not resolve");
            var speechRequest = new SceneTopicSpeechRequest
            {
                Context = request.Context,
                Records = records,
                Strings = records.Strings,
                TopicRecord = topicRecord,
                Actor = request.Actor,
                Aliases = request.Aliases,
                InPlayersHead = request.InPlayersHead,
                IsRadio = request.IsRadio,
                RadioQuest = request.RadioQuest,
                Unheard = request.Unheard,
                SceneLine = request.SceneLine,
                ChosenInfo = request.ChosenInfo,
            };
            if (speechRequest.IsRadio)
            {
                if (!SceneActorLookup.TryResolveRadioSpeaker(records, topicRecord, speechRequest.Actor, out var host, out var radioKey, out var radioNpc, out var offAir))
                    return offAir;
                return SpeakFromTopic(speechRequest with { InPlayersHead = true, SceneLine = false }, radioKey, host!, radioNpc);
            }
            if (SceneActorLookup.TryResolveSpeaker(speechRequest.Actor, speechRequest.InPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
                return SpeakFromTopic(speechRequest with { RadioQuest = null }, speakerKey, identity!, npc);
            if (SceneActorLookup.TryResolveTalkingReference(records, topicRecord, speechRequest.Actor, out var refNode, out var refKey, out var refNpc, out var noReference))
                return SpeakFromTopicOnNode(speechRequest with { RadioQuest = null }, refKey, refNode!, refNpc);
            return noReference.Status == SpeechStatus.ActorAbsent ? absent : noReference;
        }

        public SpeechResult SpeakCustomTopic(in SceneCustomTopicSpeechRequest request)
        {
            var records = (RecordSource)request.Records;
            if (!SceneActorLookup.TryResolveSpeaker(request.Actor, request.InPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
                return absent;
            var ordered = _dialogue.OrderedCustomTopics(records, request.KeywordKey);
            if (ordered is null)
                return new SpeechResult(SpeechStatus.NoLine, 0, $"no DIAL topic matches keyword {request.Keyword}");
            var reasons = new List<string>();
            SpeechResult? missingAudioFallback = null;
            foreach (var topicRecord in ordered)
            {
                var topicRequest = new SceneTopicSpeechRequest
                {
                    Context = request.Context,
                    Records = records,
                    Strings = records.Strings,
                    TopicRecord = topicRecord,
                    Actor = request.Actor,
                    Aliases = request.Aliases,
                    InPlayersHead = request.InPlayersHead,
                };
                var result = SpeakFromTopic(topicRequest, speakerKey, identity!, npc);
                if (result.Status == SpeechStatus.Spoken)
                    return result;
                if (result.Status == SpeechStatus.MissingAudio)
                {
                    missingAudioFallback ??= result;
                    continue;
                }
                reasons.Add(result.Detail);
            }
            if (missingAudioFallback is { } fallback)
                return fallback;
            return new SpeechResult(SpeechStatus.NoLine, 0, $"no eligible INFO for keyword {request.Keyword}: {string.Join("; ", reasons.Take(3))}");
        }

        private SpeechResult SpeakFromTopic(
            in SceneTopicSpeechRequest request,
            string speakerKey,
            ActorIdentity identity,
            Radicle.Interop.FormKey npc)
        {
            var sceneLine = request.SceneLine;
            var radioQuest = request.RadioQuest;
            Radicle.Interop.FormKey SpeakerOf(Radicle.Interop.FormKey? infoSpeaker) =>
                DialogueRules.SpeakerOf(npc, infoSpeaker, sceneLine, identity.Kind == ActorKind.Player, radioQuest is not null);
            var selection = new SceneLineSelectionRequest
            {
                Records = request.Records,
                Strings = request.Strings,
                TopicRecord = request.TopicRecord,
                SpeakerKey = speakerKey,
                Npc = npc,
                Aliases = request.Aliases,
                SpeakerOf = SpeakerOf,
                ActorIsPlayer = identity.Kind == ActorKind.Player && radioQuest is null,
                ChosenInfo = request.ChosenInfo,
            };
            if (!_dialogue.TrySelectLine(selection, out var line, out var failure)
                && (!sceneLine || identity.Kind == ActorKind.Player
                    || DialogueRules.VoiceOnlySpeaker(npc, TopicChildSpeakers(request.Records, request.TopicRecord)) is not { } voiced
                    || !_dialogue.TrySelectLine(selection with { Npc = voiced, SpeakerOf = _ => voiced, ActorIsPlayer = false }, out line, out _)))
                return failure;
            var finished = request.Unheard ? null : BeginLine(request.Records, line.Data, speakerKey);
            return Flagged(line.Data, _speech.Enqueue(request.Context, speakerKey, identity, request.Unheard ? line : MarkedOnStart(line), request.InPlayersHead || line.Recorded, radioQuest, finished));
        }

        private SpeechResult SpeakFromTopicOnNode(
            in SceneTopicSpeechRequest request,
            string speakerKey,
            Node3D hostNode,
            Radicle.Interop.FormKey npc)
        {
            var sceneLine = request.SceneLine;
            var radioQuest = request.RadioQuest;
            Radicle.Interop.FormKey SpeakerOf(Radicle.Interop.FormKey? infoSpeaker) =>
                DialogueRules.SpeakerOf(npc, infoSpeaker, sceneLine, false, radioQuest is not null);
            var records = request.Records;
            var aliasVoice = request.Aliases.ActiveSlotsFor(speakerKey)
                .Select(slot => records.AliasVoiceTypes(slot.Quest).TryGetValue(slot.Alias, out var voice) ? voice : (Radicle.Interop.FormKey?)null)
                .FirstOrDefault(voice => voice is not null);
            var selection = new SceneLineSelectionRequest
            {
                Records = records,
                Strings = request.Strings,
                TopicRecord = request.TopicRecord,
                SpeakerKey = speakerKey,
                Npc = npc,
                Aliases = request.Aliases,
                SpeakerOf = SpeakerOf,
                AliasVoiceType = aliasVoice,
            };
            if (!_dialogue.TrySelectLine(selection, out var line, out var failure))
                return failure;
            var finished = BeginLine(records, line.Data, speakerKey);
            return Flagged(line.Data, _speech.EnqueueOnNode(request.Context, speakerKey, hostNode, MarkedOnStart(line), request.InPlayersHead, radioQuest, finished));
        }

        private static List<Radicle.Interop.FormKey?> TopicChildSpeakers(RecordSource records, Radicle.Interop.Record topicRecord)
        {
            var typedSpeakers = records.TopicChildren(topicRecord).Select(i => records.DialogueInfo(i).Speaker).ToList();
            if (typedSpeakers.Count == 0) return typedSpeakers;
            var topicId = RecordKey.Format(records.Info(topicRecord).FormKey);
            var doorway = new List<Radicle.Interop.FormKey?>(typedSpeakers.Count);
            var ok = PlayRecordAccess.TryReadRecords(r => TopicChildSpeakers(new RadicleRecordReader(r), topicId, doorway), out _, ex => GD.PushWarning($"[Scene] topic children read failed for {topicId}: {ex.Message}"));
            return ok && doorway.Count == typedSpeakers.Count && doorway.Any(speaker => speaker is not null) ? doorway : typedSpeakers;
        }

        private static bool TopicChildSpeakers(IRecordReader reader, string topicId, List<Radicle.Interop.FormKey?> speakers)
        {
            for (var index = 0; index < SceneRecordAccess.TopicChildren(reader, topicId).Count; index++)
                speakers.Add(SceneRecordAccess.TopicChildSpeaker(reader, topicId, index));
            return true;
        }

        private static SpeechResult Flagged(DialogueInfoData data, SpeechResult result) =>
            result with { EndsScene = ((data.Info.Flags ?? 0) & DialogueConversation.EndRunningSceneFlag) != 0 };

        private SelectedSceneLine MarkedOnStart(SelectedSceneLine line) =>
            line with { OnStart = () => _dialogue.RecordsFor().Said(line.Data), Spent = () => _dialogue.RecordsFor().Spent(line.Data) };

        private Action? BeginLine(RecordSource records, DialogueInfoData data, string speakerKey)
        {
            if (records.Winner(data.Key) is not { } infoRecord) return null;
            var result = records.DialogueInfoResult(infoRecord);
            var infoId = RecordKey.Format(data.Key);
            var parse = InfoVmad.Of(result, raw => PlayRecordAccess.TryReadRecords(records => SceneRecordAccess.ResolveFormId(new RadicleRecordReader(records), infoId, raw), out string? resolved, ex => GD.PushWarning($"[Scene] line {data.Key}: form resolve failed: {ex.Message}")) ? resolved : null);
            if (parse.Failure is { } unreadable) GD.PushWarning($"[Scene] line {data.Key}: {unreadable}");
            var quest = data.Quest?.ToString();
            var startScene = data.Info.StartScene is { } target ? RecordKey.Format(target) : null;
            var startPhase = result.StartScenePhase is { Length: > 0 } name ? name : null;
            return SceneLineEffects.Begin(_session.QuestStages, quest, (int?)result.OnBeginStage, (int?)result.OnEndStage, parse,
                row => _session.RunInfoFragment(data.Key.ToString(), parse, row, speakerKey, quest),
                startScene is null ? null : () => LineStartsScene?.Invoke(startScene, startPhase),
                ((data.Info.Flags ?? 0) & DialogueConversation.StartSceneOnEndFlag) != 0,
                warning => GD.PushWarning($"[Scene] line {data.Key}: {warning}"));
        }
    }

    private sealed class LoadedAliasLocations : IAliasLocationSource
    {
        public bool TryLocationOfAlias(string quest, int alias, out string? location)
        {
            location = null;
            var foundFlag = false;
            string? foundLocation = null;
            var ok = PlayRecordAccess.TryReadRecords(records =>
            {
                foundFlag = RadicleSceneSource.TryReadLocationAlias(RecordEnvironmentAdapter.Of(records.Environment), quest, alias, out foundLocation);
                return foundFlag;
            }, out _, ex => GD.PushWarning($"[Scene] location alias read failed for {quest}#{alias}: {ex.Message}"));
            location = foundLocation;
            return ok && foundFlag;
        }
    }
}
