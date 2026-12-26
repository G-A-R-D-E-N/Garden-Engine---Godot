using Godot;
using OpenCommonwealth.Core.Diagnostics;
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Records;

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
    public bool Unheard { get; init; }
    public bool SceneLine { get; init; }
    public Radicle.Interop.FormKey? ChosenInfo { get; init; }
}

internal readonly record struct SceneTopicSpeechRequest
{
    public required string Context { get; init; }
    public required RecordSource Records { get; init; }
    public Radicle.Interop.StringTables? Strings { get; init; }
    public required Radicle.Interop.Record TopicRecord { get; init; }
    public string? Actor { get; init; }
    public required QuestAliasResolver Aliases { get; init; }
    public bool InPlayersHead { get; init; }
    public bool IsRadio { get; init; }
    public string? RadioQuest { get; init; }
    public bool Unheard { get; init; }
    public bool SceneLine { get; init; }
    public Radicle.Interop.FormKey? ChosenInfo { get; init; }
}

internal readonly record struct SceneCustomTopicSpeechRequest
{
    public required string Context { get; init; }
    public required IRecordSource Records { get; init; }
    public required string Keyword { get; init; }
    public Radicle.Interop.FormKey KeywordKey { get; init; }
    public string? Actor { get; init; }
    public required QuestAliasResolver Aliases { get; init; }
    public bool InPlayersHead { get; init; }
}
internal interface ISceneWorldOps
{
    string? LiveOf(AliasFillDef fill);
    bool IsPlayerLive();
    bool IsActorLive(string key);
    double? Distance(string from, string to);
    (double X, double Y)? PositionOf(string key) => null;
    bool HasLiveSpeaker(string? actor, bool inPlayersHead, out SpeechResult failure);
    bool HasPackageRunner(string actor);
    ActivePackage? ReadForcedPackage(string package, string actor);
    PackageMotion MotionOf(string actor, ActivePackage package);
    void SyncRadioQuest(GameSession session, string? radioQuest);
    bool StartConditionsHold(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions);
    OpenCommonwealth.Services.Conditions.CtdaOutcome JudgeStartConditions(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions);
    IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions);
    double? MaxDialogueDistance { get; }
    double? GlobalValue(string global);
    SpeechResult PlaySound(string context, string sound);
    SpeechResult BroadcastSound(string context, string sound, string radioQuest);
    void TickSpeech(double delta);
    void PauseSpeech(string context, string actor, bool paused);
    void StopSpeech(string context, string actor);
    void ClearSpeech();
    SpeechResult SpeakTopic(SpeakTopicRequest request);
    SpeechResult SpeakCustomTopic(in SceneCustomTopicSpeechRequest request);
}

public sealed class SceneWorld : ISceneWorld, IQuestAliasDataOwner
{
    public delegate int PlaySoundDelegate(string sound, string? source, out AudioStreamPlayer? player);

    private readonly GameSession _session;
    private readonly ISceneWorldOps _ops;
    private readonly SceneChoicePrompt _choices;
    private readonly HashSet<string> _syncedRadioQuests = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reportedPlaceFailures = new(StringComparer.Ordinal);

    internal SceneWorld(GameSession session, ISceneWorldOps ops)
    {
        _session = session;
        _ops = ops;
        _choices = new SceneChoicePrompt(session, this);
        Aliases = new QuestAliasResolver(
            quest => PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(r.Environment), quest), out var fills, ex => GD.PushWarning($"SceneWorld.SceneWorld alias fills record read failed: {ex.Message}")) ? fills : [],
            _ops.LiveOf,
            () => PlayRecordAccess.TryReadRecords(r => (IRecordSource)r, out var source, ex => GD.PushWarning($"SceneWorld.SceneWorld alias version record read failed: {ex.Message}")) ? source : null,
            anchor => RadicleFormLookup.PlacementWithCell(anchor)?.CellKey);
        session.QuestStages.QuestReset += ReleaseAliasGrants;
        session.QuestStages.QuestStopped += ReleaseAliasGrants;
        Aliases.Follow(session.QuestStages, () => _session.StoppingQuestsForLoad);
        session.QuestStages.QuestRolledBack += ReleaseAliasGrants;
        session.QuestStages.QuestStarted += FillQuestAliases;
        session.QuestStages.QuestStarted += SyncAliasGrants;
        Aliases.AliasChanged += SyncAliasGrants;
        Aliases.AliasChanged += _ => _aliasesChanged = true;
        session.ServicesChanged += OwnAliasData;
        OwnAliasData();
    }

    /* Ordering: registers as soon as services exist, before any quest script runs. */
    private void OwnAliasData()
    {
        if (_session.Services?.QuestScenes is not { } questScenes || ReferenceEquals(questScenes, _aliasDataKey)) return;
        AliasDataNativeAdapters.Owners.AddOrUpdate(_aliasDataKey = questScenes, this);
    }

    private OpenCommonwealth.Core.IQuestSceneService? _aliasDataKey;

    public void SetTextData(string refKey, string token, string form) => Aliases.Grants.TextData.Set(refKey, token, form);

    public void ChangeAliasData(string quest, int alias, string refKey, bool apply)
    {
        if (_session.Services is not { } engine) return;
        if (!apply) Aliases.Grants.Remove(quest, alias, refKey, engine);
        else if (PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadAliasLinks(RecordEnvironmentAdapter.Of(r.Environment), quest), out var links, ex => GD.PushWarning($"SceneWorld.ChangeAliasData record read failed: {ex.Message}"))
            && links.FirstOrDefault(entry => entry.Alias == alias) is { } data)
            Aliases.Grants.Apply(quest, data, refKey, engine);
    }

    private readonly HashSet<string> _unplacedQuests = new(StringComparer.OrdinalIgnoreCase);

    /* Ordering: found aliases may anchor created references, and created collections may anchor on those. */
    private void FillQuestAliases(string quest)
    {
        if (!PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadCollectionFills(RecordEnvironmentAdapter.Of(r.Environment), quest), out var fills, ex => GD.PushWarning($"SceneWorld.FillQuestAliases record read failed: {ex.Message}"))) fills = [];
        foreach (var fill in fills.Where(fill => fill.Create is null)) Fill(fill);
        CreateAliasReferences(quest);
        foreach (var fill in fills.Where(fill => fill.Create is not null))
            if (!Fill(fill)) _unplacedQuests.Add(quest);
        _session.AttachHeldReferences();
    }

    private bool Fill(CollectionFillDef fill)
    {
        try { return Aliases.Fill(fill, () => FindMembers(fill), anchor => PlaceMember(anchor, fill)); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"SceneWorld.Fill {fill.Quest} alias {fill.AliasId}: {ex.Message}");
            return false;
        }
    }

    private IReadOnlyList<string>? FindMembers(CollectionFillDef fill)
    {
        var forced = fill.RefType is not null && Aliases.TryForced(fill.Quest, fill.SourceAlias, out var value) ? value : null;
        if (!PlayRecordAccess.TryReadRecords(r =>
            {
                var env = RecordEnvironmentAdapter.Of(r.Environment);
                if (fill.RefType is null) return RadicleSceneSource.CollectionMembers(env, fill);
                var location = forced;
                if (string.IsNullOrEmpty(location)) RadicleSceneSource.TryReadLocationAlias(env, fill.Quest, fill.SourceAlias, out location);
                return location is null ? null : RadicleSceneSource.RefTypeMembers(env, fill, location);
            }, out var members, ex => GD.PushWarning($"SceneWorld.FindMembers record read failed: {ex.Message}"))) return null;
        if (members is null) GD.PushWarning($"SceneWorld.FindMembers {fill.Quest} alias {fill.AliasId}: {(fill.RefType is null ? "no condition names what to search" : $"location alias {fill.SourceAlias} has no location")}; left empty");
        return members;
    }

    private string? PlaceMember(string anchor, CollectionFillDef fill) =>
        _session.Services?.WorldMutation.PlaceAtReference(anchor, fill.Create!, 1, false, fill.Disabled);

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

    private void SyncAliasGrants(string quest)
    {
        if (!_session.QuestStages.IsRunningOrStopping(quest)) return;
        if (!PlayRecordAccess.TryReadRecords(r => RadicleSceneSource.ReadAliasLinks(RecordEnvironmentAdapter.Of(r.Environment), quest), out var links, ex => GD.PushWarning($"SceneWorld.SyncAliasGrants record read failed: {ex.Message}")) || links.Count == 0) return;
        try { Aliases.Grants.Sync(quest, links, alias => Aliases.Resolve(quest, alias), _session.Services); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"SceneWorld.SyncAliasGrants {quest}: {ex.Message}"); }
    }

    private void ReleaseAliasGrants(string quest)
    {
        if (_session.Services is not { } engine) return;
        _aliasesChanged = true;
        /* Invariant: a load replaces containers after this stop; taking items here would survive a failed load. */
        try { Aliases.Grants.Release(quest, engine, _session.StoppingQuestsForLoad); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"SceneWorld.ReleaseAliasGrants {quest}: {ex.Message}"); }
    }

    internal void ReplayAliasCreates()
    {
        foreach (var quest in _session.QuestStages.RunningOrStoppingQuests())
        {
            if (_session.QuestStages.StateOf(quest) == QuestState.Running) FillQuestAliases(quest);
            SyncAliasGrants(quest);
        }
        foreach (var spawned in PlacedRows.Actors.All) _session.HoldReference(spawned.Token);
        _session.AttachHeldReferences();
    }

    internal const int CellLoadPlacementBudget = 16;
    private readonly HashSet<string> _scheduledCellRetries = new(StringComparer.OrdinalIgnoreCase);

    internal void RetryAliasCreates()
    {
        try { Aliases.RetryCreates(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"SceneWorld.RetryAliasCreates: placement failed: {ex.Message}"); }
    }

    internal void RetryAliasCreatesForCell(string cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey)) return;
        foreach (var quest in Aliases.Grants.Waiting) SyncAliasGrants(quest);
        foreach (var quest in _unplacedQuests.ToArray())
            if (_unplacedQuests.Remove(quest) && _session.QuestStages.StateOf(quest) == QuestState.Running) FillQuestAliases(quest);
        try
        {
            var placed = Aliases.RetryCreatesForTarget(cellKey, CellLoadPlacementBudget);
            if (placed >= CellLoadPlacementBudget && Aliases.HasPendingCreatesForRetry(cellKey) && _scheduledCellRetries.Add(cellKey))
                ScheduleNextFrameCellRetry(cellKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PushWarning($"SceneWorld.RetryAliasCreatesForCell: placement failed: {ex.Message}"); }
    }

    private void ScheduleNextFrameCellRetry(string cellKey)
    {
        var callback = Callable.From(() => DrainScheduledCellRetry(cellKey));
        if (Engine.GetMainLoop() is SceneTree tree)
            tree.Connect(SceneTree.SignalName.ProcessFrame, callback, (uint)GodotObject.ConnectFlags.OneShot);
        else
            callback.CallDeferred();
    }

    private void DrainScheduledCellRetry(string cellKey)
    {
        _scheduledCellRetries.Remove(cellKey);
        RetryAliasCreatesForCell(cellKey);
    }

    private string? PlaceCreated(string anchor, AliasCreateDef create)
    {
        if (_session.QuestStages.StateOf(create.Quest) != QuestState.Running) return null;
        var placed = _session.Services?.WorldMutation.PlaceAtReference(anchor, create.Object, 1, false, create.Disabled);
        if (placed is { Length: > 0 })
        {
            _reportedPlaceFailures.Remove($"{create.Quest}|{create.AliasId}|nosvc");
            _reportedPlaceFailures.Remove($"{create.Quest}|{create.AliasId}|refused");
            return placed;
        }
        ReportPlaceFailure(create, anchor);
        return placed;
    }

    private void ReportPlaceFailure(AliasCreateDef create, string anchor)
    {
        var noService = _session.Services is null;
        var reason = noService ? "nosvc" : "refused";
        if (!_reportedPlaceFailures.Add($"{create.Quest}|{create.AliasId}|{reason}")) return;
        if (noService)
            GD.PushWarning($"SceneWorld.PlaceCreated {create.Quest} alias {create.AliasId}: no world services for {create.Object} at {anchor}; retried on the next cell load");
        else
            GD.Print($"[SceneWorld] PlaceCreated deferred {create.Quest} alias {create.AliasId}: target {anchor} not loaded yet for {create.Object}");
    }

    public QuestAliasResolver Aliases { get; }

    public PackageOverrideBook<ActivePackage> Overrides { get; } = new();

    public SpeechResult PlaySound(string context, string sound) => _ops.PlaySound(context, sound);

    public SpeechResult PlayRadioSound(string context, string sound, string? radioQuest)
    {
        SyncRadioQuestOnce(radioQuest);
        if (radioQuest is null || RadioBroadcaster.Shared.Route(radioQuest) == RadioRoute.NotRadio)
            return new SpeechResult(SpeechStatus.NoLine, 0, $"quest {radioQuest ?? "-"} has no radio station");
        return _ops.BroadcastSound(context, sound, radioQuest);
    }

    public bool IsUntunedRadioQuest(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest)) return false;
        SyncRadioQuestOnce(quest);
        return RadioBroadcaster.Shared.IsUntuned(quest)
            && !WorldRadioReceivers.HasActiveReceiverForQuest(quest, RadioLiveHost.IsWorldAudible);
    }

    public bool IsRadioQuestTuned(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest)) return false;
        SyncRadioQuestOnce(quest);
        return RadioBroadcaster.Shared.Route(quest) == RadioRoute.Broadcast
            || WorldRadioReceivers.HasActiveReceiverForQuest(quest, RadioLiveHost.IsWorldAudible);
    }

    internal static RadioRoute RouteAt(string radioQuest, Func<string, string, double?> distance, Func<string, (double X, double Y)?>? position = null) =>
        RouteAt(radioQuest, distance, position, RadioLiveHost.IsWorldAudible);

    internal static RadioRoute RouteAt(string radioQuest, Func<string, string, double?> distance, Func<string, (double X, double Y)?>? position, Func<string, bool>? isWorldAudible)
    {
        var route = RadioBroadcaster.Shared.Route(radioQuest);
        if (route == RadioRoute.OffAir && WorldRadioReceivers.HasActiveReceiverForQuest(radioQuest, isWorldAudible))
            return RadioRoute.Broadcast;
        if (route != RadioRoute.Broadcast
            || RadioBroadcaster.Shared.Tuned is not { } tuned
            || RadioBroadcaster.Shared.StationOf(tuned) is not { } station)
            return route;
        double? direct = distance(SceneRuntime.PlayerRefKey, station.Transmitter);
        var pipBoy = station.Repeaters is { Count: > 0 } && position?.Invoke(SceneRuntime.PlayerRefKey) is { } listener
            ? RadioBroadcaster.Shared.RouteAtPosition(radioQuest, listener.X, listener.Y, direct)
            : direct is { } units
                ? RadioBroadcaster.Shared.RouteAt(radioQuest, units)
                : route;
        if (pipBoy == RadioRoute.Broadcast) return RadioRoute.Broadcast;
        return WorldRadioReceivers.HasActiveReceiverForQuest(radioQuest, isWorldAudible) ? RadioRoute.Broadcast : pipBoy;
    }

    private void SyncRadioQuestOnce(string? quest)
    {
        if (string.IsNullOrWhiteSpace(quest) || !_syncedRadioQuests.Add(quest)) return;
        _ops.SyncRadioQuest(_session, quest);
    }

    public bool StartConditionsHold(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) =>
        _ops.StartConditionsHold(scene, conditions);

    public OpenCommonwealth.Services.Conditions.CtdaOutcome JudgeStartConditions(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) =>
        _ops.JudgeStartConditions(scene, conditions);

    public double? MaxDialogueDistance => _ops.MaxDialogueDistance;

    public double? GlobalValue(string global) => _ops.GlobalValue(global);

    public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<Radicle.Interop.DialogueCondition> conditions) =>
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

    public SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead) => Speak(context, topic, actor, inPlayersHead, sceneLine: false);

    public SpeechResult SpeakSceneLine(string context, string topic, string? actor) => Speak(context, topic, actor, inPlayersHead: false, sceneLine: true);

    internal SpeechResult SpeakChosenLine(string context, string topic, string? actor, Radicle.Interop.FormKey info) =>
        Speak(context, topic, actor, inPlayersHead: false, sceneLine: true, info);

    private SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead, bool sceneLine, Radicle.Interop.FormKey? chosen = null)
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
        bool isRadio = RadioBroadcaster.Shared.Route(radioQuest) != RadioRoute.NotRadio;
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
            Unheard = isRadio && RouteAt(radioQuest!, _ops.Distance, _ops.PositionOf) != RadioRoute.Broadcast,
            SceneLine = sceneLine,
            ChosenInfo = chosen,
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
        return _ops.SpeakCustomTopic(new SceneCustomTopicSpeechRequest
        {
            Context = context,
            Records = records,
            Keyword = keyword,
            KeywordKey = keywordKey,
            Actor = actor,
            Aliases = Aliases,
            InPlayersHead = inPlayersHead,
        });
    }

    public SpeechCompletion? AskPlayer(string scene, int phase, string? actor) => _choices.Ask(scene, phase, actor);

    public void Tick(double delta)
    {
        _ops.TickSpeech(delta);
        _choices.Tick(delta);
        if (_actorsLoaded || _aliasesChanged)
        {
            /* Ordering: one quest's alias can read another's, so any changed slot resyncs every quest with alias links. */
            var quests = _aliasesChanged ? Aliases.Grants.Synced : Aliases.Grants.Waiting;
            _actorsLoaded = _aliasesChanged = false;
            foreach (var quest in quests) SyncAliasGrants(quest);
        }
    }

    /* Ordering: ActorRegistry.Registered fires before the actor's combat state exists, so waiting aliases are filled on the next tick. */
    internal void ActorLoaded() => _actorsLoaded = true;

    private bool _actorsLoaded;
    private bool _aliasesChanged;

    public void PauseSpeech(string context, string actor, bool paused) => _ops.PauseSpeech(context, actor, paused);

    public void StopSpeech(string context, string actor) => _ops.StopSpeech(context, actor);

    public void ClearAll()
    {
        Aliases.ClearAll();
        Overrides.Clear();
        _choices.Clear();
        _ops.ClearSpeech();
        _syncedRadioQuests.Clear();
        _reportedPlaceFailures.Clear();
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

    public void PausePackage(string package, string? actor, object? invocation, bool paused)
    {
        if (invocation is PackageOverrideBook<ActivePackage>.Invocation token) Overrides.SetPaused(token, paused);
    }

    public bool? IsQuestEnabledForScene(string quest)
    {
        if (string.IsNullOrWhiteSpace(quest)) return true;
        var state = _session.QuestStages.StateOf(quest);
        if (state == QuestState.Stopping) return false;
        if (!_session.QuestStages.IsKnown(quest) && state == QuestState.NotStarted) return null;
        return state == QuestState.Running;
    }

    public bool? IsTimeFrozen => Engine.GetMainLoop() is SceneTree tree && tree.Paused;

    public bool? IsSceneActorInPlayerDialogue(string scene, IReadOnlyList<string> actors)
    {
        if (NpcDialogue.ActiveRefKey is not { Length: > 0 } active) return false;
        for (var i = 0; i < actors.Count; i++)
            if (FormKeyComparer.Instance.Equals(actors[i], active))
                return true;
        return false;
    }

    public bool? AreSceneActorsInCombat(string scene, IReadOnlyList<string> actors)
    {
        for (var i = 0; i < actors.Count; i++)
            if (_session.State.CombatState(actors[i]) == 1)
                return true;
        return false;
    }

    public bool? AreSceneActorsObservingCombat(string scene, IReadOnlyList<string> actors) =>
        PapyrusSceneAdapterBinding.AreActorsObservingCombat(actors, _session.State);

    public PackageMotion MotionOf(object? invocation) =>
        invocation is not PackageOverrideBook<ActivePackage>.Invocation { Value.Kind: PackageProcedureKind.Travel or PackageProcedureKind.Escort } token
            ? PackageMotion.Settled
            : Overrides.InvocationOf(token.Actor) == token ? _ops.MotionOf(token.Actor, token.Value) : PackageMotion.NotStarted;

    public bool SetStage(string quest, int stage) => _session.QuestStages.Apply(quest, QuestNative.SetStage, stage);

    public void StopQuest(string quest) => _session.StopQuestAfterFragments(quest);

    public bool? StageDone(string quest, int stage) => _session.QuestStages.StageDone(quest, stage);

    public double? Distance(string from, string to) => _ops.Distance(from, to);

    public bool? Is3DLoaded(string reference) => _session.Services?.WorldQuery.IsReferenceLoaded(reference);

    public static List<T> OrderCustomTopics<T>(IReadOnlyList<T> candidates, Func<T, Radicle.Interop.FormKey?> questOf, Func<string, QuestState> stateOf) =>
        SceneDialogueSelector.OrderCustomTopics(candidates, questOf, stateOf);
}
