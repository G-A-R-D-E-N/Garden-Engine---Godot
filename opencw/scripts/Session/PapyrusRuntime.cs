using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public partial class PapyrusRuntime : Node, ISessionRetirementTarget, IPapyrusCellHostRuntime, IScriptRuntime
{
    private static StringName? _formKeyMetaSn;
    private readonly PapyrusRuntimeLifecycle _lifecycle = new();
    private readonly IPapyrusNativeBinder _binder;
    private readonly PapyrusRuntimeLoop _loop;
    private readonly Action _retireSession;

    public PapyrusRuntime()
    {
        ProcessMode = ProcessModeEnum.Always;
        ProcessPhysicsPriority = -1;
        VitalsEffectsBridge = new PlayerVitalsEffectsBridge(ActiveMagicEffects);
        EffectScripts = new ActiveEffectScripts(ActiveMagicEffects, EffectBindings, MagicEffectScripts.Of);
        CellHost = new PapyrusCellHost(this);
        References = new PapyrusReferenceHost(this, () => Session, IsPlayerReference, SharedAttackTiming);
        Flow = new PapyrusSessionHost(() => Session, killer => Teammates.GivesXp(killer), () => UnresolvedKillers++,
            (quest, alias) => SceneHost?.Aliases.Inspect(quest, alias));
        SceneState = new PapyrusSceneStateHost(() => Session, new PapyrusSceneStateDeps(
            References,
            Flow,
            new RestoredStateTables(Timers, GameTimers, Registrations, CustomEvents, References.Audio.AnimationPlayback, SharedAttackTiming) { Updates = Updates },
            Keywords,
            LocRefOverlay,
            ClearActorAndWorldOverlays));
        EngineLiveState.Store.Keywords = Keywords;
        PlayerSession = new PlayerSessionEvents(Registrations)
        {
            StatSource = OpenCommonwealth.Services.Ui.Character.PlayerStats.Current.Scripted,
            MagicEffects = ActiveMagicEffects,
            RadiationSource = () => OpenCommonwealth.Services.Combat.PlayerHealth.Current?.TakeRadiation() ?? default,
            ResolveAlias = (quest, alias) => Session?.ResolveQuestAlias?.Invoke(quest, alias),
            FilterHolds = EffectFilterHolds,
            HandleOf = PapyrusReferenceLookup.MemberHandle,
        };
        ActorLimbsRules.Ensure(ActorLimbs);
        _binder = PapyrusNativeBinderFactory.Create?.Invoke(this)
            ?? throw new InvalidOperationException("PapyrusNativeBinder is not registered.");
        _retireSession = () => RetireSession();
        _loop = new PapyrusRuntimeLoop(new PapyrusRuntimeLoopDeps(
            new PapyrusRuntimeHosts(References, CellHost, SceneState, Flow, SceneState.Tables),
            new PapyrusRuntimeEffects(ActiveMagicEffects, EffectScripts, Hazards, Projectiles, DelayedActivations, due => ChildActivationDue?.Invoke(due), () => LiveEffects),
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
        McmPapyrusNatives.CurrentCustomEvents = CustomEvents;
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
    public TimeSpan FragmentFrameBudget { get; set; } = TimeSpan.FromMilliseconds(4);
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
    public ActiveEffectBindings EffectBindings { get; } = new();
    internal ActiveEffectScripts EffectScripts { get; }
    public ActorRuntimeOverlay ActorRuntimeOverlay { get; } = new();
    public LocationRefTypeOverlay LocRefOverlay { get; } = NativeWorldState.Current.LocationRefs;
    public CustomEventRegistry CustomEvents { get; } = new();
    public PlayerSessionEvents PlayerSession { get; }
    public ReferenceAnimations ReferencePlayback => References.Audio.AnimationPlayback;
    public AnimationEventRouter AnimationEvents => References.Audio.AnimationEvents;
    internal LiveVisualEffects? LiveEffects { get; set; }

    public event Action<DueChildActivation>? ChildActivationDue;

    private static StringName? _runtimeKeySn;
    private static StringName RuntimeKeySn => _runtimeKeySn ??= new(PapyrusRuntimeLifecycle.RuntimeKey);
    private static Window? _cachedRoot;
    private static PapyrusRuntime? _cachedRuntime;

    public static PapyrusRuntime? Find(Node context)
    {
        if (!IsInstanceValid(context) || !context.IsInsideTree()) return null;
        var root = context.GetTree().Root;
        if (ReferenceEquals(root, _cachedRoot) && _cachedRuntime is { } cached && IsInstanceValid(cached))
        {
            if (cached._lifecycle.IsLive) return cached;
            _cachedRoot = null;
            _cachedRuntime = null;
            cached.RetireSession(root);
            return null;
        }
        if (!root.HasMeta(RuntimeKeySn)) return null;
        using var meta = root.GetMeta(RuntimeKeySn);
        if (meta.AsGodotObject() is not PapyrusRuntime runtime || !IsInstanceValid(runtime)) return null;
        if (!runtime._lifecycle.IsLive)
        {
            runtime.RetireSession(root);
            return null;
        }
        _cachedRoot = root;
        _cachedRuntime = runtime;
        return runtime;
    }

    static PapyrusRuntime()
    {
        ScriptRuntimeAccess.Resolver = Of;
        ScriptRuntimeAccess.OwnerOf = PapyrusCellHost.TryOwner;
        ScriptRuntimeAccess.CurrentActorLimbs = () => LatestLive()?.ActorLimbs;
        ScriptRuntimeAccess.AnyAiDisabledFast = () => _cachedRuntime is { } r && IsInstanceValid(r) && r._lifecycle.IsLive ? r.ActorRuntimeOverlay.AnyAiDisabled : null;
    }

    private static PapyrusRuntime? LatestLive()
    {
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }) return null;
        if (ReferenceEquals(root, _cachedRoot) && _cachedRuntime is { } cached && IsInstanceValid(cached) && cached._lifecycle.IsLive)
            return cached;
        if (!root.HasMeta(RuntimeKeySn)) return null;
        using var meta = root.GetMeta(RuntimeKeySn);
        if (meta.AsGodotObject() is not PapyrusRuntime runtime || !IsInstanceValid(runtime) || !runtime._lifecycle.IsLive)
            return null;
        _cachedRoot = root;
        _cachedRuntime = runtime;
        return runtime;
    }

    internal static PapyrusRuntime? Of(Node? context) => context is null ? null : Find(context);

    public static void Retire()
    {
        _cachedRoot = null;
        _cachedRuntime = null;
        if (Engine.GetMainLoop() is not SceneTree { Root: { } root }
            || !root.HasMeta(RuntimeKeySn)) return;
        using var meta = root.GetMeta(RuntimeKeySn);
        var runtime = meta.AsGodotObject() as PapyrusRuntime;
        PapyrusRuntimeLifecycle.RetireActive(root, runtime);
    }

    public static PapyrusRuntime Ensure(Node context)
    {
        if (Find(context) is { } found) return found;
        var runtime = new PapyrusRuntime { Name = "PapyrusRuntime" };
        runtime._lifecycle.DeferredEntry = true;
        runtime._lifecycle.Lease.Id = PapyrusSessionHost.CaptureSessionId();
        var root = context.GetTree().Root;
        root.SetMeta(RuntimeKeySn, runtime);
        _cachedRoot = root;
        _cachedRuntime = runtime;
        root.CallDeferred(Node.MethodName.AddChild, runtime);
        return runtime;
    }

    public static void RetireForNewGame(Node context)
    {
        _cachedRoot = null;
        _cachedRuntime = null;
        var root = context.GetTree().Root;
        if (!root.HasMeta(RuntimeKeySn)) return;
        using var meta = root.GetMeta(RuntimeKeySn);
        if (meta.AsGodotObject() is PapyrusRuntime runtime && IsInstanceValid(runtime)) runtime.RetireSession(root);
    }

    public override void _EnterTree()
    {
        LowerLayerPortBindings.BindLockEvents();
        ProjectileHost.WaterHeightAt ??= ProjectileHost.DefaultWaterHeightAt;
        PapyrusRuntimeLifecycle.EnterTree(this, _lifecycle, Flow, () => RetireSession());
    }

    public override void _Ready()
    {
        if (NetSessionController.Active is { IsClient: true }) return;
        PapyrusRuntimeLifecycle.Ready(this, _lifecycle, () => Session, () => QuestCleanupFailed, InitializeSession, () => RetireSession());
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(_cachedRuntime, this))
        {
            _cachedRoot = null;
            _cachedRuntime = null;
        }
        Keywords.Clear();
        PapyrusRuntimeLifecycle.ExitTree(this, _lifecycle, References, Flow);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete) RetireSession(queueFree: false);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (NetSessionController.Active is { IsClient: true }) return;
        if (WorldSimulationPaused || _lifecycle.Lease.Retired || !_lifecycle.IsCurrentSession || QuestCleanupFailed ||
            _lifecycle.Initialization.State != StartupState.Ready || GetTree().Paused || Session is null) return;
        References.TickReferenceTranslations(delta);
    }

    private bool _firstFramePending;

    public override void _Process(double delta)
    {
        if (_lifecycle.Lease.Retired) return;
        if (!_lifecycle.IsCurrentSession)
        {
            RetireSession();
            return;
        }
        if (NetSessionController.Active is { IsClient: true }) return;
        if (QuestCleanupFailed) return;
        if (PapyrusRuntimeLifecycle.TryCompletePendingLoad(_lifecycle, _retireSession, FailInitialization, CellHost.Count, out var loadedNow) is { } loaded && loadedNow)
        {
            Session = loaded;
        }
        var starting = _lifecycle.Initialization.State == StartupState.Pending;
        if (starting)
        {
            InitializeSession();
            if (_lifecycle.Initialization.State == StartupState.Ready)
                _firstFramePending = true;
            return;
        }
        if (_lifecycle.Initialization.State != StartupState.Ready) return;
        var firstFrame = _firstFramePending;
        _firstFramePending = false;
        var tickBegan = System.Diagnostics.Stopwatch.GetTimestamp();
        _loop.TickActiveFrame(delta, GetTree().Paused || WorldSimulationPaused, Session, firstFrame);
        if (firstFrame) StartupTimeline.Mark($"Papyrus first frame (main thread {System.Diagnostics.Stopwatch.GetElapsedTime(tickBegan).TotalMilliseconds:0} ms)");
    }

    public void FailInitialization(Exception error) =>
        PapyrusRuntimeLifecycle.FailInitialization(
            _lifecycle,
            Flow,
            error,
            message => LoadFailure = Refusal = message,
            () =>
            {
                PapyrusDialogueHost.Detach(Session);
                RevokeTeammateStore();
                SceneState.UnhookQuestStart();
                Session = null;
                CompanionPackDriver.ClearSession();
            });

    public bool IsParentActivateOnly(string refKey)
    {
        CellHost.FlushPendingActivateParents(refKey);
        return ActivateParents.IsParentActivateOnly(refKey);
    }

    public bool IsParentActivateOnlyNonBlocking(string refKey)
    {
        CellHost.DrainPendingActivateParents();
        return ActivateParents.IsParentActivateOnly(refKey);
    }

    public int QueueActivateParentChildren(
        string parentRefKey,
        object? activator = null,
        IReadOnlySet<string>? visited = null,
        int hop = 0)
    {
        CellHost.FlushPendingActivateParents();
        return DelayedActivations.EnqueueFromParent(parentRefKey, ActivateParents, activator, visited, hop);
    }

    public int PumpHeadlessUi() => Flow.PumpHeadlessUi();

    public void AttachCell(string cell, Node root) => CellHost.AttachCell(cell, root);

    public void AttachCellDeferred(string cell, Node root) => CellHost.AttachCell(cell, root, pumpImmediately: false);

    public void DetachCell(Node root) => CellHost.DetachCell(root);

    public EventBatch? Activate(Node3D reference, Node3D activator) => CellHost.Activate(reference, activator);

    public void OpenStateChanged(Node3D reference, bool open, Node3D? actor) => CellHost.OpenStateChanged(reference, open, actor);
    public void GrabStateChanged(Node3D reference, bool grabbed) => CellHost.GrabStateChanged(reference, grabbed);

    public void ContainerChanged(Node3D reference, Node3D? newContainer) => CellHost.ContainerChanged(reference, newContainer);

    public bool QueueManualPickup(string containerRefKey, string itemKey, int count, string? sourceRefKey, string? itemReference, bool stolen = false)
    {
        if (IsPlayerReference(containerRefKey) && !string.IsNullOrWhiteSpace(itemKey))
            Flow.QueueEngineStoryEvent("OnStoryAddToPlayer", PlayerStoryEvents.ItemAdded(itemKey, sourceRefKey, stolen));
        return References.QueueManualPickup(containerRefKey, itemKey, count, sourceRefKey, itemReference);
    }

    public void SatDown(Node3D actor, Node3D furniture) => CellHost.SatDown(actor, furniture, ReferencePlayback);

    public void StoodUp(Node3D actor, Node3D furniture) => CellHost.StoodUp(actor, furniture, ReferencePlayback);

    public void ExitFurnitureBlocked(Node3D actor, Node3D furniture) => CellHost.ExitFurnitureBlocked(actor, furniture);

    public int Notify3DLoaded(string refKey) => ChargenNatives?.Notify3DLoaded(refKey) ?? 0;

    public void Notify3DUnloaded(string refKey) => ChargenNatives?.Notify3DUnloaded(refKey);

    public int NotifyCell3DLoaded(Node cellRoot) => NotifyCell3D(cellRoot, loaded: true);

    public void NotifyCell3DUnloaded(Node cellRoot) => NotifyCell3D(cellRoot, loaded: false);

    private int NotifyCell3D(Node cellRoot, bool loaded)
    {
        if (ChargenNatives is null || !IsInstanceValid(cellRoot)) return 0;
        var formKeyMeta = _formKeyMetaSn ??= new("fo4_form_key");
        var woken = 0;
        var keys = new List<string>();
        if (ReferenceEnable.TryCopyCellFormKeys(cellRoot, keys))
        {
            NotifyNodeFormKey(cellRoot, formKeyMeta, loaded, ref woken);
            for (int i = 0; i < keys.Count; i++)
            {
                if (loaded) woken += ChargenNatives.Notify3DLoaded(keys[i]);
                else ChargenNatives.Notify3DUnloaded(keys[i]);
            }
            if (cellRoot.GetNodeOrNull(NpcPuppetMeta.PuppetsName) is { } puppets)
                NotifyCell3DRecursive(puppets, formKeyMeta, loaded, ref woken);
            return woken;
        }
        NotifyCell3DRecursive(cellRoot, formKeyMeta, loaded, ref woken);
        return woken;
    }

    public bool IsPlayerReference(string refKey) => PapyrusSessionHost.IsPlayerReference(refKey);

    private bool EffectFilterHolds(string filter, string item)
    {
        var lists = Session?.FormLists;
        if (lists?.HasForm(filter, item) == true) return true;
        var recorded = RadicleFormLookup.Keywords(item);
        return (lists?.Members(filter) ?? []).Append(filter).Any(keyword =>
            Keywords.Changed(item, keyword) ?? recorded?.Contains(keyword, StringComparer.OrdinalIgnoreCase) ?? false);
    }

    internal void ResetGameTimerClock() => References.ResetGameTimerClock();

    string? IPapyrusCellHostRuntime.Refusal { get => Refusal; set => Refusal = value; }
    int IPapyrusCellHostRuntime.RefusedActivations { get => RefusedActivations; set => RefusedActivations = value; }
    int IPapyrusCellHostRuntime.RefusedMetadata { get => RefusedMetadata; set => RefusedMetadata = value; }
    bool IPapyrusCellHostRuntime.IsExited => _lifecycle.Exited;
    bool IPapyrusCellHostRuntime.IsHostObjectValid => IsInstanceValid(this);
    bool IPapyrusCellHostRuntime.IsCurrentCellsHost(Node context) => ReferenceEquals(Find(context), this);
    void IPapyrusCellHostRuntime.QueueStoryLocationChange(string oldLocation, string newLocation, string playerKey) =>
        Flow.QueueEngineStoryEvent("OnLocationChange", new[]
        {
            PapyrusValue.FromObject(new EngineObjectReference(newLocation) { ScriptType = "Location" }),
            PapyrusValue.FromObject(new EngineObjectReference(oldLocation) { ScriptType = "Location" }),
            PapyrusValue.FromObject(new EngineObjectReference(playerKey)),
            PapyrusValue.FromInt(0),
            PapyrusValue.FromInt(1),
        });

    void IPapyrusCellHostRuntime.ResumeParkedScenes(string cell) => SceneState.ResumeParkedScenes(cell);
    void IPapyrusCellHostRuntime.SuspendScenesIn(Node root, string cell) => SceneState.SuspendScenesIn(root, cell);
    int IPapyrusCellHostRuntime.NotifyCell3DLoaded(Node cellRoot) => NotifyCell3DLoaded(cellRoot);
    void IPapyrusCellHostRuntime.NotifyCell3DUnloaded(Node cellRoot) => NotifyCell3DUnloaded(cellRoot);

    internal void ReleaseSession()
    {
        if (ReferenceEquals(McmPapyrusNatives.CurrentCustomEvents, CustomEvents))
            McmPapyrusNatives.CurrentCustomEvents = null;
        if (Session is { } ending) PapyrusBinderLog.PrintRadicleDiagnostics(ending.Host);
        _projectiles?.Clear();
        RevokeTeammateStore();
        PapyrusRuntimeLifecycle.ReleaseSession(_lifecycle, References, Session, () =>
        {
            PapyrusDialogueHost.Detach(Session);
            Session = null;
            CompanionPackDriver.ClearSession();
        });
    }

    internal void PublishTeammateStore()
    {
        EngineLiveState.Store.IsTeammate = IsTeammateInLedger;
        EngineLiveState.Store.TeammateCount = TeammateCountInLedger;
    }

    internal void RevokeTeammateStore()
    {
        if (!ReferenceEquals(EngineLiveState.Store.IsTeammate?.Target, this)) return;
        EngineLiveState.Store.IsTeammate = null;
        EngineLiveState.Store.TeammateCount = null;
    }

    private bool IsTeammateInLedger(string key) => ContainerLedger.Current.Companions.IsTeammate(key, Teammates.IsTeammate(key));

    private int TeammateCountInLedger() => Teammates.CountWith(
        ContainerLedger.Current.Companions.Current?.RefKey,
        CompanionCommandHost.IsDogmeat);

    internal void AdoptQuestNatives() => _binder.AdoptQuestNatives();

    private void InitializeSession()
    {
        if (NetSessionController.Active is { IsClient: true }) return;
        if (Session is not { } session) return;
        McmPapyrusNatives.CurrentCustomEvents = CustomEvents;
        session.RemoteEventRegistrations = Registrations;
        session.ForgetScriptRegistrations = instance =>
        {
            CustomEvents.Unregister(instance, CustomEventRegistry.Every, CustomEventRegistry.Every);
            Updates.Unregister(instance);
            Updates.UnregisterGameTime(instance);
            ReferencePlayback.UnregisterAll(instance);
        };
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
                PapyrusDialogueHost.Detach(Session);
                RevokeTeammateStore();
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
        CompanionPackDriver.ClearSession();
        CompanionPackDriver.WatchSession(this);
        ActorEnableState.ClearAll();
        ActorMountState.Current.Clear();
        PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
        Teammates.Clear();
        ChargenNatives?.DropScriptWaits();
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
        // Teammate grants are not saved: a load drops them. Kill XP flags stay, because nothing restores them.
        Teammates.ForgetGrants();
        Looks?.Clear();
        PlayerSession.Clear();
        ChargenNatives?.Clear();
        DelayedActivations.Clear();
        ActorMountState.Current.Clear();
        PlayerControlLock.Current.Clear();
        PlayImageSpaceHost.Modifiers.Clear();
    }

    private void NotifyNodeFormKey(Node node, StringName formKeyMeta, bool loaded, ref int woken)
    {
        if (!node.HasMeta(formKeyMeta)) return;
        using var meta = node.GetMeta(formKeyMeta);
        if (meta.VariantType is not (Variant.Type.String or Variant.Type.StringName)) return;
        var refKey = meta.AsString();
        if (string.IsNullOrWhiteSpace(refKey)) return;
        if (loaded) woken += ChargenNatives!.Notify3DLoaded(refKey);
        else ChargenNatives!.Notify3DUnloaded(refKey);
    }

    private void NotifyCell3DRecursive(Node node, StringName formKeyMeta, bool loaded, ref int woken)
    {
        if (ReferenceEnableApplier.IsNonFormKeyLeaf(node, formKeyMeta)) return;
        NotifyNodeFormKey(node, formKeyMeta, loaded, ref woken);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            NotifyCell3DRecursive(node.GetChild(i), formKeyMeta, loaded, ref woken);
    }

    private void RetireSession(Node? publishedRoot = null, bool queueFree = true)
    {
        if (ReferenceEquals(_cachedRuntime, this)) { _cachedRoot = null; _cachedRuntime = null; }
        PapyrusRuntimeLifecycle.RetireSession(this, _lifecycle, this, publishedRoot, queueFree);
    }

    void ISessionRetirementTarget.StopProcessing()
    {
        if (ReferenceEquals(ProjectileHost.WaterHeightAt, ProjectileHost.DefaultWaterHeightAt))
            ProjectileHost.WaterHeightAt = null;
        PlayerThrowables.ClearThrowables();
        Flow.ResetStory();
        OpenCommonwealth.Services.Ui.PipBoy.PlayerGearSync.Release(Equipment);
        SetProcess(false);
        Flow.UnbindActorEvents();
    }

    void ISessionRetirementTarget.DetachStreams()
    {
        CellHost.DetachAll();
        CellHost.Retire();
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

    void ISessionRetirementTarget.DisposeSession()
    {
        CompanionPackDriver.ClearSession();
        ReleaseSession();
    }

    void ISessionRetirementTarget.DisposePendingLoad() => PapyrusRuntimeLifecycle.DisposePendingLoad(_lifecycle);

    void ISessionRetirementTarget.ReleaseNode() => PapyrusRuntimeLifecycle.ReleaseNode(this, _lifecycle.DeferredEntry);
}
