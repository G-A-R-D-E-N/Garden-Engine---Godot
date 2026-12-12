using Godot;
using OpenCommonwealth.Core.Diagnostics;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth;

internal sealed class SpeakTopicRequest
{
    public required string Context { get; init; }
    public required IRecordSource Records { get; init; }
    public required string TopicId { get; init; }
    public string? Actor { get; init; }
    public required QuestAliasResolver Aliases { get; init; }
    public bool InPlayersHead { get; init; }
    public bool IsRadio { get; init; }
    public string? RadioQuest { get; init; }
    public bool SceneLine { get; init; }
}

internal interface ISceneWorldOps
{
    string? LiveOf(AliasFillDef fill);
    bool IsPlayerLive();
    bool IsActorLive(string key);
    double? Distance(string from, string to);
    bool HasLiveSpeaker(string? actor, bool inPlayersHead, out SpeechResult failure);
    bool HasPackageRunner(string actor);
    ActivePackage? ReadForcedPackage(string package, string actor);
    PackageMotion MotionOf(string actor, ActivePackage package);
    void SyncRadioQuest(GameSession session, string? radioQuest);
    bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions);
    IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions);
    SpeechResult PlaySound(string context, string sound);
    void TickSpeech(double delta);
    void StopSpeech(string context, string actor);
    void ClearSpeech();
    SpeechResult SpeakTopic(SpeakTopicRequest request);
    SpeechResult SpeakCustomTopic(
        string context,
        IRecordSource records,
        string keyword,
        FormKey keywordKey,
        string? actor,
        QuestAliasResolver aliases,
        bool inPlayersHead);
}

public sealed class SceneWorld : ISceneWorld
{
    public delegate int PlaySoundDelegate(string sound, string? source, out AudioStreamPlayer? player);

    private readonly GameSession _session;
    private readonly ISceneWorldOps _ops;
    private readonly SceneChoicePrompt _choices;
    private readonly HashSet<string> _syncedRadioQuests = new(StringComparer.OrdinalIgnoreCase);

    internal SceneWorld(GameSession session, ISceneWorldOps ops)
    {
        _session = session;
        _ops = ops;
        _choices = new SceneChoicePrompt(session, this);
        Aliases = new QuestAliasResolver(
            quest => PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(r.Environment), quest), out var fills, ex => GD.PushWarning($"SceneWorld.SceneWorld alias fills record read failed: {ex.Message}")) ? fills : [],
            _ops.LiveOf,
            () => PlayRecordAccess.TryReadRecords(r => (IRecordSource)r, out var source, ex => GD.PushWarning($"SceneWorld.SceneWorld alias version record read failed: {ex.Message}")) ? source : null);
        session.QuestStages.QuestReset += Aliases.ClearQuest;
        session.QuestStages.QuestStarted += CreateAliasReferences;
    }

    private void CreateAliasReferences(string quest)
    {
        if (!PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadAliasCreates(RecordEnvironmentAdapter.Of(r.Environment), quest), out var creates, ex => GD.PushWarning($"SceneWorld.CreateAliasReferences record read failed: {ex.Message}"))) return;
        try
        {
            Aliases.CreateReferences(creates, PlaceCreated);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"SceneWorld.CreateAliasReferences {quest}: placement failed: {ex.Message}");
        }
    }

    internal void RetryAliasCreates()
    {
        try { Aliases.RetryCreates(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"SceneWorld.RetryAliasCreates: placement failed: {ex.Message}"); }
    }

    private string? PlaceCreated(string anchor, AliasCreateDef create) =>
        _session.QuestStages.StateOf(create.Quest) == QuestState.Running
            ? _session.Services?.WorldMutation.PlaceAtReference(anchor, create.Object, 1, false, create.Disabled)
            : null;

    public QuestAliasResolver Aliases { get; }

    public PackageOverrideBook<ActivePackage> Overrides { get; } = new();

    public SpeechResult PlaySound(string context, string sound) => _ops.PlaySound(context, sound);

    public SpeechResult PlayRadioSound(string context, string sound, string? radioQuest)
    {
        SyncRadioQuestOnce(radioQuest);
        if (RouteAt(radioQuest) != RadioRoute.Broadcast)
        {
            if (_reportedUntunedStations.Add($"{context}|{radioQuest ?? "-"}"))
                GardenDiagnostics.ReportUntunedStationWarning(context, radioQuest, -1, "station is not tuned");
            return new SpeechResult(SpeechStatus.NoLine, 0, $"radio station {radioQuest ?? "-"} is not tuned");
        }
        return _ops.PlaySound(context, sound);
    }

    public bool IsUntunedRadioQuest(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest)) return false;
        SyncRadioQuestOnce(quest);
        return RadioBroadcaster.Shared.IsUntuned(quest);
    }

    private RadioRoute RouteAt(string? radioQuest)
    {
        var route = RadioBroadcaster.Shared.Route(radioQuest);
        if (route != RadioRoute.Broadcast || radioQuest is null
            || RadioBroadcaster.Shared.Tuned is not { } tuned
            || RadioBroadcaster.Shared.StationOf(tuned) is not { } station)
            return route;
        return _ops.Distance(SceneRuntime.PlayerRefKey, station.Transmitter) is { } metres
            ? RadioBroadcaster.Shared.RouteAt(radioQuest, metres * Services.WorldScale.UnitsPerMeter)
            : route;
    }

    private void SyncRadioQuestOnce(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || !_syncedRadioQuests.Add(quest)) return;
        _ops.SyncRadioQuest(_session, quest);
    }

    public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions) =>
        _ops.StartConditionsHold(scene, conditions);

    public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions) =>
        _ops.ConditionInputs(scene, conditions);

    public string? ResolveActor(string quest, int alias)
    {
        if (alias == SceneRuntime.PlayerAliasId)
            return _ops.IsPlayerLive() ? SceneRuntime.PlayerRefKey : null;
        return Aliases.Resolve(quest, alias) is { } key && _ops.IsActorLive(key) ? key : null;
    }

    public string? ResolveReference(string quest, int alias) =>
        alias == SceneRuntime.PlayerAliasId ? SceneRuntime.PlayerRefKey : Aliases.Inspect(quest, alias);

    public SpeechResult Speak(string context, string topic, string? actor) => Speak(context, topic, actor, inPlayersHead: false);

    private readonly HashSet<string> _reportedUntunedStations = new(StringComparer.OrdinalIgnoreCase);

    public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead) => Speak(context, topic, actor, inPlayersHead, sceneLine: false);

    public SpeechResult SpeakSceneLine(string context, string topic, string? actor) => Speak(context, topic, actor, inPlayersHead: false, sceneLine: true);

    private SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead, bool sceneLine)
    {
        if (!PlayRecordAccess.TryReadRecords(source =>
            {
                var reader = new RadicleRecordReader(source);
                var topicId = RecordDoorwayLookups.TopicId(reader, topic);
                var radioQuest = topicId is null ? null : RecordDoorwayLookups.TopicQuest(reader, topicId);
                return (Source: source, TopicId: topicId, RadioQuest: radioQuest, Failures: reader.FailureCount);
            }, out var resolved, ex => GD.PushWarning($"SceneWorld.Speak record read failed: {ex.Message}")))
            return new SpeechResult(SpeechStatus.NoLine, 0, "records are not loaded");
        if (resolved.Failures > 0)
            GD.PushWarning($"SceneWorld.Speak topic {topic} record read failed {resolved.Failures} time(s)");
        if (resolved.TopicId is not { } topicId)
        {
            if (!_ops.HasLiveSpeaker(actor, inPlayersHead, out var missing))
            {
                GardenDiagnostics.ReportSpeakerResolutionFailure(context, actor, $"no live speaker for topic {topic}");
                return missing;
            }
            return new SpeechResult(SpeechStatus.NoLine, 0, $"topic {topic} does not resolve");
        }
        var radioQuest = resolved.RadioQuest;
        _ops.SyncRadioQuest(_session, radioQuest);
        var route = RouteAt(radioQuest);
        if (route == RadioRoute.OffAir)
        {
            if (_reportedUntunedStations.Add($"{context}|{radioQuest ?? "-"}"))
                GardenDiagnostics.ReportUntunedStationWarning(context, radioQuest, -1, "station is not tuned");
            return new SpeechResult(SpeechStatus.NoLine, 0, $"radio station {radioQuest ?? "-"} is not tuned");
        }
        bool isRadio = route != RadioRoute.NotRadio;
        return _ops.SpeakTopic(new SpeakTopicRequest
        {
            Context = context,
            Records = resolved.Source,
            TopicId = topicId,
            Actor = actor,
            Aliases = Aliases,
            InPlayersHead = inPlayersHead,
            IsRadio = isRadio,
            RadioQuest = isRadio ? radioQuest : null,
            SceneLine = sceneLine,
        });
    }

    public SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false)
    {
        if (!_ops.HasLiveSpeaker(actor, inPlayersHead, out var absent))
        {
            GardenDiagnostics.ReportSpeakerResolutionFailure(context, actor, $"no live speaker for custom keyword '{keyword}'");
            return absent;
        }
        if (string.IsNullOrWhiteSpace(keyword) || !GameLoader.TryParseKey(keyword, out var keywordKey))
            return new SpeechResult(SpeechStatus.NoLine, 0, $"custom dialogue keyword '{keyword}' is invalid");
        if (!PlayRecordAccess.TryReadRecords(source => source, out var records, ex => GD.PushWarning($"SceneWorld.SpeakCustom record read failed: {ex.Message}")))
            return new SpeechResult(SpeechStatus.NoLine, 0, "records are not loaded");
        return _ops.SpeakCustomTopic(context, records, keyword, keywordKey, actor, Aliases, inPlayersHead);
    }

    public SpeechCompletion? AskPlayer(string scene, int phase, string? actor) => _choices.Ask(scene, phase, actor);

    public void Tick(double delta)
    {
        _ops.TickSpeech(delta);
        _choices.Tick(delta);
    }

    public void StopSpeech(string context, string actor) => _ops.StopSpeech(context, actor);

    public void ClearAll()
    {
        Aliases.ClearAll();
        Overrides.Clear();
        _choices.Clear();
        _ops.ClearSpeech();
        _syncedRadioQuests.Clear();
        _reportedUntunedStations.Clear();
    }

    public PackageResult BeginPackage(string context, string package, string? actor)
    {
        if (actor is null || !_ops.HasPackageRunner(actor))
            return new(false, "the actor has no PackageRunner");
        if (_ops.ReadForcedPackage(package, actor) is not { } active) return new(false, $"package {package} is not a readable PACK record");
        var invocation = Overrides.Begin(actor, package, active);
        return new(true, $"forced kind={active.Kind} procedure={active.Procedure}", invocation);
    }

    public ActivePackage? CurrentOverrideOf(string actor) =>
        Overrides.Reread(actor, token => _ops.ReadForcedPackage(token.Package, actor));

    public void EndPackage(string package, string? actor, object? invocation)
    {
        if (invocation is PackageOverrideBook<ActivePackage>.Invocation token) Overrides.End(token);
    }

    public PackageMotion MotionOf(object? invocation) =>
        invocation is not PackageOverrideBook<ActivePackage>.Invocation { Value.Kind: PackageProcedureKind.Travel or PackageProcedureKind.Escort } token
            ? PackageMotion.Settled
            : Overrides.InvocationOf(token.Actor) == token ? _ops.MotionOf(token.Actor, token.Value) : PackageMotion.NotStarted;

    public bool SetStage(string quest, int stage) => _session.QuestStages.Apply(quest, QuestNative.SetStage, stage);

    public bool? StageDone(string quest, int stage) => _session.QuestStages.StageDone(quest, stage);

    public double? Distance(string from, string to) => _ops.Distance(from, to);

    public bool? Is3DLoaded(string reference) => _session.Services?.WorldQuery.IsReferenceLoaded(reference);

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, FormKey?> questOf, Func<string, QuestState> stateOf) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, questOf, stateOf);
}
