namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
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
    private readonly SessionReferenceRegistry _references;
    private readonly SessionFragmentRunner _fragments;
    private readonly SessionQuestDecodeStore _decode;
    private readonly SessionQuestCoordinator _questCoordinator;

    public GameSession(IScriptHost host, EvidenceGate gate, IReadOnlyList<QuestStartupInput>? questStartup = null, LiveStateStore? state = null)
    {
        State = state ?? new LiveStateStore();
        QuestStartup = questStartup?.ToArray() ?? Array.Empty<QuestStartupInput>();
        new QuestStartupDatabase(QuestStartupDatabase.CurrentFormatVersion, QuestStartup).Validate();
        _gate = gate;
        NativeSinks = new NativeSet(gate);
        Host = host;
        Cells = new CellScriptSession(Host);
        Events = new PapyrusEventBridge(Host, gate);
        Quests = new QuestRuntime(gate);
        QuestStages = new QuestStateMachine(gate);
        foreach (var input in QuestStartup)
            if (input.Metadata is { Fragments.Count: > 0 }) QuestStages.BindFragments(input.Quest, input.Metadata.Fragments);
        _references = new SessionReferenceRegistry(Host, Cells, Events, Quests, QuestStages);
        _fragments = new SessionFragmentRunner(Host, Quests, QuestStages);
        _decode = new SessionQuestDecodeStore(Quests, QuestStages, QuestStartup, _fragments);
        _questCoordinator = new SessionQuestCoordinator(Host, gate, Events, Quests, QuestStages, _decode, _references, _fragments);
        QuestStages.QuestStarted += _decode.OnQuestStarted;
        QuestStages.QuestReset += _decode.OnQuestReset;
        Lifecycle = new ReferenceLifecycle(Events, gate);
    }

    public NativeReport BindQuestNatives(IEnumerable<string> quests) => QuestStages.Bind(Host, quests);

    public IScriptHost Host { get; }
    public FormListRuntime? FormLists { get; set; }
    public FastTravelState? FastTravel { get; set; }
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
    public NativeSet NativeSinks { get; }
    public CellScriptSession Cells { get; }
    public AttachRetryQueue AttachRetries { get; } = new();
    public PapyrusEventBridge Events { get; }
    public QuestRuntime Quests { get; }
    public QuestStateMachine QuestStages { get; }
    public ReferenceLifecycle Lifecycle { get; }
    public IReadOnlyList<QuestStartupInput> QuestStartup { get; }
    public IReadOnlyDictionary<string, byte[]> PexScripts { get; init; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

    public Func<string, QuestStartupInput?>? DecodeQuest
    {
        get => _decode.DecodeQuest;
        set => _decode.DecodeQuest = value;
    }

    public Func<IReadOnlySet<string>, IReadOnlyList<QuestStartupInput>>? DecodeQuests
    {
        get => _decode.DecodeQuests;
        set => _decode.DecodeQuests = value;
    }

    public Func<string, int, string?>? ResolveQuestAlias
    {
        get => _references.ResolveQuestAlias;
        set => _references.ResolveQuestAlias = value;
    }

    public Action<string>? QuestStartFailed
    {
        get => _decode.QuestStartFailed;
        set => _decode.QuestStartFailed = value;
    }

    public Action<FragmentFailure>? FragmentFailed
    {
        get => _fragments.FragmentFailed;
        set => _fragments.FragmentFailed = value;
    }

    public IReadOnlyCollection<string> PersistentReferences => _references.PersistentReferences;
    public IReadOnlyList<QuestStartupInput> DecodedQuestStartup => _decode.DecodedQuestStartup;
    public IReadOnlyList<string> QuestStartFailures => _decode.QuestStartFailures;
    public IReadOnlyList<FragmentFailure> FragmentFailures => _fragments.FragmentFailures;
    public IReadOnlyList<RanFragment> FragmentRuns => _fragments.FragmentRuns;
    public IReadOnlyList<AttachIssue> AttachIssues => _references.AttachIssues;
    public QuestStartupResult? StartupResult => _questCoordinator.StartupResult;
    public StartupStageIdentification? StartupStages => _questCoordinator.StartupStages;
    public int SeededStages => _questCoordinator.SeededStages;
    public bool StartingNewGame => _questCoordinator.StartingNewGame;
    public int FragmentsRun => _fragments.FragmentsRun;
    public int FragmentsRefused => _fragments.FragmentsRefused;
    public string? FragmentCallbackError => _fragments.FragmentCallbackError;
    public int RefusedReferences => _references.RefusedReferences;
    public int PartialReferences => _references.PartialReferences;
    public int RefusedScripts => _references.RefusedScripts;
    public int UnboundProperties => _references.UnboundProperties;
    public int FailedInitializations => _references.FailedInitializations;

    public void Dispose() => (Host as IDisposable)?.Dispose();

    public bool IsPersistent(string? refKey) => _references.IsPersistent(refKey);
    public bool PromoteToPersistent(string refKey) => _references.PromoteToPersistent(refKey);
    public void PromoteHeldValue(PapyrusValue value) => _references.PromoteHeldValue(value);
    public bool TrySetPersistentPosition(string refKey, double x, double y, double z) => _references.TrySetPersistentPosition(refKey, x, y, z);
    public (double X, double Y, double Z)? PersistentPositionOf(string? refKey) => _references.PersistentPositionOf(refKey);
    public IReadOnlyList<string> CapturePersistentReferences() => _references.CapturePersistentReferences();
    public IReadOnlyList<PersistentRefPosition> CapturePersistentPositions() => _references.CapturePersistentPositions();
    public void RestorePersistentReferences(IEnumerable<string> refs, IEnumerable<PersistentRefPosition>? positions = null) =>
        _references.RestorePersistentReferences(refs, positions);

    public (IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) CaptureStartupRestoreState() =>
        _decode.CaptureStartupRestoreState();

    public void RestoreStartupRestoreState((IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) snapshot) =>
        _decode.RestoreStartupRestoreState(snapshot);

    public void DropDecodedStartupOutside(IReadOnlySet<string> keep) => _decode.DropDecodedStartupOutside(keep);
    public void RestoreDecodedStartup(IEnumerable<QuestStartupInput> inputs) => _decode.RestoreDecodedStartup(inputs);
    public void StartRunningQuests(IEnumerable<string> quests, bool restoreAttachments = false) =>
        _questCoordinator.StartRunningQuests(quests, restoreAttachments);
    public IReadOnlyList<string> UndoQuestStarts(IReadOnlyCollection<string> before) => _questCoordinator.UndoQuestStarts(before);
    public IReadOnlyList<string> StopQuestsAbsentFrom(IReadOnlySet<string> running, IReadOnlySet<string> recorded, List<string> stopped) =>
        _questCoordinator.StopQuestsAbsentFrom(running, recorded, stopped);
    public void EnsureQuestStarted(string quest, bool restoreAttachments = false) =>
        _questCoordinator.EnsureQuestStarted(quest, restoreAttachments);
    public QuestStartupResult StartNewGame() => _questCoordinator.StartNewGame();
    public QuestStartupResult StartQuest(string quest) => _questCoordinator.StartQuestCore(quest, false);
    public QuestStartupResult StartStoryQuest(string quest) => _questCoordinator.StartQuestCore(quest, true);
    public void StartGameQuests(IReadOnlySet<string>? recorded = null) => _questCoordinator.StartGameQuests(recorded);
    public void StartRecordedQuestInstances(QuestStateSnapshot stages) => _questCoordinator.StartRecordedQuestInstances(stages);

    public int RunQueuedFragments(TimeSpan? budget = null)
    {
        _questCoordinator.StartPendingQuests();
        return _fragments.RunQueuedFragments(budget, _decode.StartupFor);
    }

    public (bool Completed, string Detail) RunSceneFragment(string scene, string quest, SceneFragmentsDef fragments, string script, string function) =>
        _fragments.RunSceneFragment(scene, quest, fragments, script, function);

    public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? speaker, string? quest = null) =>
        _fragments.RunInfoFragment(info, parse, row, speaker, quest);

    public string? OwningQuestOfInfo(string info) => _fragments.OwningQuestOfInfo(info);

    public (bool Completed, string Detail) RunTerminalFragment(string reference, string terminal, InfoVmadParse parse, string script, string function) =>
        _fragments.RunTerminalFragment(reference, terminal, parse, script, function);

    public ReferenceAttachResult AttachReference(string cell, PapyrusOwnerId owner, string metadata, bool sourceUnsupported = false) =>
        _references.AttachReference(cell, owner, metadata, sourceUnsupported);

    public void DetachCell(string cell) => _references.DetachCell(cell);
    public void ReattachCell(string cell, IReadOnlySet<PapyrusOwnerId>? admitted = null) => _references.ReattachCell(cell, admitted);

    public EventBatch Trigger(PapyrusOwnerId area, PapyrusOwnerId actor, bool entering, string? scriptType = null) =>
        _references.SendToReferenceAndAliases(entering ? "OnTriggerEnter" : "OnTriggerLeave", area,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(actor) { ScriptType = scriptType }) });

    public EventBatch Activate(PapyrusOwnerId reference, PapyrusOwnerId activator, string? scriptType = null) =>
        _references.SendToReferenceAndAliases("OnActivate", reference,
            new[] { PapyrusValue.FromObject(new EngineObjectReference(activator) { ScriptType = scriptType }) });

    public EventBatch TranslationComplete(PapyrusOwnerId reference) =>
        _references.SendToReferenceAndAliases("OnTranslationComplete", reference, Array.Empty<PapyrusValue>());

    public EventBatch HolotapePlay(PapyrusOwnerId receiver, PapyrusOwnerId? terminal) =>
        _references.SendToReferenceAndAliases("OnHolotapePlay", receiver,
            new[] { terminal is { } owner ? PapyrusValue.FromObject(new EngineObjectReference(owner)) : PapyrusValue.None });

    public EventBatch HolotapeChatter(PapyrusOwnerId receiver, string chatter, double numericData)
    {
        ArgumentNullException.ThrowIfNull(chatter);
        return _references.SendToReferenceAndAliases("OnHolotapeChatter", receiver,
            new[] { PapyrusValue.FromString(chatter), PapyrusValue.FromFloat(numericData) });
    }
}
