using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using Radicle.Interop;

namespace OpenCommonwealth;

public sealed class SceneWorld : ISceneWorld
{
    public delegate int PlaySoundDelegate(string sound, string? source, out AudioStreamPlayer? player);

    private readonly GameSession _session;
    private readonly SceneDialogueSelector _dialogue;
    private readonly SceneSpeechPlayer _speech;

    public SceneWorld(GameSession session, PlaySoundDelegate playSound)
    {
        _session = session;
        _dialogue = new SceneDialogueSelector(session);
        _speech = new SceneSpeechPlayer((string sound, string? source, out AudioStreamPlayer? player) => playSound(sound, source, out player));
        Aliases = new QuestAliasResolver(
            quest => PlayHost.TryReadRecords(r => RadicleSceneSource.ReadAliasFills(r.Environment, quest), out var fills, ex => GD.PushWarning($"SceneWorld.SceneWorld alias fills record read failed: {ex.Message}")) ? fills : [],
            SceneActorLookup.LiveOf,
            () => PlayHost.TryReadRecords(r => r.Environment, out var env, ex => GD.PushWarning($"SceneWorld.SceneWorld alias version record read failed: {ex.Message}")) ? env : null);
        session.QuestStages.QuestReset += Aliases.ClearQuest;
    }

    public QuestAliasResolver Aliases { get; }

    public PackageOverrideBook<ActivePackage> Overrides { get; } = new();

    public SpeechResult PlaySound(string context, string sound) => _speech.PlaySound(context, sound);

    public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions) =>
        _dialogue.StartConditionsHold(scene, conditions);

    public static bool SameForm(string? a, string? b) => SceneActorLookup.SameForm(a, b);

    public string? ResolveActor(string quest, int alias)
    {
        if (alias == SceneRuntime.PlayerAliasId)
            return ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node) ? SceneRuntime.PlayerRefKey : null;
        return Aliases.Resolve(quest, alias) is { } key && SceneActorLookup.FindActor(key) is not null ? key : null;
    }

    public SpeechResult Speak(string context, string topic, string? actor) => Speak(context, topic, actor, inPlayersHead: false);

    public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead) => Speak(context, topic, actor, inPlayersHead, sceneLine: false);

    public SpeechResult SpeakSceneLine(string context, string topic, string? actor) => Speak(context, topic, actor, inPlayersHead: false, sceneLine: true);

    private SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead, bool sceneLine)
    {
        if (!PlayHost.TryReadRecords(r => (r, r.Environment), out var source, ex => GD.PushWarning($"SceneWorld.Speak record read failed: {ex.Message}")))
            return new SpeechResult(SpeechStatus.NoLine, 0, "records are not loaded");
        var (records, env) = source;
        if (!GameLoader.TryParseKey(topic, out var topicKey) || env.Winner(topicKey) is not { } topicRecord)
        {
            if (!SceneActorLookup.TryResolveSpeaker(actor, inPlayersHead, out _, out _, out _, out var missing))
                return missing;
            return new SpeechResult(SpeechStatus.NoLine, 0, $"topic {topic} does not resolve");
        }
        var radioQuest = env.DialogueTopic(topicRecord).Quest?.ToString();
        UiRuntimeHost.SyncRadioQuest(_session, radioQuest);
        var route = RadioBroadcaster.Shared.Route(radioQuest);
        if (route != RadioRoute.NotRadio)
        {
            if (!SceneActorLookup.TryResolveRadioSpeaker(env, actor, out var host, out var radioKey, out var radioNpc, out var offAir))
                return offAir;
            return SpeakFromTopic(context, env, records.Strings, topicRecord, radioKey, host!, radioNpc, true, radioQuest);
        }
        if (!SceneActorLookup.TryResolveSpeaker(actor, inPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
            return absent;
        return SpeakFromTopic(context, env, records.Strings, topicRecord, speakerKey, identity!, npc, inPlayersHead, sceneLine: sceneLine);
    }

    public SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false)
    {
        if (!SceneActorLookup.TryResolveSpeaker(actor, inPlayersHead, out var identity, out var speakerKey, out var npc, out var absent))
            return absent;
        if (string.IsNullOrWhiteSpace(keyword) || !GameLoader.TryParseKey(keyword, out var keywordKey))
            return new SpeechResult(SpeechStatus.NoLine, 0, $"custom dialogue keyword '{keyword}' is invalid");
        if (!PlayHost.TryReadRecords(r => (r, r.Environment), out var source, ex => GD.PushWarning($"SceneWorld.SpeakCustom record read failed: {ex.Message}")))
            return new SpeechResult(SpeechStatus.NoLine, 0, "records are not loaded");
        var (records, env) = source;
        var ordered = _dialogue.OrderedCustomTopics(env, keywordKey);
        if (ordered is null)
            return new SpeechResult(SpeechStatus.NoLine, 0, $"no DIAL topic matches keyword {keyword}");
        var reasons = new List<string>();
        foreach (var topicRecord in ordered)
        {
            var result = SpeakFromTopic(context, env, records.Strings, topicRecord, speakerKey, identity!, npc, inPlayersHead);
            if (result.Status is SpeechStatus.Spoken or SpeechStatus.MissingAudio)
                return result;
            reasons.Add(result.Detail);
        }
        return new SpeechResult(SpeechStatus.NoLine, 0, $"no eligible INFO for keyword {keyword}: {string.Join("; ", reasons.Take(3))}");
    }

    public void Tick(double delta) => _speech.Tick(delta);

    public void StopSpeech(string context, string actor) => _speech.StopSpeech(context, actor);

    public void ClearAll()
    {
        Aliases.ClearAll();
        Overrides.Clear();
        _speech.ClearAll();
    }

    public PackageResult BeginPackage(string context, string package, string? actor)
    {
        if (actor is null || ActorRegistry.Find(actor) is not { } identity || !GodotObject.IsInstanceValid(identity.Node) || identity.Node.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName) is null)
            return new(false, "the actor has no PackageRunner");
        if (RadiclePackageSource.Instance.Forced(package) is not { } active) return new(false, $"package {package} is not a readable PACK record");
        var invocation = Overrides.Begin(actor, package, active);
        return new(true, $"forced kind={active.Kind} procedure={active.Procedure}", invocation);
    }

    public void EndPackage(string package, string? actor, object? invocation)
    {
        if (invocation is PackageOverrideBook<ActivePackage>.Invocation token) Overrides.End(token);
    }

    public bool SetStage(string quest, int stage) => _session.QuestStages.Apply(quest, QuestNative.SetStage, stage);

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, FormKey?> questOf, Func<string, QuestState> stateOf) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, questOf, stateOf);

    private SpeechResult SpeakFromTopic(
        string context,
        RadicleEnvironment env,
        StringTables? strings,
        Record topicRecord,
        string speakerKey,
        ActorIdentity identity,
        FormKey npc,
        bool inPlayersHead,
        string? radioQuest = null,
        bool sceneLine = false)
    {
        FormKey SpeakerOf(FormKey? infoSpeaker) =>
            DialogueRules.SpeakerOf(npc, infoSpeaker, sceneLine, identity.Kind == ActorKind.Player, radioQuest is not null);
        if (!_dialogue.TrySelectLine(env, strings, topicRecord, speakerKey, npc, Aliases, SpeakerOf, out var line, out var failure))
            return failure;
        return _speech.Enqueue(context, speakerKey, identity, line, inPlayersHead || line.Recorded, radioQuest);
    }
}
