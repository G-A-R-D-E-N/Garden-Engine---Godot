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

    public GameSession(IScriptHost host, EvidenceGate gate, IReadOnlyList<QuestStartupInput>? questStartup = null, LiveStateStore? state = null)
    {
        State = state ?? new LiveStateStore();
        QuestStartup = questStartup?.ToArray() ?? Array.Empty<QuestStartupInput>();
        _gate = gate;
        Host = host;
        _subsystems = SessionWiring.Create(host, gate, QuestStartup);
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
    public OpenCommonwealth.Core.IEngineServices? Services { get; set; }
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
    public bool TrySetPersistentPosition(string refKey, double x, double y, double z) => _subsystems.References.TrySetPersistentPosition(refKey, x, y, z);
    public (double X, double Y, double Z)? PersistentPositionOf(string? refKey) => _subsystems.References.PersistentPositionOf(refKey);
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
    public IReadOnlyList<string> StopQuestsAbsentFrom(IReadOnlySet<string> running, IReadOnlySet<string> recorded, List<string> stopped) =>
        _subsystems.QuestCoordinator.StopQuestsAbsentFrom(running, recorded, stopped);
    public void EnsureQuestStarted(string quest, bool restoreAttachments = false) =>
        _subsystems.QuestCoordinator.EnsureQuestStarted(quest, restoreAttachments);
    public QuestStartupResult StartNewGame() => _subsystems.QuestCoordinator.StartNewGame();
    public IEnumerable<QuestStartupResult?> StartNewGameSteps() => _subsystems.QuestCoordinator.StartNewGameSteps();
    public QuestStartupResult StartQuest(string quest) => _subsystems.QuestCoordinator.StartQuestCore(quest, false);
    public QuestStartupResult StartStoryQuest(string quest) => _subsystems.QuestCoordinator.StartQuestCore(quest, true);
    public void StartGameQuests(IReadOnlySet<string>? recorded = null) => _subsystems.QuestCoordinator.StartGameQuests(recorded);
    public void StartRecordedQuestInstances(QuestStateSnapshot stages) => _subsystems.QuestCoordinator.StartRecordedQuestInstances(stages);

    public void TickScenes(Action tick)
    {
        _subsystems.QuestCoordinator.StartPendingQuests();
        tick();
    }

    public int RunQueuedFragments(TimeSpan? budget = null)
    {
        _subsystems.QuestCoordinator.StartPendingQuests();
        return _subsystems.Fragments.RunQueuedFragments(budget, _subsystems.Decode.StartupFor);
    }

    public (bool Completed, string Detail) RunSceneFragment(string scene, string quest, SceneFragmentsDef fragments, string script, string function) =>
        _subsystems.Fragments.RunSceneFragment(scene, quest, fragments, script, function);

    public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? speaker, string? quest = null) =>
        _subsystems.Fragments.RunInfoFragment(info, parse, row, speaker, quest);

    public string? OwningQuestOfInfo(string info) => _subsystems.Fragments.OwningQuestOfInfo(info);

    public (bool Completed, string Detail) RunTerminalFragment(string reference, string terminal, InfoVmadParse parse, string script, string function) =>
        _subsystems.Fragments.RunTerminalFragment(reference, terminal, parse, script, function);

    public (bool Completed, string Detail) RunPackageFragment(string package, string actor, InfoVmadParse parse, string script, string function) =>
        _subsystems.Fragments.RunPackageFragment(package, actor, parse, script, function);

    public ReferenceAttachResult AttachReference(string cell, PapyrusOwnerId owner, string metadata, bool sourceUnsupported = false) =>
        _subsystems.References.AttachReference(cell, owner, metadata, sourceUnsupported);

    public void DetachCell(string cell) => _subsystems.References.DetachCell(cell);
    public void ReattachCell(string cell, IReadOnlySet<PapyrusOwnerId>? admitted = null) => _subsystems.References.ReattachCell(cell, admitted);

    public EventBatch SendToReferenceAndAliases(string eventName, PapyrusOwnerId reference, PapyrusValue[] arguments) =>
        _subsystems.References.SendToReferenceAndAliases(eventName, reference, arguments);

    public IReadOnlySet<string> AliasReferencesHandling(string eventName) =>
        _subsystems.References.AliasReferencesHandling(eventName);

    public EventBatch Trigger(PapyrusOwnerId area, PapyrusOwnerId actor, bool entering, string? scriptType = null) =>
        _subsystems.References.SendTrigger(area, actor, entering, scriptType);

    public EventBatch Activate(PapyrusOwnerId reference, PapyrusOwnerId activator, string? scriptType = null) =>
        _subsystems.References.SendActivate(reference, activator, scriptType);

    public EventBatch OpenStateChanged(PapyrusOwnerId reference, bool open, PapyrusOwnerId? actor, string? scriptType = null) =>
        _subsystems.References.SendOpenState(reference, open, actor, scriptType);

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

    public EventBatch TranslationComplete(PapyrusOwnerId reference) =>
        _subsystems.References.SendTranslationComplete(reference);

    public EventBatch HolotapePlay(PapyrusOwnerId receiver, PapyrusOwnerId? terminal) =>
        _subsystems.References.SendHolotapePlay(receiver, terminal);

    public EventBatch HolotapeChatter(PapyrusOwnerId receiver, string chatter, double numericData) =>
        _subsystems.References.SendHolotapeChatter(receiver, chatter, numericData);
}
