using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Papyrus.Vm;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI.Bridge;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

public partial class PapyrusRuntime : Node, ISessionRetirementTarget
{
    private const string RuntimeKey = "papyrus_runtime";
    private readonly SessionLease _lease = new();
    private readonly StartupOutcome _initialization = new();
    private readonly PapyrusNativeBinder _binder;
    private readonly ReferencePoseSink _referencePoseSink = new();
    private Task<GameSession>? _loading;
    private GameSession? _loaded;
    private bool _exited;
    private bool _ownsSession;
    private bool _deferredEntry;
    private ReferenceAnimations? _animationPlayback;
    private AnimationEventRouter? _animationEvents;

    public PapyrusRuntime()
    {
        ProcessMode = ProcessModeEnum.Always;
        ProcessPhysicsPriority = -1;
        Cells = new PapyrusCellHost(this);
        References = new PapyrusReferenceHost(this, () => Session, IsPlayerReference);
        SceneState = new PapyrusSceneStateHost(this);
        Flow = new PapyrusSessionHost(() => Session, killer => Teammates.GivesXp(killer), () => UnresolvedKillers++);
        _binder = new PapyrusNativeBinder(this);
    }

    public PapyrusRuntime(GameSession session) : this()
    {
        Session = session;
        _lease.Id = PapyrusRuntimeWiring.CaptureSession().SessionId;
        session.FragmentFailed = failure => GD.PushWarning($"[Papyrus] {failure}");
        PapyrusSessionHost.WireDecodeQuest(session);
    }

    internal PapyrusCellHost Cells { get; }
    internal PapyrusReferenceHost References { get; }
    internal PapyrusSceneStateHost SceneState { get; }
    internal PapyrusSessionHost Flow { get; }
    internal ReferencePoseSink PoseSink => _referencePoseSink;
    internal bool Exited => _exited;

    public GameSession? Session { get; internal set; }
    public StartupOutcome Initialization => _initialization;
    public string? Refusal { get; internal set; }
    public string? LoadFailure { get; internal set; }
    public bool QuestCleanupFailed { get; internal set; }
    public bool Loading => Initialization.State == StartupState.Pending && LoadFailure is null;
    public int QuestRevision => Session is null ? 0 : 1 + Session.QuestStages.StageChanges;
    public int RefusedActivations { get; internal set; }
    public int RefusedMetadata { get; internal set; }
    public int UnresolvedKillers { get; internal set; }
    public int InstructionBudget { get; set; } = PapyrusHostDefaults.StepBudget;
    public TimeSpan FragmentFrameBudget { get; set; } = TimeSpan.FromMilliseconds(12);
    public static Func<string, bool>? PackageReevaluator { get; set; } = PapyrusRuntimeWiring.DefaultPackageReevaluator;

    public AdapterReport? CombatNatives { get; internal set; }
    public AdapterReport? EquipmentNatives { get; internal set; }
    public AdapterReport? ActorStateNatives { get; internal set; }
    public AdapterReport? InventoryNatives { get; internal set; }
    public ReferenceAnimationNativeAdapters? Animations { get; internal set; }
    public ChargenNativeAdapters? ChargenNatives { get; internal set; }
    public LooksMenuNativeAdapters? Looks { get; internal set; }
    public SceneRuntime? Scenes => SceneState.Scenes;
    public SceneWorld? SceneHost => SceneState.SceneHost;
    public SceneResumeQueue SceneResumes => SceneState.SceneResumes;
    public UiReport? HeadlessUiReport => Flow.HeadlessUiReport;

    public ActorEquipment Equipment { get; } = new();
    public ActivationBlocks Blocks { get; } = new();
    public ActivateParentGraph ActivateParents { get; } = new();
    public DelayedActivationQueue DelayedActivations { get; } = new();
    public PlayerTeammates Teammates { get; } = new();
    public ScriptTimers Timers { get; } = new();
    public ScriptTimers GameTimers { get; } = new(ScriptTimers.GameTimeHandlerName);
    public HazardHost Hazards { get; } = new();
    public AttackTiming AttackTiming { get; } = new();
    public KeywordOverlay Keywords { get; } = new();
    public EventRegistrations Registrations { get; } = new();
    public ActorValueOverlay ActorValueOverlay { get; } = new();
    public ActiveMagicEffects ActiveMagicEffects { get; } = new();
    public ActorRuntimeOverlay ActorRuntimeOverlay { get; } = new();
    public LocationRefTypeOverlay LocationRefTypes { get; } = new();
    public CustomEventRegistry CustomEvents { get; } = new();
    public ScriptedDoorLocks DoorLocks { get; } = PapyrusRuntimeWiring.CreateDoorLocks();
    public CarryState CarriedForms { get; } = new();
    public LoopingRefs RefLoops { get; } = LoopingRefs.Shared;
    public ReferenceAnimations AnimationPlayback => _animationPlayback ??= PapyrusRuntimeWiring.CreateAnimationPlayback(_referencePoseSink);
    public AnimationEventRouter AnimationEvents => _animationEvents ??= PapyrusRuntimeWiring.CreateAnimationEvents(AnimationPlayback, AttackTiming);

    public event Action<DueChildActivation>? ChildActivationDue;

    public static PapyrusRuntime? Find(Node context)
    {
        if (!context.IsInsideTree()) return null;
        var root = context.GetTree().Root;
        if (!root.HasMeta(RuntimeKey) || root.GetMeta(RuntimeKey).AsGodotObject() is not PapyrusRuntime runtime
            || !IsInstanceValid(runtime)) return null;
        if (!runtime._lease.IsLive(PapyrusRuntimeWiring.IsSessionCurrent))
        {
            runtime.RetireSession(root);
            return null;
        }
        return runtime;
    }

    public static void Retire()
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root } || !root.HasMeta(RuntimeKey)) return;
        var runtime = root.GetMeta(RuntimeKey).AsGodotObject() as PapyrusRuntime;
        root.RemoveMeta(RuntimeKey);
        PapyrusRuntimeWiring.DetachUi();
        if (runtime is not null && IsInstanceValid(runtime)) runtime.QueueFree();
    }

    public static PapyrusRuntime Ensure(Node context)
    {
        if (Find(context) is { } found) return found;
        var snapshot = PapyrusRuntimeWiring.CaptureSession();
        var runtime = new PapyrusRuntime { Name = "PapyrusRuntime", _deferredEntry = true };
        runtime._lease.Id = snapshot.SessionId;
        var root = context.GetTree().Root;
        root.SetMeta(RuntimeKey, runtime);
        root.CallDeferred(Node.MethodName.AddChild, runtime);
        return runtime;
    }

    public static void RetireForNewGame(Node context)
    {
        var root = context.GetTree().Root;
        if (root.HasMeta(RuntimeKey) && root.GetMeta(RuntimeKey).AsGodotObject() is PapyrusRuntime runtime
            && IsInstanceValid(runtime)) runtime.RetireSession(root);
    }

    public static bool TryOwner(Node node, out PapyrusOwnerId owner) => PapyrusCellHost.TryOwner(node, out owner);

    public override void _EnterTree()
    {
        if (_lease.Retired)
        {
            QueueFree();
            return;
        }
        if (_lease.Id < 0) _lease.Id = PapyrusRuntimeWiring.CaptureSession().SessionId;
        if (!IsCurrentSession())
        {
            RetireSession();
            return;
        }
        _exited = false;
        ProcessMode = ProcessModeEnum.Always;
        GetTree().Root.SetMeta(RuntimeKey, this);
        Flow.SubscribeActorEvents();
    }

    public override void _Ready()
    {
        if (!_lease.IsLive(PapyrusRuntimeWiring.IsSessionCurrent))
        {
            RetireSession();
            return;
        }
        PapyrusRuntimeWiring.SyncAudioSession();
        if (Session is not null)
        {
            InitializeSession();
            if (QuestCleanupFailed) return;
        }
        PapyrusCellHost.AttachExistingStreams(GetTree().Root);
        if (Session is not null || _initialization.State == StartupState.Failed) return;
        PapyrusRuntimeWiring.MarkVmPending();
        var snapshot = PapyrusRuntimeWiring.CaptureSession();
        if (snapshot.SessionId != _lease.Id)
        {
            RetireSession();
            return;
        }
        var assetCacheRoot = PapyrusRuntimeWiring.DefaultAssetCacheRoot();
        _loading = Task.Run(() => PapyrusSessionHost.LoadGameSession(snapshot.SessionId, snapshot.DataRoots, snapshot.PluginPaths,
            ScriptCacheLayout.DefaultRoot, assetCacheRoot));
    }

    public override void _ExitTree()
    {
        _exited = true;
        References.ClearScriptSounds();
        Flow.ClearQuestsIfBound();
        Flow.UnsubscribeActorEvents();
        var root = GetTree().Root;
        if (root.HasMeta(RuntimeKey) && root.GetMeta(RuntimeKey).AsGodotObject() == this) root.RemoveMeta(RuntimeKey);
    }

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        RetireSession(queueFree: false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_lease.Retired || !IsCurrentSession() || QuestCleanupFailed ||
            _initialization.State != StartupState.Ready || GetTree().Paused || Session is null) return;
        References.TickReferenceTranslations(delta);
    }

    public override void _Process(double delta)
    {
        if (_lease.Retired) return;
        if (!IsCurrentSession())
        {
            RetireSession();
            return;
        }
        if (QuestCleanupFailed) return;
        if (_loading?.IsCompleted == true)
        {
            var loading = _loading;
            _loading = null;
            if (_lease.Retired || !IsCurrentSession() || _initialization.State == StartupState.Failed)
            {
                PendingSessionLoad.Abandon(loading, session => session.Dispose());
                if (!_lease.Retired && !IsCurrentSession()) RetireSession();
                return;
            }
            try
            {
                Session = _loaded = loading.GetAwaiter().GetResult();
                _ownsSession = true;
                Session.FragmentFailed = failure => GD.PushWarning($"[Papyrus] {failure}");
                GD.Print($"[Papyrus] session loaded: scripts={Session.PexScripts.Count} questStartup={Session.QuestStartup.Count} cachedCells={Cells.Count} cache={PapyrusSessionHost.CacheFingerprint()}");
                InitializeSession();
            }
            catch (Exception error)
            {
                FailInitialization(error);
            }
        }
        if (_initialization.State != StartupState.Ready) return;
        RunReferenceEvents(delta);
        Cells.TickAttachRetries(delta);
        SceneState.Tick(delta);
        PumpHeadlessUi();
        ChargenNatives?.Tick(delta);
        PapyrusRuntimeWiring.TickPresentation(delta);
        Flow.DrainStoryEvents();
        Session?.RunQueuedFragments(FragmentFrameBudget);
        Session?.Host.RunStep(InstructionBudget);
        Flow.ReportNativeFailure();
    }

    public void FailInitialization(Exception error)
    {
        if (!_initialization.Fail(error)) return;
        Flow.ResetStory();
        LoadFailure = Refusal = error.Message;
        PapyrusRuntimeWiring.MarkVmFailed(error);
        Flow.ReleaseQuests();
        Flow.DetachUi();
        Flow.UnbindActorEvents();
        if (_ownsSession) _loaded?.Dispose();
        _loaded = null;
        _ownsSession = false;
        Session = null;
        GD.PrintErr($"[Papyrus] initialization failed: {error.Message}");
    }

    public int QueueActivateParentChildren(
        string parentRefKey,
        object? activator = null,
        IReadOnlySet<string>? visited = null,
        int hop = 0) =>
        DelayedActivations.EnqueueFromParent(parentRefKey, ActivateParents, activator, visited, hop);

    public int PumpHeadlessUi() => Flow.PumpHeadlessUi();

    public void AttachCell(string cell, Node root) => Cells.AttachCell(cell, root);

    public void DetachCell(Node root) => Cells.DetachCell(root);

    public EventBatch? Activate(Node3D reference, Node3D activator) => Cells.Activate(reference, activator);

    public int Notify3DLoaded(string refKey) => ChargenNatives?.Notify3DLoaded(refKey) ?? 0;

    public void Notify3DUnloaded(string refKey) => ChargenNatives?.Notify3DUnloaded(refKey);

    public int NotifyCell3DLoaded(Node cellRoot) => Cells.NotifyCell3DLoaded(cellRoot);

    public void NotifyCell3DUnloaded(Node cellRoot) => Cells.NotifyCell3DUnloaded(cellRoot);

    public bool IsPlayerReference(string refKey) => PapyrusRuntimeWiring.IsPlayerReference(refKey);

    public IReadOnlyDictionary<string, byte[]> SceneStateSections() => SceneState.SceneStateSections();

    public IReadOnlyDictionary<string, byte[]> ScriptEventSections() => ScriptEventsSave.Sections(Timers, Registrations, CustomEvents);

    public IReadOnlyDictionary<string, byte[]> GameTimerSections() => GameTimersSave.Sections(GameTimers);

    public void RestoreGameTimers(IReadOnlyList<SavedTimer> saved) => SceneState.RestoreGameTimers(saved);

    public void RestoreScriptEvents(ScriptEventsSnapshot snapshot) => SceneState.RestoreScriptEvents(snapshot);

    public void RestoreSceneState(SceneStateSnapshot snapshot) => SceneState.RestoreSceneState(snapshot);

    internal RestoredStateSnapshot CaptureRestoredState() => SceneState.CaptureRestoredState();

    internal void RestoreRestoredState(RestoredStateSnapshot snapshot) => SceneState.RestoreRestoredState(snapshot);

    internal void ClearRestoredState() => SceneState.ClearRestoredState();

    internal void ResetGameTimerClock() => References.ResetGameTimerClock();

    internal IReadOnlyList<ReferenceItemEvent> CaptureItemEvents() => References.ItemEvents?.Queued ?? Array.Empty<ReferenceItemEvent>();

    internal void RestoreItemEvents(IEnumerable<ReferenceItemEvent> events) => References.ItemEvents?.Restore(events);

    internal void RaiseChildActivationDue(DueChildActivation due) => ChildActivationDue?.Invoke(due);

    private void RunReferenceEvents(double delta)
    {
        if (Session is null || References.Activations is null) return;
        References.DrainFastTravel(Session);
        if (!GetTree().Paused)
        {
            Timers.Deliver(Session.Host, delta);
            if (References.ElapsedGameHours() is { } hours)
            {
                ActiveMagicEffects.Advance(hours * 3600);
                GameTimers.Deliver(Session.Host, hours);
            }
        }
        AnimationPlayback.Deliver(Session.Host, delta);
        Hazards.Advance(delta);
        References.Activations.Drain(delta);
        foreach (var due in DelayedActivations.Advance(delta))
            RaiseChildActivationDue(due);
        CustomEvents.Drain(Session.Host);
        References.ItemEvents?.Drain(Session.Host);
        Looks?.Drain();
    }

    internal void ReleaseSession()
    {
        References.ClearScriptSounds();
        if (_ownsSession) (_loaded ?? Session)?.Dispose();
        _loaded = null;
        _ownsSession = false;
        Session = null;
    }

    internal void AdoptQuestNatives() => _binder.AdoptQuestNatives();

    private void InitializeSession()
    {
        if (!_lease.IsLive(PapyrusRuntimeWiring.IsSessionCurrent) || _initialization.State != StartupState.Pending) return;
        try
        {
            PapyrusRuntimeWiring.MarkVmPending();
            PapyrusSessionHost.WireDecodeQuest(Session!);
            Flow.LoadStoryTree();
            _binder.BindActorSystems();
            StartQuests();
            if (QuestCleanupFailed) return;
            Cells.AttachAll();
            if (_initialization.Complete()) PapyrusRuntimeWiring.MarkVmReady();
        }
        catch (Exception error)
        {
            FailInitialization(error);
        }
    }

    private void StartQuests()
    {
        Flow.AttachUi(Session!);
        ActorEnableState.ClearAll();
        PlayHost.InputControls.Clear();
        PlayHost.ImageSpaceModifiers.Clear();
        Teammates.Clear();
        SceneState.ClearReferenceEvents();
        Flow.BindQuests(Session!);
        EngineLiveState.Readiness.Pending(Subsystem.Quests);
        QuestStartupResult result;
        try
        {
            Session!.QuestStages.LogEntrySelector = PapyrusSessionLoader.SelectLogEntry;
            Session.BindQuestNatives(PapyrusSessionLoader.QuestOwners(Session));
            AdoptQuestNatives();
            result = Session.StartNewGame();
        }
        catch (QuestCleanupException error)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Quests, error);
            EngineLiveState.Readiness.Fail(Subsystem.Vm, error);
            Flow.ReleaseQuests();
            QuestCleanupFailed = true;
            LoadFailure = Refusal = error.Message;
            Initialization.Fail(error);
            Flow.DetachUiOnFailure(Session);
            ReleaseSession();
            GD.PrintErr($"[Papyrus] {Refusal}");
            return;
        }
        catch (Exception error)
        {
            EngineLiveState.Readiness.Fail(Subsystem.Quests, error);
            throw;
        }
        if (result.Reasons.Count == 0)
        {
            EngineLiveState.Readiness.Ready(Subsystem.Quests);
        }
        else
        {
            Refusal = string.Join("; ", result.Reasons);
            EngineLiveState.Readiness.Fail(Subsystem.Quests, new InvalidOperationException(Refusal));
            GD.PrintErr($"[Papyrus] quest startup blocked {result.Blocked.Count} quest(s), {result.Started} started: {Refusal}");
        }
    }

    private bool IsCurrentSession() => _lease.IsCurrent(PapyrusRuntimeWiring.IsSessionCurrent);

    private void RetireSession(Node? publishedRoot = null, bool queueFree = true)
    {
        if (!SessionRetirement.Run(_lease, this, queueFree)) return;
        var root = publishedRoot ?? (IsInsideTree() ? GetTree().Root : null);
        if (root is not null && root.HasMeta(RuntimeKey) && root.GetMeta(RuntimeKey).AsGodotObject() == this)
            root.RemoveMeta(RuntimeKey);
    }

    void ISessionRetirementTarget.StopProcessing()
    {
        Flow.ResetStory();
        SetProcess(false);
        Flow.UnbindActorEvents();
    }

    void ISessionRetirementTarget.DetachStreams()
    {
        Cells.DetachAll();
        SceneState.ClearReferenceEvents();
    }

    void ISessionRetirementTarget.ClearQuestState()
    {
        SceneState.UnhookQuestStart();
        Flow.ReleaseQuests();
    }

    void ISessionRetirementTarget.DetachUi() => Flow.DetachUi();

    void ISessionRetirementTarget.DisposeSession() => ReleaseSession();

    void ISessionRetirementTarget.DisposePendingLoad()
    {
        if (_loading is not { } loading) return;
        _loading = null;
        PendingSessionLoad.Abandon(loading, session => session.Dispose());
    }

    void ISessionRetirementTarget.ReleaseNode()
    {
        if (!IsInstanceValid(this)) return;
        if (IsInsideTree()) QueueFree();
        else if (!_deferredEntry) Free();
    }
}

internal sealed class PapyrusCellHost(PapyrusRuntime runtime)
{
    private readonly Dictionary<Node, string> _cells = new();
    private readonly Dictionary<Area3D, (Area3D.BodyEnteredEventHandler Enter, Area3D.BodyExitedEventHandler Exit)> _triggerHandlers = new();

    private GameSession? Session => runtime.Session;

    internal int Count => _cells.Count;

    internal void AttachCell(string cell, Node root)
    {
        if (_cells.ContainsKey(root)) return;
        _cells.Add(root, cell);
        RegisterActivateParents(root);
        if (Session is null || runtime.Initialization.State != StartupState.Ready)
        {
            GD.Print($"[Papyrus] cell {cell} waits for the script session ({(runtime.LoadFailure is null ? "still loading" : "load failed: " + runtime.LoadFailure)}); no owner is attached yet.");
            return;
        }
        runtime.SceneState.ResumeParkedScenes(cell);
        var admitted = new HashSet<PapyrusOwnerId>();
        var attached = new List<(Node Node, PapyrusOwnerId Owner)>();
        AttachReferences(cell, root, admitted, attached);
        Session.ReattachCell(cell, admitted);
        Announce(attached);
        NotifyCell3DLoaded(root);
    }

    internal void DetachCell(Node root)
    {
        if (!_cells.Remove(root, out var cell)) return;
        UnregisterActivateParents(root);
        UnwireTriggerHandlers(root);
        if (_cells.ContainsValue(cell)) return;
        runtime.SceneState.SuspendScenesIn(root, cell);
        if (Session is not null) Unannounce(root);
        NotifyCell3DUnloaded(root);
        Session?.DetachCell(cell);
    }

    internal void AttachAll()
    {
        foreach (var entry in _cells)
        {
            if (!GodotObject.IsInstanceValid(entry.Key) || !entry.Key.IsInsideTree()) continue;
            var attached = new List<(Node Node, PapyrusOwnerId Owner)>();
            AttachReferences(entry.Value, entry.Key, null, attached);
            Announce(attached);
        }
    }

    internal void DetachAll()
    {
        var session = Session;
        foreach (var (cellRoot, cell) in _cells.ToArray())
        {
            if (GodotObject.IsInstanceValid(cellRoot))
            {
                DetachCell(cellRoot);
                continue;
            }
            _cells.Remove(cellRoot);
            if (!_cells.ContainsValue(cell)) session?.DetachCell(cell);
        }
        foreach (var area in _triggerHandlers.Keys.ToArray()) UnwireTriggerHandler(area);
    }

    internal EventBatch? Activate(Node3D reference, Node3D activator)
    {
        if (Session is null || !TryOwner(reference, out var owner) || !TryOwner(activator, out var source))
        {
            runtime.RefusedActivations++;
            runtime.Refusal = "activation requires a ready Papyrus session and explicit reference/activator identities";
            return null;
        }
        return Session.Activate(owner, source, ActorTypeOf(source));
    }

    internal void TickAttachRetries(double delta)
    {
        if (Session is null) return;
        var abandoned = Session.AttachRetries.Abandoned;
        Session.AttachRetries.Tick(delta);
        if (Session.AttachRetries.Abandoned != abandoned)
            GD.PrintErr($"[Papyrus] attach retry abandoned {Session.AttachRetries.Abandoned - abandoned} reference(s), last: {Session.AttachRetries.LastAbandonReason}");
    }

    internal int NotifyCell3DLoaded(Node cellRoot)
    {
        if (runtime.ChargenNatives is null || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        var woken = 0;
        NotifyCell3DRecursive(cellRoot, loaded: true, ref woken);
        return woken;
    }

    internal void NotifyCell3DUnloaded(Node cellRoot)
    {
        if (runtime.ChargenNatives is null || !GodotObject.IsInstanceValid(cellRoot)) return;
        var ignored = 0;
        NotifyCell3DRecursive(cellRoot, loaded: false, ref ignored);
    }

    internal static void AttachExistingStreams(Node node)
    {
        if (node is WorldspaceStreamer streamer) streamer.ReattachPapyrusCells();
        foreach (var child in node.GetChildren()) AttachExistingStreams(child);
    }

    internal static bool TryOwner(Node node, out PapyrusOwnerId owner) => PapyrusReferenceLookup.TryOwner(node, out owner);

    internal void Trigger(Area3D volume, PapyrusOwnerId area, Node body, bool entering)
    {
        if (!ActorEnableState.IsEnabled(volume)) return;
        Node? holder = body;
        PapyrusOwnerId actor = default;
        while (holder is not null && !TryOwner(holder, out actor)) holder = holder.GetParent();
        var name = entering ? "OnTriggerEnter" : "OnTriggerLeave";
        if (runtime.Exited || !GodotObject.IsInstanceValid(runtime) || Session is null || holder is null)
        {
            GD.Print($"[Papyrus] {name} {area.Key} skipped: {body.Name} carries no reference identity");
            return;
        }
        var batch = Session.Trigger(area, actor, entering, ActorTypeOf(actor));
        GD.Print($"[Papyrus] {name} {area.Key} by {actor.Key}: delivered={batch.Delivered} refused={batch.Refused} no-handler={batch.NoHandler}");
        foreach (var outcome in batch.Outcomes.Where(outcome => outcome.Result != EventDelivery.Delivered))
            GD.Print($"[Papyrus] {name} {outcome.Owner.Key} {outcome.Result}: {outcome.Reason ?? "no reason given"}{(Session.Host is RadicleScriptHost radicle && outcome.Result == EventDelivery.Refused && radicle.LastNativeFailure is { } failure ? $"; last native failure: {failure}" : "")}");
    }

    private string? ActorTypeOf(PapyrusOwnerId owner) => runtime.IsPlayerReference(owner.Discriminator) ? "Actor" : null;

    private void RegisterActivateParents(Node root)
    {
        var keys = new List<string>();
        CollectFormKeys(root, keys);
        if (keys.Count == 0) return;
        foreach (var (refKey, flags, parents) in RadicleLinkedRefs.ReadActivateParentsBatch(keys))
            runtime.ActivateParents.Register(refKey, flags, parents);
    }

    private static void CollectFormKeys(Node node, List<string> keys)
    {
        if (node.HasMeta("fo4_form_key"))
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                keys.Add(refKey);
        }
        foreach (var child in node.GetChildren())
            CollectFormKeys(child, keys);
    }

    private void UnregisterActivateParents(Node node)
    {
        if (node.HasMeta("fo4_form_key"))
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
                runtime.ActivateParents.UnregisterChild(refKey);
        }
        foreach (var child in node.GetChildren())
            UnregisterActivateParents(child);
    }

    private void AttachReferences(string cell, Node node, HashSet<PapyrusOwnerId>? admitted = null,
        List<(Node Node, PapyrusOwnerId Owner)>? attached = null, bool children = true)
    {
        if (node.HasMeta(ScriptAttachments.MetadataKey))
        {
            if (node.HasMeta("fo4_script_source_unsupported")
                && node.GetMeta("fo4_script_source_unsupported").VariantType != Variant.Type.Bool)
            {
                runtime.RefusedMetadata++;
                runtime.Refusal = "script source status must be boolean metadata";
            }
            else if (TryOwner(node, out var owner))
            {
                var metadata = node.GetMeta(ScriptAttachments.MetadataKey).AsString();
                var result = Session!.AttachReference(cell, owner, metadata,
                    node.HasMeta("fo4_script_source_unsupported") && node.GetMeta("fo4_script_source_unsupported").AsBool());
                TraceAttach(node, owner, metadata, result);
                if (result.Refusal is not null) runtime.Refusal = result.Refusal;
                else foreach (var initialization in result.Initialization)
                    if (!initialization.Completed && initialization.Reason != VmStopReason.Waiting) runtime.Refusal = initialization.Message ?? initialization.Reason.ToString();
                if (result.Ready)
                {
                    admitted?.Add(owner);
                    attached?.Add((node, owner));
                }
            }
            else
            {
                runtime.RefusedMetadata++;
                runtime.Refusal = "script metadata has no explicit placed-reference and base-form identities";
                var waiting = node;
                Session!.AttachRetries.Enqueue(waiting.GetInstanceId().ToString(), () => RetryAttach(cell, waiting));
            }
        }
        if (node is Area3D area && area.IsInGroup("trigger_volumes") && TryOwner(area, out var triggerOwner))
            WireTriggerHandler(area, triggerOwner);
        if (children) foreach (var child in node.GetChildren()) AttachReferences(cell, child, admitted, attached);
    }

    private string? RetryAttach(string cell, Node node)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return null;
        if (!TryOwner(node, out _)) return "no explicit placed-reference and base-form identities yet";
        var attached = new List<(Node Node, PapyrusOwnerId Owner)>();
        AttachReferences(cell, node, new HashSet<PapyrusOwnerId>(), attached, false);
        Announce(attached);
        return null;
    }

    private static void TraceAttach(Node node, PapyrusOwnerId owner, string metadata, ReferenceAttachResult result)
    {
        string scripts;
        try { scripts = string.Join(",", ScriptAttachments.Parse(metadata).Select(attachment => attachment.Name)); }
        catch (Exception error) { scripts = $"unparsed({error.Message})"; }
        string outcome = result.Refusal is not null ? $"refused reason=\"{result.Refusal}\" {result.Detail}"
            : !result.Ready
                ? "init-failed " + string.Join("; ", result.Initialization.Select((init, i) => $"{result.Instances[i].ScriptName}:{init.Reason}{(init.Message is null ? "" : " " + init.Message)} failure=\"{result.Instances[i].Failure ?? "none"}\" key={init.Key ?? "none"}").Where((_, i) => !result.Initialization[i].Completed && result.Initialization[i].Reason != VmStopReason.Waiting))
                : $"attached instances={result.Instances.Count}";
        var issues = result.Issues.Count == 0 ? "" : " issues=[" + string.Join("; ", result.Issues) + "]";
        GD.Print($"[Papyrus] attach owner={owner.Key} node={node.Name} scripts=[{scripts}] {outcome}{issues}");
    }

    private void Announce(List<(Node Node, PapyrusOwnerId Owner)> attached)
    {
        if (attached.Count == 0) return;
        foreach (var (node, owner) in attached)
            if (node is Area3D area && area.IsInGroup("trigger_volumes"))
                WireTriggerHandler(area, owner);
        foreach (var outcome in Session!.Lifecycle.TransitionLoad(attached.Select(entry => entry.Owner)))
            GD.Print($"[Papyrus] {outcome.EventName} {outcome.Owner.Key} delivered={outcome.Delivered} {outcome.Reason}");
    }

    private void Unannounce(Node node)
    {
        var owners = new List<PapyrusOwnerId>();
        CollectRegisteredOwners(node, owners);
        if (owners.Count == 0) return;
        foreach (var outcome in Session!.Lifecycle.TransitionUnload(owners))
            GD.Print($"[Papyrus] {outcome.EventName} {outcome.Owner.Key} delivered={outcome.Delivered} {outcome.Reason}");
    }

    private void CollectRegisteredOwners(Node node, List<PapyrusOwnerId> owners)
    {
        if (TryOwner(node, out var owner) && Session!.Events.IsRegistered(owner))
            owners.Add(owner);
        foreach (var child in node.GetChildren()) CollectRegisteredOwners(child, owners);
    }

    internal void WireTriggerHandler(Area3D area, PapyrusOwnerId owner)
    {
        area.CollisionMask |= PhysicsLayers.Bit(PhysicsLayers.PickOnly);
        if (area.HasMeta("papyrus_trigger_wired")) return;
        area.SetMeta("papyrus_trigger_wired", true);
        Area3D.BodyEnteredEventHandler entered = body => PapyrusRuntime.Find(area)?.Cells.Trigger(area, owner, body, true);
        Area3D.BodyExitedEventHandler exited = body => PapyrusRuntime.Find(area)?.Cells.Trigger(area, owner, body, false);
        _triggerHandlers[area] = (entered, exited);
        area.BodyEntered += entered;
        area.BodyExited += exited;
    }

    private void UnwireTriggerHandlers(Node node)
    {
        if (node is Area3D area) UnwireTriggerHandler(area);
        foreach (var child in node.GetChildren()) UnwireTriggerHandlers(child);
    }

    private void UnwireTriggerHandler(Area3D area)
    {
        if (!_triggerHandlers.Remove(area, out var handlers) || !GodotObject.IsInstanceValid(area)) return;
        area.BodyEntered -= handlers.Enter;
        area.BodyExited -= handlers.Exit;
        if (area.HasMeta("papyrus_trigger_wired")) area.RemoveMeta("papyrus_trigger_wired");
    }

    private void NotifyCell3DRecursive(Node node, bool loaded, ref int woken)
    {
        if (node.HasMeta("fo4_form_key") && node.GetMeta("fo4_form_key").VariantType is Variant.Type.String or Variant.Type.StringName)
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
            {
                if (loaded) woken += runtime.ChargenNatives!.Notify3DLoaded(refKey);
                else runtime.ChargenNatives!.Notify3DUnloaded(refKey);
            }
        }
        foreach (var child in node.GetChildren()) NotifyCell3DRecursive(child, loaded, ref woken);
    }
}
