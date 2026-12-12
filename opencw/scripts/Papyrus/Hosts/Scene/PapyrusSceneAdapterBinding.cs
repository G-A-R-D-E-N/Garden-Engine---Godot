using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

internal static class PapyrusSceneAdapterBinding
{
    internal static (SceneWorld SceneHost, SceneRuntime Scenes) Bind(
        GameSession session,
        SceneWorld.PlaySoundDelegate playSound,
        Action<AdapterReport> printUnbound,
        Action<string> onQuestStarted)
    {
        var ops = new SceneWorldOps(session, playSound);
        var sceneHost = new SceneWorld(session, ops);
        sceneHost.Aliases.OnReferenceHeld = refKey => session.PromoteToPersistent(refKey);
        session.ResolveQuestAlias = sceneHost.Aliases.Resolve;
        var scenes = new SceneRuntime(
            key => PlayRecordAccess.TryReadRecords(records => RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(records.Environment), key), out var scene, ex => GD.PushWarning($"[Scene] scene read failed for {key}: {ex.Message}")) ? scene : null,
            sceneHost,
            message => GD.Print($"[Scene] {message}"),
            quest => PlayRecordAccess.TryReadRecords(records => RadicleSceneSource.ReadBeginOnQuestStartScenes(RecordEnvironmentAdapter.Of(records.Environment), quest), out var questScenes, ex => GD.PushWarning($"[Scene] quest-start scenes read failed for {quest}: {ex.Message}")) ? questScenes : Array.Empty<string>(),
            (scene, quest, fragments, script, function) =>
                session.RunSceneFragment(scene, quest, fragments, script, function));
        ops.LineStartsScene = scenes.LineStartsScene;
        session.QuestStages.QuestStarted -= onQuestStarted;
        session.QuestStages.QuestStarted += onQuestStarted;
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

    internal static void UnhookQuestStart(GameSession? session, Action<string> onQuestStarted)
    {
        if (session is not null) session.QuestStages.QuestStarted -= onQuestStarted;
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
            _speech = new SceneSpeechPlayer((string sound, string? source, out AudioStreamPlayer? player) => _playSound(sound, source, out player));
        }

        public Action<string, string?>? LineStartsScene { get; set; }

        public string? LiveOf(AliasFillDef fill) => SceneActorLookup.LiveOf(fill);

        public bool IsPlayerLive() => ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node);

        public bool IsActorLive(string key) => SceneActorLookup.FindActor(key) is not null || SceneActorLookup.IsLiveReference(key);

        public double? Distance(string from, string to) =>
            PositionOf(from) is { } start && PositionOf(to) is { } end ? start.DistanceTo(end) : null;

        private Godot.Vector3? PositionOf(string key) =>
            Engine.GetMainLoop() is SceneTree tree
            && (PapyrusReferenceLookup.ReferencePosition(tree, _session, PapyrusSessionHost.IsPlayerReference, key)
                ?? PapyrusReferenceLookup.RecordPosition(key)) is { } at
                ? new Godot.Vector3((float)at.X, (float)at.Y, (float)at.Z)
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

        public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions) =>
            _dialogue.StartConditionsHold(scene, conditions);

        public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions) =>
            _dialogue.ConditionInputs(scene, conditions);

        public SpeechResult PlaySound(string context, string sound) => _speech.PlaySound(context, sound);

        public void TickSpeech(double delta) => _speech.Tick(delta);

        public void StopSpeech(string context, string actor) => _speech.StopSpeech(context, actor);

        public void ClearSpeech() => _speech.ClearAll();

        private sealed class TopicSpeakContext
        {
            public required string Context { get; init; }
            public required IRecordSource Source { get; init; }
            public required Record TopicRecord { get; init; }
            public required string SpeakerKey { get; init; }
            public required FormKey Npc { get; init; }
            public required QuestAliasResolver Aliases { get; init; }
            public bool InPlayersHead { get; init; }
            public string? RadioQuest { get; init; }
            public bool SceneLine { get; init; }
        }

        public SpeechResult SpeakTopic(SpeakTopicRequest request)
        {
            var source = request.Records;
            var env = source.Environment;
            if (!RecordKey.TryParse(request.TopicId, out var plugin, out var local) || env.Winner(new FormKey(plugin, local)) is not { } topicRecord)
                return new SpeechResult(SpeechStatus.NoLine, 0, $"topic {request.TopicId} does not resolve");
            if (request.IsRadio)
            {
                if (!SceneActorLookup.TryResolveRadioSpeaker(source, topicRecord, request.Actor, out var host, out var radioKey, out var radioNpc, out var offAir))
                    return offAir;
                return SpeakFromTopic(new TopicSpeakContext
                {
                    Context = request.Context, Source = source, TopicRecord = topicRecord, SpeakerKey = radioKey,
                    Npc = radioNpc, Aliases = request.Aliases, InPlayersHead = true, RadioQuest = request.RadioQuest, SceneLine = false,
                }, host!);
            }
            if (SceneActorLookup.TryResolveSpeaker(request.Actor, request.InPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
                return SpeakFromTopic(new TopicSpeakContext
                {
                    Context = request.Context, Source = source, TopicRecord = topicRecord, SpeakerKey = speakerKey,
                    Npc = npc, Aliases = request.Aliases, InPlayersHead = request.InPlayersHead, RadioQuest = null, SceneLine = request.SceneLine,
                }, identity!);
            if (SceneActorLookup.TryResolveTalkingReference(source, topicRecord, request.Actor, out var refNode, out var refKey, out var refNpc, out var noReference))
                return SpeakFromTopicOnNode(new TopicSpeakContext
                {
                    Context = request.Context, Source = source, TopicRecord = topicRecord, SpeakerKey = refKey,
                    Npc = refNpc, Aliases = request.Aliases, InPlayersHead = request.InPlayersHead, RadioQuest = null, SceneLine = request.SceneLine,
                }, refNode!);
            return noReference.Status == SpeechStatus.ActorAbsent ? absent : noReference;
        }

        public SpeechResult SpeakCustomTopic(
            string context,
            IRecordSource records,
            string keyword,
            FormKey keywordKey,
            string? actor,
            QuestAliasResolver aliases,
            bool inPlayersHead)
        {
            if (!SceneActorLookup.TryResolveSpeaker(actor, inPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
                return absent;
            var ordered = _dialogue.OrderedCustomTopics(records, keywordKey);
            if (ordered is null)
                return new SpeechResult(SpeechStatus.NoLine, 0, $"no DIAL topic matches keyword {keyword}");
            var reasons = new List<string>();
            SpeechResult? missingAudioFallback = null;
            foreach (var topicRecord in ordered)
            {
                var result = SpeakFromTopic(new TopicSpeakContext
                {
                    Context = context, Source = records, TopicRecord = topicRecord, SpeakerKey = speakerKey,
                    Npc = npc, Aliases = aliases, InPlayersHead = inPlayersHead, RadioQuest = null, SceneLine = false,
                }, identity!);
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
            return new SpeechResult(SpeechStatus.NoLine, 0, $"no eligible INFO for keyword {keyword}: {string.Join("; ", reasons.Take(3))}");
        }

        private SpeechResult SpeakFromTopic(TopicSpeakContext req, ActorIdentity identity)
        {
            FormKey SpeakerOf(FormKey? infoSpeaker) =>
                DialogueRules.SpeakerOf(req.Npc, infoSpeaker, req.SceneLine, identity.Kind == ActorKind.Player, req.RadioQuest is not null);
            var primary = new SceneLineQuery
            {
                Source = req.Source, TopicRecord = req.TopicRecord, SpeakerKey = req.SpeakerKey, Npc = req.Npc,
                Aliases = req.Aliases, SpeakerOf = SpeakerOf, ActorIsPlayer = identity.Kind == ActorKind.Player && req.RadioQuest is null,
            };
            if (!_dialogue.TrySelectLine(primary, out var line, out var failure)
                && (!req.SceneLine || identity.Kind == ActorKind.Player
                    || DialogueRules.VoiceOnlySpeaker(req.Npc, TopicChildSpeakers(req.Source, req.TopicRecord)) is not { } voiced
                    || !_dialogue.TrySelectLine(new SceneLineQuery
                    {
                        Source = req.Source, TopicRecord = req.TopicRecord, SpeakerKey = req.SpeakerKey, Npc = voiced,
                        Aliases = req.Aliases, SpeakerOf = _ => voiced,
                    }, out line, out _)))
                return failure;
            var finished = BeginLine(req.Source, line.Data, req.SpeakerKey);
            return Flagged(line.Data, _speech.Enqueue(req.Context, req.SpeakerKey, identity, line, req.InPlayersHead || line.Recorded, req.RadioQuest, finished));
        }

        private SpeechResult SpeakFromTopicOnNode(TopicSpeakContext req, Node3D hostNode)
        {
            FormKey SpeakerOf(FormKey? infoSpeaker) =>
                DialogueRules.SpeakerOf(req.Npc, infoSpeaker, req.SceneLine, false, req.RadioQuest is not null);
            var aliasVoice = req.Aliases.ActiveSlotsFor(req.SpeakerKey)
                .Select(slot => RadicleSceneAliasReader.ReadAliasVoiceTypes(RecordEnvironmentAdapter.Of(req.Source.Environment), slot.Quest).TryGetValue(slot.Alias, out var voice) ? voice : (FormKey?)null)
                .FirstOrDefault(voice => voice is not null);
            var query = new SceneLineQuery
            {
                Source = req.Source, TopicRecord = req.TopicRecord, SpeakerKey = req.SpeakerKey, Npc = req.Npc,
                Aliases = req.Aliases, SpeakerOf = SpeakerOf, ActorIsPlayer = false, AliasVoiceType = aliasVoice,
            };
            if (!_dialogue.TrySelectLine(query, out var line, out var failure))
                return failure;
            var finished = BeginLine(req.Source, line.Data, req.SpeakerKey);
            return Flagged(line.Data, _speech.EnqueueOnNode(req.Context, req.SpeakerKey, hostNode, line, req.InPlayersHead, req.RadioQuest, finished));
        }

        private static List<FormKey?> TopicChildSpeakers(IRecordSource source, Record topicRecord)
        {
            var env = source.Environment;
            var typedSpeakers = env.TopicChildren(topicRecord).Select(i => env.DialogueInfo(i).Speaker).ToList();
            if (typedSpeakers.Count == 0) return typedSpeakers;
            var topicId = RecordKey.Format(env.Info(topicRecord).FormKey);
            var doorway = new List<FormKey?>(typedSpeakers.Count);
            var ok = PlayRecordAccess.TryReadRecords(records => TopicChildSpeakers(new RadicleRecordReader(records), topicId, doorway), out _, ex => GD.PushWarning($"[Scene] topic children read failed for {topicId}: {ex.Message}"));
            return ok && doorway.Count == typedSpeakers.Count && doorway.Any(speaker => speaker is not null) ? doorway : typedSpeakers;
        }

        private static bool TopicChildSpeakers(IRecordReader reader, string topicId, List<FormKey?> speakers)
        {
            for (var index = 0; index < SceneRecordAccess.TopicChildren(reader, topicId).Count; index++)
                speakers.Add(SceneRecordAccess.TopicChildSpeaker(reader, topicId, index));
            return true;
        }

        private static SpeechResult Flagged(DialogueInfoData data, SpeechResult result) =>
            result with { EndsScene = ((data.Info.Flags ?? 0) & DialogueConversation.EndRunningSceneFlag) != 0 };

        private Action? BeginLine(IRecordSource source, DialogueInfoData data, string speakerKey)
        {
            var env = source.Environment;
            if (env.Winner(data.Key) is not { } infoRecord) return null;
            var result = env.DialogueInfoResult(infoRecord);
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
