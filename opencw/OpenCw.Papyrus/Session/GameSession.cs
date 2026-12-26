namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Papyrus.World;

public sealed class GameSession : IDisposable, OpenCommonwealth.Services.Papyrus.Natives.IEngineServicesSource, OpenCommonwealth.Services.Papyrus.Natives.ITopicInfoQuestSource
{
    private readonly EvidenceGate _gate;
    private readonly SessionSubsystems _subsystems;
    private readonly Func<string, QuestStartupInput?> _startupFor;

    public GameSession(IScriptHost host, EvidenceGate gate, IReadOnlyList<QuestStartupInput>? questStartup = null, LiveStateStore? state = null)
    {
        State = state ?? new LiveStateStore();
        QuestStartup = questStartup?.ToArray() ?? Array.Empty<QuestStartupInput>();
        _gate = gate;
        Host = host;
        _subsystems = SessionWiring.Create(host, gate, QuestStartup);
        _startupFor = _subsystems.Decode.StartupFor;
    }

    public NativeReport BindQuestNatives(IEnumerable<string> quests) => QuestStages.Bind(Host, quests);

    public IScriptHost Host { get; }
    public FormListRuntime? FormLists { get; set; }
    public LeveledListRuntime? LeveledLists { get; set; }
    public FastTravelState? FastTravel { get; set; }
    public OpenCommonwealth.Services.Audio.RadioBroadcaster? Radio { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack? ObjectMods { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.IChargenNativeHost? ChargenHost { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.IDialogueNativeHost? DialogueHost { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.IQuestRecordSource? QuestRecords { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.IAliasReferenceHost? AliasReferenceHost { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.IAliasLocationSource? AliasLocations { get; set; }
    public OpenCommonwealth.Services.Papyrus.Natives.StoryEventWaitNatives? StoryEventWaiter { get; set; }
    public ISceneWorld? SceneWorld { get; set; }
    public Action<string>? SceneLog { get; set; }
    private OpenCommonwealth.Core.IEngineServices? _services;
    public event Action? ServicesChanged;
    public OpenCommonwealth.Core.IEngineServices? Services
    {
        get => _services;
        set { _services = value; ServicesChanged?.Invoke(); }
    }
    public bool StoppingQuestsForLoad { get; private set; }
    public WorldNativeHost? WorldHost { get; set; }
    public LiveStateStore State { get; }
    public EvidenceGate Gate => _gate;
    public NativeSet NativeSinks => _subsystems.NativeSinks;
    public CellScriptSession Cells => _subsystems.Cells;
    public AttachRetryQueue AttachRetries { get; } = new();
    public PapyrusEventBridge Events => _subsystems.Events;
    public QuestRuntime Quests => _subsystems.Quests;
    public QuestStateMachine QuestStages => _subsystems.QuestStages;
    public ReferenceLifecycle Lifecycle => _subsystems.Lifecycle;
    public IReadOnlyList<QuestStartupInput> QuestStartup { get; }
    public OpenCommonwealth.Services.Papyrus.Save.F4seCoSaveSnapshot? F4seCoSave { get; set; }
    public OpenCommonwealth.Services.Papyrus.Save.F4seCoSaveSnapshot? InspectedF4seCoSave { get; set; }
    public IReadOnlyDictionary<string, byte[]> PexScripts { get; init; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

    public Func<string, QuestStartupInput?>? DecodeQuest
    {
        get => _subsystems.Decode.DecodeQuest;
        set => _subsystems.Decode.DecodeQuest = value;
    }

    public Func<IReadOnlySet<string>, IReadOnlyList<QuestStartupInput>>? DecodeQuests
    {
        get => _subsystems.Decode.DecodeQuests;
        set => _subsystems.Decode.DecodeQuests = value;
    }

    public EventRegistrations? RemoteEventRegistrations
    {
        get => _subsystems.References.RemoteEventRegistrations;
        set => _subsystems.References.RemoteEventRegistrations = value;
    }

    public Func<string, int, string?>? ResolveQuestAlias
    {
        get => _subsystems.References.ResolveQuestAlias;
        set => _subsystems.References.ResolveQuestAlias = value;
    }

    public Func<string, int, string?>? ProbeQuestAlias
    {
        get => _subsystems.References.ProbeQuestAlias;
        set => _subsystems.References.ProbeQuestAlias = value;
    }

    public Func<string, StoryEventData, IReadOnlyDictionary<int, string>>? EventAliasFills
    {
        get => _subsystems.References.EventAliasFills;
        set => _subsystems.References.EventAliasFills = value;
    }

    public Action<string, int, string>? ForceQuestAlias
    {
        get => _subsystems.References.ForceQuestAlias;
        set => _subsystems.References.ForceQuestAlias = value;
    }

    public Func<string, Action>? HoldQuestPlacements
    {
        get => _subsystems.References.HoldQuestPlacements;
        set => _subsystems.References.HoldQuestPlacements = value;
    }

    public Action<string>? ClearQuestAliases
    {
        get => _subsystems.References.ClearQuestAliases;
        set => _subsystems.References.ClearQuestAliases = value;
    }

    public Func<string, bool>? QuestHoldsAliases
    {
        get => _subsystems.References.QuestHoldsAliases;
        set => _subsystems.References.QuestHoldsAliases = value;
    }

    public Action<ScriptInstance>? ForgetScriptRegistrations
    {
        get => _subsystems.References.ForgetScriptRegistrations;
        set => _subsystems.References.ForgetScriptRegistrations = value;
    }

    public Func<string, IReadOnlyList<RequiredAlias>?>? RequiredQuestAliases
    {
        get => _subsystems.References.RequiredQuestAliases;
        set => _subsystems.References.RequiredQuestAliases = value;
    }

    public Action<string>? QuestStartFailed
    {
        get => _subsystems.Decode.QuestStartFailed;
        set => _subsystems.Decode.QuestStartFailed = value;
    }

    public Action<FragmentFailure>? FragmentFailed
    {
        get => _subsystems.Fragments.FragmentFailed;
        set => _subsystems.Fragments.FragmentFailed = value;
    }

    public IReadOnlyCollection<string> PersistentReferences => _subsystems.References.PersistentReferences;
    public IReadOnlyList<QuestStartupInput> DecodedQuestStartup => _subsystems.Decode.DecodedQuestStartup;
    public IReadOnlyList<string> QuestStartFailures => _subsystems.Decode.QuestStartFailures;
    public IReadOnlyList<FragmentFailure> FragmentFailures => _subsystems.Fragments.FragmentFailures;
    public IReadOnlyList<RanFragment> FragmentRuns => _subsystems.Fragments.FragmentRuns;
    public IReadOnlyList<AttachIssue> AttachIssues => _subsystems.References.AttachIssues;
    public QuestStartupResult? StartupResult => _subsystems.QuestCoordinator.StartupResult;
    public StartupStageIdentification? StartupStages => _subsystems.QuestCoordinator.StartupStages;
    public int SeededStages => _subsystems.QuestCoordinator.SeededStages;
    public bool StartingNewGame => _subsystems.QuestCoordinator.StartingNewGame;
    public event Action? StartupCompleted
    {
        add => _subsystems.QuestCoordinator.StartupCompleted += value;
        remove => _subsystems.QuestCoordinator.StartupCompleted -= value;
    }
    public int FragmentsRun => _subsystems.Fragments.FragmentsRun;
    public int FragmentsRefused => _subsystems.Fragments.FragmentsRefused;
    public string? FragmentCallbackError => _subsystems.Fragments.FragmentCallbackError;
    public int RefusedReferences => _subsystems.References.RefusedReferences;
    public int PartialReferences => _subsystems.References.PartialReferences;
    public int RefusedScripts => _subsystems.References.RefusedScripts;
    public int UnboundProperties => _subsystems.References.UnboundProperties;
    public int FailedInitializations => _subsystems.References.FailedInitializations;

    public void Dispose() => (Host as IDisposable)?.Dispose();

    public bool IsPersistent(string? refKey) => _subsystems.References.IsPersistent(refKey);
    public bool PromoteToPersistent(string refKey) => _subsystems.References.PromoteToPersistent(refKey);
    public void PromoteHeldValue(PapyrusValue value) => _subsystems.References.PromoteHeldValue(value);
    public bool TrySetPersistentPosition(string refKey, double x, double y, double z, string? cellKey = null) =>
        _subsystems.References.TrySetPersistentPosition(refKey, x, y, z, cellKey);
    public (double X, double Y, double Z)? PersistentPositionOf(string? refKey) => _subsystems.References.PersistentPositionOf(refKey);
    public string? PersistentCellOf(string? refKey) => _subsystems.References.PersistentCellOf(refKey);
    public string? UnloadedCellOf(string? refKey, Func<string, string?> authoredCellOf) =>
        _subsystems.References.UnloadedCellOf(refKey, authoredCellOf);
    public IReadOnlyList<string> CapturePersistentReferences() => _subsystems.References.CapturePersistentReferences();
    public IReadOnlyList<PersistentRefPosition> CapturePersistentPositions() => _subsystems.References.CapturePersistentPositions();
    public void RestorePersistentReferences(IEnumerable<string> refs, IEnumerable<PersistentRefPosition>? positions = null) =>
        _subsystems.References.RestorePersistentReferences(refs, positions);

    public (IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) CaptureStartupRestoreState() =>
        _subsystems.Decode.CaptureStartupRestoreState();

    public void RestoreStartupRestoreState((IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) snapshot) =>
        _subsystems.Decode.RestoreStartupRestoreState(snapshot);

    public void DropDecodedStartupOutside(IReadOnlySet<string> keep) => _subsystems.Decode.DropDecodedStartupOutside(keep);
    public void RestoreDecodedStartup(IEnumerable<QuestStartupInput> inputs) => _subsystems.Decode.RestoreDecodedStartup(inputs);
    public void StartRunningQuests(IEnumerable<string> quests, bool restoreAttachments = false) =>
        _subsystems.QuestCoordinator.StartRunningQuests(quests, restoreAttachments);
    public IReadOnlyList<string> UndoQuestStarts(IReadOnlyCollection<string> before) => _subsystems.QuestCoordinator.UndoQuestStarts(before);
    public bool RollingBackQuestStarts => _subsystems.QuestCoordinator.RollingBackQuestStarts;
    public IReadOnlyList<string> StopQuestsAbsentFrom(IReadOnlySet<string> running, IReadOnlySet<string> recorded, List<string> stopped)
    {
        StoppingQuestsForLoad = true;
        try { return _subsystems.QuestCoordinator.StopQuestsAbsentFrom(running, recorded, stopped); }
        finally { StoppingQuestsForLoad = false; }
    }
    public void EnsureQuestStarted(string quest, bool restoreAttachments = false) =>
        _subsystems.QuestCoordinator.EnsureQuestStarted(quest, restoreAttachments);
    public QuestStartupResult StartNewGame() => _subsystems.QuestCoordinator.StartNewGame();
    public IEnumerable<QuestStartupResult?> StartNewGameSteps() => _subsystems.QuestCoordinator.StartNewGameSteps();
    public string? OpeningQuest
    {
        get => _subsystems.QuestCoordinator.OpeningQuest;
        set => _subsystems.QuestCoordinator.OpeningQuest = value;
    }
    public bool OnDemandStartup
    {
        get => _subsystems.QuestCoordinator.OnDemandStartup;
        set => _subsystems.QuestCoordinator.OnDemandStartup = value;
    }
    public IReadOnlyCollection<string>? VanillaPlugins
    {
        get => _subsystems.QuestCoordinator.VanillaPlugins;
        set => _subsystems.QuestCoordinator.VanillaPlugins = value;
    }
    public int DormantStartupCount => _subsystems.QuestCoordinator.DormantStartupCount;
    public bool IsDormantQuest(string quest) => _subsystems.QuestCoordinator.IsDormant(quest);
    public bool WakeDormantQuest(string quest) => _subsystems.QuestCoordinator.WakeDormantQuest(quest);
    internal void DropHeldStageEvents() => _subsystems.QuestCoordinator.DropHeldStageEvents();

    internal (QuestStartupInput[] Quests, (string Quest, bool Stage, Action Send)[] Held) CaptureDormantStartup() => _subsystems.QuestCoordinator.CaptureDormantStartup();
    internal IReadOnlyList<string> CaptureModWakes() => _subsystems.QuestCoordinator.CaptureModWakes();
    internal void RestoreDormantStartup((QuestStartupInput[] Quests, (string Quest, bool Stage, Action Send)[] Held) snapshot, IReadOnlyList<string> modWakes) => _subsystems.QuestCoordinator.RestoreDormantStartup(snapshot, modWakes);
    public QuestStartupResult StartQuest(string quest) => _subsystems.QuestCoordinator.StartQuestCore(quest, false);
    public QuestStartupResult StartStoryQuest(string quest, StoryEventData? data = null) => _subsystems.QuestCoordinator.StartQuestCore(quest, true, data);
    public Func<double>? StoryClockHours
    {
        get => _subsystems.QuestCoordinator.StoryClockHours;
        set => _subsystems.QuestCoordinator.StoryClockHours = value;
    }
    public StoryRadiantTracker StoryTracker => _subsystems.QuestCoordinator.StoryTracker;
    public bool IsStoryQuestRunning(string quest) => _subsystems.QuestCoordinator.IsStoryQuestRunning(quest);
    public bool CountsTowardStoryLimit(string quest) => _subsystems.QuestCoordinator.CountsTowardStoryLimit(quest);
    public bool CanStartStoryQuest(string quest, StoryEventData? data = null) => _subsystems.QuestCoordinator.CanStartStoryQuest(quest, data);
    public void StartGameQuests(IReadOnlySet<string>? recorded = null) => _subsystems.QuestCoordinator.StartGameQuests(recorded);
    public void StartRecordedQuestInstances(QuestStateSnapshot stages) => _subsystems.QuestCoordinator.StartRecordedQuestInstances(stages);

    public void TickScenes(Action tick)
    {
        _subsystems.QuestCoordinator.StartPendingQuests();
        tick();
    }

    private static readonly TimeSpan ParkedQuestSlice = TimeSpan.FromMilliseconds(2);

    public bool InScriptCall => Host is RadicleScriptHost { InNativeCallback: true };

    private SceneRuntime? _hostedScenes;

    public void HostScenes(SceneRuntime scenes)
    {
        if (_hostedScenes is not null) QuestStages.QuestBegan -= _hostedScenes.QuestBegan;
        QuestStages.QuestBegan += scenes.QuestBegan;
        _hostedScenes = scenes;
    }

    public bool SettleBeforeSave()
    {
        _subsystems.QuestCoordinator.DeliverHeldEvents();
        return _hostedScenes?.SettleHeldEndings() ?? true;
    }

    public int RunQueuedFragments(TimeSpan? budget = null)
    {
        bool timed = budget is { } limit && limit > TimeSpan.Zero;
        long startTimestamp = timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (budget is { } frame && !_subsystems.QuestCoordinator.WakeNextModQuest())
            _subsystems.QuestCoordinator.StartParkedQuests(PapyrusFrameBudget.CapAllowance(frame, ParkedQuestSlice));
        _subsystems.QuestCoordinator.StartPendingQuests();
        if (timed && budget is { } remaining)
            budget = PapyrusFrameBudget.Remaining(System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp), remaining);
        _subsystems.QuestCoordinator.DeliverHeldEvents();
        return _subsystems.Fragments.RunQueuedFragments(budget, _startupFor);
    }

    public bool StopQuestAfterFragments(string quest)
    {
        var run = QuestStages.EndedRuns(quest);
        if (QuestStages.StateOf(quest) is QuestState.Running or QuestState.Completed
            && !_subsystems.Fragments.RunQuestFragments(quest, _startupFor))
            return false;
        return QuestStages.EndedRuns(quest) == run && QuestStages.Apply(quest, QuestNative.Stop);
    }

    public (bool Completed, string Detail) RunSceneFragment(string scene, string quest, SceneFragmentsDef fragments, string script, string function) =>
        _subsystems.Fragments.RunSceneFragment(scene, quest, fragments, script, function);

    public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? speaker, string? quest = null) =>
        _subsystems.Fragments.RunInfoFragment(info, parse, row, speaker, quest);

    public string? OwningQuestOfInfo(string info) => _subsystems.Fragments.OwningQuestOfInfo(info);

    public (bool Completed, string Detail) RunTerminalFragment(string reference, string terminal, InfoVmadParse parse, string script, string function) =>
        _subsystems.Fragments.RunTerminalFragment(reference, terminal, parse, script, function);

    public (bool Completed, string Detail) RunTerminalMenuItem(string terminal, IReadOnlyList<ScriptAttachment> scripts, int item, string reference)
    {
        var arguments = new[] { PapyrusValue.FromInt(item), PapyrusValue.FromObject(new EngineObjectReference(reference)) };
        var refused = _subsystems.References.SendToRemoteListeners("OnMenuItemRun", PapyrusOwnerId.ForForm(terminal), arguments)
            .Where(outcome => outcome.Result == EventDelivery.Refused).Select(outcome => outcome.Reason).ToList();
        var (completed, detail) = _subsystems.Fragments.RunTerminalMenuItem(terminal, scripts, arguments);
        return refused.Count == 0 ? (completed, detail) : (false, $"{detail}; remote handlers refused: {string.Join(", ", refused)}");
    }

    public (bool Completed, string Detail) RunPackageFragment(string package, string actor, InfoVmadParse parse, string script, string function) =>
        _subsystems.Fragments.RunPackageFragment(package, actor, parse, script, function);

    public Func<string, ReferenceScriptSource?>? ReadHeldScripts
    {
        set => _subsystems.References.ReadHeldScripts = value;
    }

    public void HoldReference(string refKey) => _subsystems.References.Hold(refKey);
    public void AttachHeldReferences() => _subsystems.References.AttachHeld();
    public void AnnounceRemote(string eventName, PapyrusOwnerId sender) => _subsystems.References.Announce(eventName, sender);
    public long? HoldPlacedReference(string refKey) => _subsystems.References.HoldPlaced(refKey);

    public ReferenceAttachResult AttachReference(string cell, PapyrusOwnerId owner, string metadata, bool sourceUnsupported = false) =>
        _subsystems.References.AttachReference(cell, owner, metadata, sourceUnsupported);

    public void DetachCell(string cell) => _subsystems.References.DetachCell(cell);
    public void ParkReference(PapyrusOwnerId owner) => _subsystems.References.Park(owner);
    public void RetireReference(PapyrusOwnerId owner) => _subsystems.References.Retire(owner);
    public void CloseReference(PapyrusOwnerId owner, string keptEvent) => _subsystems.References.Close(owner, keptEvent);
    public void DiscardClosedReferences() => _subsystems.References.DiscardClosed();
    public void ReattachCell(string cell, IReadOnlySet<PapyrusOwnerId>? admitted = null) => _subsystems.References.ReattachCell(cell, admitted);

    public EventBatch SendToReferenceAndAliases(string eventName, PapyrusOwnerId reference, PapyrusValue[] arguments) =>
        _subsystems.References.SendToReferenceAndAliases(eventName, reference, arguments);

    public bool HasReferenceOwner(PapyrusOwnerId owner) =>
        _subsystems.References.HasReferenceOwner(owner);

    public IReadOnlySet<string> AliasReferencesHandling(string eventName) =>
        _subsystems.References.AliasReferencesHandling(eventName);

    public EventBatch Trigger(PapyrusOwnerId area, PapyrusOwnerId actor, bool entering, string? scriptType = null) =>
        _subsystems.References.SendTrigger(area, actor, entering, scriptType);

    public EventBatch Activate(PapyrusOwnerId reference, PapyrusOwnerId activator, string? scriptType = null) =>
        _subsystems.References.SendActivate(reference, activator, scriptType);

    public EventBatch OpenStateChanged(PapyrusOwnerId reference, bool open, PapyrusOwnerId? actor, string? scriptType = null) =>
        _subsystems.References.SendOpenState(reference, open, actor, scriptType);

    public EventBatch GrabStateChanged(PapyrusOwnerId reference, bool grabbed) =>
        _subsystems.References.SendGrabState(reference, grabbed);

    public EventBatch ContainerChanged(PapyrusOwnerId reference, PapyrusOwnerId? newContainer, PapyrusOwnerId? oldContainer, string? newContainerType = null) =>
        _subsystems.References.SendContainerChanged(reference, newContainer, oldContainer, newContainerType);

    public EventBatch LocationChanged(PapyrusOwnerId actor, string oldLocation, string newLocation) =>
        _subsystems.References.SendLocationChange(actor, oldLocation, newLocation);

    public void PackageChanged(PapyrusOwnerId actor, string? ended, string? started) =>
        _subsystems.References.SendPackageChanged(actor, ended, started);

    public EventBatch Sit(PapyrusOwnerId actor, PapyrusOwnerId furniture) =>
        _subsystems.References.SendSit(actor, furniture);

    public EventBatch LeftFurniture(PapyrusOwnerId actor, PapyrusOwnerId furniture, string? actorType = null) =>
        _subsystems.References.SendLeftFurniture(actor, furniture, actorType);

    public EventBatch ExitFurniture(PapyrusOwnerId actor, PapyrusOwnerId furniture, string? actorType = null) =>
        _subsystems.References.SendExitFurniture(actor, furniture, actorType);

    public EventBatch TranslationComplete(PapyrusOwnerId reference) =>
        _subsystems.References.SendTranslationComplete(reference);

    public EventBatch TranslationAlmostComplete(PapyrusOwnerId reference) =>
        _subsystems.References.SendTranslationAlmostComplete(reference);

    public EventBatch TranslationFailed(PapyrusOwnerId reference) =>
        _subsystems.References.SendTranslationFailed(reference);

    public EventBatch HolotapePlay(PapyrusOwnerId receiver, PapyrusOwnerId? terminal) =>
        _subsystems.References.SendHolotapePlay(receiver, terminal);

    public EventBatch HolotapeChatter(PapyrusOwnerId receiver, string chatter, double numericData) =>
        _subsystems.References.SendHolotapeChatter(receiver, chatter, numericData);
}
