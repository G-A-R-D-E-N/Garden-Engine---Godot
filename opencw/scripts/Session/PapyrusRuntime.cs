using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

public partial class PapyrusRuntime : Node, ISessionRetirementTarget, IPapyrusCellHostRuntime, IScriptRuntime
{
    private readonly PapyrusRuntimeLifecycle _lifecycle = new();
    private readonly IPapyrusNativeBinder _binder;
    private readonly PapyrusRuntimeLoop _loop;
    private readonly Action _retireSession;

    public PapyrusRuntime()
    {
        ProcessMode = ProcessModeEnum.Always;
        ProcessPhysicsPriority = -1;
        VitalsEffectsBridge = new PlayerVitalsEffectsBridge(ActiveMagicEffects);
        CellHost = new PapyrusCellHost(this);
        References = new PapyrusReferenceHost(this, () => Session, IsPlayerReference, SharedAttackTiming);
        Flow = new PapyrusSessionHost(() => Session, killer => Teammates.GivesXp(killer), () => UnresolvedKillers++,
            (quest, alias) => SceneHost?.Aliases.Inspect(quest, alias));
        SceneState = new PapyrusSceneStateHost(() => Session, new PapyrusSceneStateDeps(
            References,
            Flow,
            new RestoredStateTables(Timers, GameTimers, Registrations, CustomEvents, References.AnimationPlayback, SharedAttackTiming) { Updates = Updates },
            Keywords,
            LocRefOverlay,
            ClearActorAndWorldOverlays));
        EngineLiveState.Store.Keywords = Keywords;
        PlayerSession = new PlayerSessionEvents(Registrations);
        ActorLimbsRules.Ensure(ActorLimbs);
        _binder = PapyrusNativeBinderFactory.Create?.Invoke(this)
            ?? throw new InvalidOperationException("PapyrusNativeBinder is not registered.");
        _retireSession = () => RetireSession();
        _loop = new PapyrusRuntimeLoop(new PapyrusRuntimeLoopDeps(
            new PapyrusRuntimeHosts(References, CellHost, SceneState, Flow, SceneState.Tables),
            new PapyrusRuntimeEffects(ActiveMagicEffects, Hazards, Projectiles, DelayedActivations, due => ChildActivationDue?.Invoke(due)),
            new PapyrusRuntimeCallbacks(
                () =>
                {
                    Looks?.Drain();
                    if (Session is not { } live) return;
                    PlayerSession.Drain(live.Host, (long)Engine.GetProcessFrames());
                },
                dt => ChargenNatives?.Tick(dt),
                () => FragmentFrameBudget,
                () => InstructionBudget)));
        PlayerCombatActions.Projectiles = Projectiles;
    }

    public PapyrusRuntime(GameSession session) : this()
    {
        Session = session;
        _lifecycle.Lease.Id = PapyrusSessionHost.CaptureSessionId();
        session.FragmentFailed = failure => GD.Print($"[Papyrus] {failure}");
        PapyrusSessionHost.WireDecodeQuest(session);
    }

    internal PapyrusCellHost CellHost { get; }
    internal PapyrusReferenceHost References { get; }
    internal PapyrusSceneStateHost SceneState { get; }
    internal PapyrusSessionHost Flow { get; }
    internal bool Exited => _lifecycle.Exited;

    public GameSession? Session { get; internal set; }
    public StartupOutcome Initialization => _lifecycle.Initialization;
    public string? Refusal { get; internal set; }
    public string? LoadFailure { get; internal set; }
    public bool QuestCleanupFailed { get; internal set; }
    public bool Loading => Initialization.State == StartupState.Pending && LoadFailure is null;
    internal bool StartingQuests => Loading && _lifecycle.QuestStartBegan != 0;
    public int QuestRevision => Session is null ? 0 : 1 + Session.QuestStages.StageChanges;
    public int RefusedActivations { get; internal set; }
    public int RefusedMetadata { get; internal set; }
    public int UnresolvedKillers { get; internal set; }
    public int InstructionBudget { get; set; } = PapyrusRuntimeLifecycle.DefaultStepBudget;
    public TimeSpan FragmentFrameBudget { get; set; } = TimeSpan.FromMilliseconds(12);
    public bool WorldSimulationPaused { get; set; }
    public static Func<string, bool>? PackageReevaluator { get; set; }

    public ReferenceAnimationNativeAdapters? Animations { get; internal set; }
    public ChargenNativeAdapters? ChargenNatives { get; internal set; }
    public LooksMenuNativeAdapters? Looks { get; internal set; }
    public SceneRuntime? Scenes => SceneState.Scenes;
    public SceneWorld? SceneHost => SceneState.SceneHost;
    QuestAliasResolver? IScriptRuntime.QuestAliases => SceneHost?.Aliases;
    int IScriptRuntime.PackageOverrideRevision => SceneHost?.Overrides.Revision ?? 0;
    ActivePackage? IScriptRuntime.PackageOverrideOf(string refKey) => SceneHost?.Overrides.Of(refKey);
    ActivePackage? IScriptRuntime.RereadPackageOverride(string refKey) => SceneHost?.CurrentOverrideOf(refKey);
    public SceneResumeQueue SceneResumes => SceneState.SceneResumes;

    public ActorEquipment Equipment { get; } = new();
    public ActivationBlocks Blocks { get; } = new();
    public ActivateParentGraph ActivateParents { get; } = new();
    public DelayedActivationQueue DelayedActivations { get; } = new();
    public PlayerTeammates Teammates { get; } = new();
    public ScriptTimers Timers { get; } = new();
    public ScriptTimers GameTimers { get; } = new(ScriptTimers.GameTimeHandlerName);
    public ScriptUpdateQueue Updates { get; } = new();
    public HazardHost Hazards { get; } = new();
    internal PlayerVitalsEffectsBridge VitalsEffectsBridge { get; }
    public ProjectileHost Projectiles => _projectiles ??= new ProjectileHost(Hazards);
    private ProjectileHost? _projectiles;
    public AttackTiming SharedAttackTiming { get; } = new();
    public KeywordOverlay Keywords { get; } = new();
    public EventRegistrations Registrations { get; } = new();
    public ActorValueOverlay ActorValueOverlay { get; } = new();
    public ActorLimbs ActorLimbs { get; } = new();
    public ActiveMagicEffects ActiveMagicEffects { get; } = new();
    public ActorRuntimeOverlay ActorRuntimeOverlay { get; } = new();
    public LocationRefTypeOverlay LocRefOverlay { get; } = new();
    public CustomEventRegistry CustomEvents { get; } = new();
    public PlayerSessionEvents PlayerSession { get; }
    public ReferenceAnimations ReferencePlayback => References.AnimationPlayback;
    public AnimationEventRouter AnimationEvents => References.AnimationEvents;
    internal LiveVisualEffects? LiveEffects { get; set; }

    public event Action<DueChildActivation>? ChildActivationDue;

    public static PapyrusRuntime? Find(Node context)
    {
        if (!context.IsInsideTree()) return null;
        var root = context.GetTree().Root;
        if (!root.HasMeta(PapyrusRuntimeLifecycle.RuntimeKey)
            || root.GetMeta(PapyrusRuntimeLifecycle.RuntimeKey).AsGodotObject() is not PapyrusRuntime runtime
            || !IsInstanceValid(runtime)) return null;
        if (!runtime._lifecycle.IsLive)
        {
            runtime.RetireSession(root);
            return null;
        }
        return runtime;
    }

    static PapyrusRuntime()
    {
        ScriptRuntimeAccess.Resolver = Of;
        ScriptRuntimeAccess.OwnerOf = PapyrusCellHost.TryOwner;
        ScriptRuntimeAccess.CurrentActorLimbs = () => LatestLive()?.ActorLimbs;
    }

    private static PapyrusRuntime? LatestLive()
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }
            || !root.HasMeta(PapyrusRuntimeLifecycle.RuntimeKey)
            || root.GetMeta(PapyrusRuntimeLifecycle.RuntimeKey).AsGodotObject() is not PapyrusRuntime runtime
            || !IsInstanceValid(runtime) || !runtime._lifecycle.IsLive)
            return null;
        return runtime;
    }

    internal static PapyrusRuntime? Of(Node? context) => context is null ? null : Find(context);

    public static void Retire()
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }
            || !root.HasMeta(PapyrusRuntimeLifecycle.RuntimeKey)) return;
        var runtime = root.GetMeta(PapyrusRuntimeLifecycle.RuntimeKey).AsGodotObject() as PapyrusRuntime;
        PapyrusRuntimeLifecycle.RetireActive(root, runtime);
    }

    public static PapyrusRuntime Ensure(Node context)
    {
        if (Find(context) is { } found) return found;
        var runtime = new PapyrusRuntime { Name = "PapyrusRuntime" };
        runtime._lifecycle.DeferredEntry = true;
        runtime._lifecycle.Lease.Id = PapyrusSessionHost.CaptureSessionId();
        var root = context.GetTree().Root;
        root.SetMeta(PapyrusRuntimeLifecycle.RuntimeKey, runtime);
        root.CallDeferred(Node.MethodName.AddChild, runtime);
        return runtime;
    }

    public static void RetireForNewGame(Node context)
    {
        var root = context.GetTree().Root;
        if (root.HasMeta(PapyrusRuntimeLifecycle.RuntimeKey)
            && root.GetMeta(PapyrusRuntimeLifecycle.RuntimeKey).AsGodotObject() is PapyrusRuntime runtime
            && IsInstanceValid(runtime)) runtime.RetireSession(root);
    }

    public override void _EnterTree()
    {
        LowerLayerPortBindings.BindLockEvents();
        PapyrusRuntimeLifecycle.EnterTree(this, _lifecycle, Flow, () => RetireSession());
    }

    public override void _Ready() =>
        PapyrusRuntimeLifecycle.Ready(this, _lifecycle, () => Session, () => QuestCleanupFailed, InitializeSession, () => RetireSession());

    public override void _ExitTree()
    {
        Keywords.Clear();
        PapyrusRuntimeLifecycle.ExitTree(this, _lifecycle, References, Flow);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) RetireSession(queueFree: false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (WorldSimulationPaused || _lifecycle.Lease.Retired || !_lifecycle.IsCurrentSession || QuestCleanupFailed ||
            _lifecycle.Initialization.State != StartupState.Ready || GetTree().Paused || Session is null) return;
        References.TickReferenceTranslations(delta);
    }

    public override void _Process(double delta)
    {
        if (_lifecycle.Lease.Retired) return;
        if (!_lifecycle.IsCurrentSession)
        {
            RetireSession();
            return;
        }
        if (QuestCleanupFailed) return;
        if (PapyrusRuntimeLifecycle.TryCompletePendingLoad(_lifecycle, _retireSession, FailInitialization, CellHost.Count, out var loadedNow) is { } loaded && loadedNow)
        {
            Session = loaded;
        }
        var starting = _lifecycle.Initialization.State == StartupState.Pending;
        if (starting) InitializeSession();
        if (_lifecycle.Initialization.State != StartupState.Ready) return;
        var tickBegan = System.Diagnostics.Stopwatch.GetTimestamp();
        _loop.TickActiveFrame(delta, GetTree().Paused || WorldSimulationPaused, Session);
        if (starting) StartupTimeline.Mark($"Papyrus first frame (main thread {System.Diagnostics.Stopwatch.GetElapsedTime(tickBegan).TotalMilliseconds:0} ms)");
    }

    public void FailInitialization(Exception error) =>
        PapyrusRuntimeLifecycle.FailInitialization(
            _lifecycle,
            Flow,
            error,
            message => LoadFailure = Refusal = message,
            () => Session = null);

    public int QueueActivateParentChildren(
        string parentRefKey,
        object? activator = null,
        IReadOnlySet<string>? visited = null,
        int hop = 0) =>
        DelayedActivations.EnqueueFromParent(parentRefKey, ActivateParents, activator, visited, hop);

    public int PumpHeadlessUi() => Flow.PumpHeadlessUi();

    public void AttachCell(string cell, Node root) => CellHost.AttachCell(cell, root);

    public void DetachCell(Node root) => CellHost.DetachCell(root);

    public EventBatch? Activate(Node3D reference, Node3D activator) => CellHost.Activate(reference, activator);

    public void OpenStateChanged(Node3D reference, bool open, Node3D? actor) => CellHost.OpenStateChanged(reference, open, actor);

    public void ContainerChanged(Node3D reference, Node3D? newContainer) => CellHost.ContainerChanged(reference, newContainer);

    public bool QueueManualPickup(string containerRefKey, string itemKey, int count, string? sourceRefKey, string? itemReference) =>
        References.QueueManualPickup(containerRefKey, itemKey, count, sourceRefKey, itemReference);

    public void SatDown(Node3D actor, Node3D furniture) => CellHost.SatDown(actor, furniture, ReferencePlayback);

    public void StoodUp(Node3D actor, Node3D furniture) => CellHost.StoodUp(actor, furniture, ReferencePlayback);

    public int Notify3DLoaded(string refKey) => ChargenNatives?.Notify3DLoaded(refKey) ?? 0;

    public void Notify3DUnloaded(string refKey) => ChargenNatives?.Notify3DUnloaded(refKey);

    public int NotifyCell3DLoaded(Node cellRoot)
    {
        if (ChargenNatives is null || !IsInstanceValid(cellRoot)) return 0;
        var woken = 0;
        NotifyCell3DRecursive(cellRoot, loaded: true, ref woken);
        return woken;
    }

    public void NotifyCell3DUnloaded(Node cellRoot)
    {
        if (ChargenNatives is null || !IsInstanceValid(cellRoot)) return;
        var ignored = 0;
        NotifyCell3DRecursive(cellRoot, loaded: false, ref ignored);
    }

    public bool IsPlayerReference(string refKey) => PapyrusSessionHost.IsPlayerReference(refKey);

    internal void ResetGameTimerClock() => References.ResetGameTimerClock();

    string? IPapyrusCellHostRuntime.Refusal { get => Refusal; set => Refusal = value; }
    int IPapyrusCellHostRuntime.RefusedActivations { get => RefusedActivations; set => RefusedActivations = value; }
    int IPapyrusCellHostRuntime.RefusedMetadata { get => RefusedMetadata; set => RefusedMetadata = value; }
    bool IPapyrusCellHostRuntime.IsExited => _lifecycle.Exited;
    bool IPapyrusCellHostRuntime.IsHostObjectValid => IsInstanceValid(this);
    bool IPapyrusCellHostRuntime.IsCurrentCellsHost(Node context) => ReferenceEquals(Find(context), this);
    void IPapyrusCellHostRuntime.ResumeParkedScenes(string cell) => SceneState.ResumeParkedScenes(cell);
    void IPapyrusCellHostRuntime.SuspendScenesIn(Node root, string cell) => SceneState.SuspendScenesIn(root, cell);
    int IPapyrusCellHostRuntime.NotifyCell3DLoaded(Node cellRoot) => NotifyCell3DLoaded(cellRoot);
    void IPapyrusCellHostRuntime.NotifyCell3DUnloaded(Node cellRoot) => NotifyCell3DUnloaded(cellRoot);

    internal void ReleaseSession()
    {
        if (Session is { } ending) PapyrusBinderLog.PrintRadicleDiagnostics(ending.Host);
        _projectiles?.Clear();
        PapyrusRuntimeLifecycle.ReleaseSession(_lifecycle, References, Session, () => Session = null);
    }

    internal void AdoptQuestNatives() => _binder.AdoptQuestNatives();

    private void InitializeSession()
    {
        if (Session is not { } session) return;
        session.RemoteEventRegistrations = Registrations;
        PapyrusRuntimeLifecycle.InitializeSession(
            _lifecycle,
            session,
            Flow,
            CellHost,
            _binder,
            PrepareNewGameOverlays,
            AdoptQuestNatives,
            error =>
            {
                QuestCleanupFailed = true;
                LoadFailure = Refusal = error.Message;
            },
            refusal => Refusal = refusal,
            () =>
            {
                ReleaseSession();
                GD.PrintErr($"[Papyrus] {Refusal}");
            },
            FailInitialization,
            () => QuestCleanupFailed);
    }

    private void PrepareNewGameOverlays()
    {
        ActorEnableState.ClearAll();
        PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
        Teammates.Clear();
        SceneState.ClearReferenceEvents();
    }

    private void ClearActorAndWorldOverlays(bool abandonDialogueAndEquipment)
    {
        if (abandonDialogueAndEquipment)
        {
            Equipment.Clear();
            NpcDialogue.AbandonActive();
        }
        Hazards.Clear();
        Projectiles.Clear();
        ActorValueOverlay.Clear();
        ActorLimbs.Clear();
        ActiveMagicEffects.Clear();
        ActorRuntimeOverlay.Clear();
        Looks?.Clear();
        PlayerSession.Clear();
        ChargenNatives?.Clear();
        DelayedActivations.Clear();
        PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
    }

    private void NotifyCell3DRecursive(Node node, bool loaded, ref int woken)
    {
        if (node.HasMeta("fo4_form_key")
            && node.GetMeta("fo4_form_key").VariantType is Variant.Type.String or Variant.Type.StringName)
        {
            var refKey = node.GetMeta("fo4_form_key").AsString();
            if (!string.IsNullOrWhiteSpace(refKey))
            {
                if (loaded) woken += ChargenNatives!.Notify3DLoaded(refKey);
                else ChargenNatives!.Notify3DUnloaded(refKey);
            }
        }
        foreach (var child in node.GetChildren())
            NotifyCell3DRecursive(child, loaded, ref woken);
    }

    private void RetireSession(Node? publishedRoot = null, bool queueFree = true) =>
        PapyrusRuntimeLifecycle.RetireSession(this, _lifecycle, this, publishedRoot, queueFree);

    void ISessionRetirementTarget.StopProcessing()
    {
        Flow.ResetStory();
        OpenCommonwealth.Services.Ui.PipBoy.PlayerGearSync.Release(Equipment);
        SetProcess(false);
        Flow.UnbindActorEvents();
    }

    void ISessionRetirementTarget.DetachStreams()
    {
        CellHost.DetachAll();
        SceneState.ClearReferenceEvents();
    }

    void ISessionRetirementTarget.ClearQuestState()
    {
        SceneState.UnhookQuestStart();
        Flow.ReleaseQuests();
    }

    void ISessionRetirementTarget.DetachUi()
    {
        PapyrusChargenUiWiring.ReleaseLooks(Looks);
        Flow.DetachUi();
    }

    void ISessionRetirementTarget.DisposeSession() => ReleaseSession();

    void ISessionRetirementTarget.DisposePendingLoad() => PapyrusRuntimeLifecycle.DisposePendingLoad(_lifecycle);

    void ISessionRetirementTarget.ReleaseNode() => PapyrusRuntimeLifecycle.ReleaseNode(this, _lifecycle.DeferredEntry);
}
