using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusRuntimeHosts
{
    public PapyrusRuntimeHosts(
        PapyrusReferenceHost references,
        PapyrusCellHost cells,
        PapyrusSceneStateHost sceneState,
        PapyrusSessionHost flow,
        RestoredStateTables tables)
    {
        References = references;
        Cells = cells;
        SceneState = sceneState;
        Flow = flow;
        Tables = tables;
    }

    public PapyrusReferenceHost References { get; }
    public PapyrusCellHost Cells { get; }
    public PapyrusSceneStateHost SceneState { get; }
    public PapyrusSessionHost Flow { get; }
    public RestoredStateTables Tables { get; }
}

internal sealed class PapyrusRuntimeEffects
{
    public PapyrusRuntimeEffects(
        ActiveMagicEffects activeMagicEffects,
        ActiveEffectScripts effectScripts,
        HazardHost hazards,
        ProjectileHost projectiles,
        DelayedActivationQueue delayedActivations,
        Action<DueChildActivation> onChildActivationDue,
        Func<LiveVisualEffects?>? getLiveEffects = null)
    {
        ActiveMagicEffects = activeMagicEffects;
        EffectScripts = effectScripts;
        Hazards = hazards;
        Projectiles = projectiles;
        DelayedActivations = delayedActivations;
        OnChildActivationDue = onChildActivationDue;
        GetLiveEffects = getLiveEffects;
    }

    public ActiveMagicEffects ActiveMagicEffects { get; }
    public ActiveEffectScripts EffectScripts { get; }
    public HazardHost Hazards { get; }
    public ProjectileHost Projectiles { get; }
    public DelayedActivationQueue DelayedActivations { get; }
    public Action<DueChildActivation> OnChildActivationDue { get; }
    public Func<LiveVisualEffects?>? GetLiveEffects { get; }
}

internal sealed class PapyrusRuntimeCallbacks
{
    public PapyrusRuntimeCallbacks(
        Action drainLooks,
        Action<double> tickChargen,
        Func<TimeSpan> getFragmentBudget,
        Func<int> getInstructionBudget)
    {
        DrainLooks = drainLooks;
        TickChargen = tickChargen;
        GetFragmentBudget = getFragmentBudget;
        GetInstructionBudget = getInstructionBudget;
    }

    public Action DrainLooks { get; }
    public Action<double> TickChargen { get; }
    public Func<TimeSpan> GetFragmentBudget { get; }
    public Func<int> GetInstructionBudget { get; }
}

internal sealed class PapyrusRuntimeLoopDeps
{
    public PapyrusRuntimeLoopDeps(
        PapyrusRuntimeHosts hosts,
        PapyrusRuntimeEffects effects,
        PapyrusRuntimeCallbacks callbacks)
    {
        Hosts = hosts;
        Effects = effects;
        Callbacks = callbacks;
    }

    public PapyrusRuntimeHosts Hosts { get; }
    public PapyrusRuntimeEffects Effects { get; }
    public PapyrusRuntimeCallbacks Callbacks { get; }

    public PapyrusReferenceHost References => Hosts.References;
    public PapyrusCellHost Cells => Hosts.Cells;
    public PapyrusSceneStateHost SceneState => Hosts.SceneState;
    public PapyrusSessionHost Flow => Hosts.Flow;
    public RestoredStateTables Tables => Hosts.Tables;
    public ActiveMagicEffects ActiveMagicEffects => Effects.ActiveMagicEffects;
    public ActiveEffectScripts EffectScripts => Effects.EffectScripts;
    public HazardHost Hazards => Effects.Hazards;
    public ProjectileHost Projectiles => Effects.Projectiles;
    public DelayedActivationQueue DelayedActivations => Effects.DelayedActivations;
    public Func<LiveVisualEffects?>? GetLiveEffects => Effects.GetLiveEffects;
    public Action<DueChildActivation> OnChildActivationDue => Effects.OnChildActivationDue;
    public Action DrainLooks => Callbacks.DrainLooks;
    public Action<double> TickChargen => Callbacks.TickChargen;
    public Func<TimeSpan> GetFragmentBudget => Callbacks.GetFragmentBudget;
    public Func<int> GetInstructionBudget => Callbacks.GetInstructionBudget;
}

internal sealed class PapyrusRuntimeLoop
{
    private const double DiagnosticsDelaySeconds = 10;
    private readonly PapyrusRuntimeLoopDeps _deps;
    private readonly ReferenceDistanceEvents _distances;
    private readonly Func<double?> _elapsedGameHours;
    private readonly Action _tickSceneAction;
    private readonly Func<TimeSpan> _deferElapsed;
    private readonly Action<TimeSpan> _stepCellAttach;
    private readonly Action<TimeSpan> _stepStoryEvents;
    private readonly Action<TimeSpan> _stepFragments;
    private readonly Func<ReferenceItemEvent, EventBatch?> _relayItemEvent;
    private GameSession? _cachedSessionForAlias;
    private Func<string, int, string?>? _cachedResolveQuestAlias;
    private GameSession? _activeItemEventSession;
    private long _deferStartTimestamp;
    private GameSession? _pendingSession;
    private double _pendingSceneDelta;
    private GameSession? _timed;
    private GameSession? _diagnosed;
    private double _sinceSession;
    private PapyrusSimulationCadence _cadence;

    internal PapyrusRuntimeLoop(PapyrusRuntimeLoopDeps deps)
    {
        _deps = deps;
        _elapsedGameHours = () => _deps.References.ElapsedGameHours();
        _tickSceneAction = () => _deps.SceneState.Tick(_pendingSceneDelta);
        _deferElapsed = () => Stopwatch.GetElapsedTime(_deferStartTimestamp);
        _stepCellAttach = remaining =>
        {
            long stepStart = Stopwatch.GetTimestamp();
            var triggerBudget = PapyrusFrameBudget.CapAllowance(remaining, TimeSpan.FromMilliseconds(2));
            if (triggerBudget > TimeSpan.Zero) _deps.Cells.PumpPendingTriggers(triggerBudget);
            var afterTriggers = PapyrusFrameBudget.Remaining(Stopwatch.GetElapsedTime(stepStart), remaining);
            var cellBudget = PapyrusFrameBudget.CapAllowance(afterTriggers, PapyrusFrameBudget.DefaultCellAttachBudget);
            if (cellBudget > TimeSpan.Zero) _deps.Cells.PumpPendingCellAttachments(cellBudget);
        };
        _stepStoryEvents = _ =>
        {
            _deps.Flow.WireStoryHost(_elapsedGameHours);
            _deps.Flow.DrainStoryEvents();
        };
        _stepFragments = remaining =>
        {
            if (_pendingSession is not null) _pendingSession.RunQueuedFragments(remaining);
        };
        _relayItemEvent = queued => _activeItemEventSession is { } active && ActorRegistry.Find(queued.Owner)?.Owner is { } actor
            ? active.SendToReferenceAndAliases(queued.Name, actor, queued.Arguments.ToArray())
            : null;
        _distances = new ReferenceDistanceEvents(
            deps.Tables.Registrations,
            key => deps.References.ReferencePosition(key) ?? PapyrusReferenceLookup.RecordPosition(key),
            PapyrusReferenceLookup.MemberHandle,
            message => Godot.GD.Print(message),
            deps.References.SeesReference);
    }

    private static LiveVisualEffects? FindLiveEffects()
    {
        if (Godot.Engine.GetMainLoop() is not Godot.SceneTree tree || tree.Root is null) return null;
        return PapyrusRuntime.Find(tree.Root)?.LiveEffects;
    }

    internal void TickActiveFrame(double delta, bool paused, GameSession? session, bool forceVmStep = false)
    {
        var frameBudget = PapyrusFrameBudget.EffectiveFrameBudget(_deps.GetFragmentBudget());
        long frameStart = Stopwatch.GetTimestamp();
        bool stepVm = _cadence.TryStep(delta, Godot.Engine.TimeScale, paused, forceVmStep, out double simDelta, out double eventDelta);
        RunPlayerCriticalWork(delta, paused, session, stepVm, simDelta, eventDelta);
        if (stepVm)
        {
            var deferrableBudget = PapyrusFrameBudget.DeferrableBudget(
                Stopwatch.GetElapsedTime(frameStart),
                frameBudget,
                PapyrusFrameBudget.MinDeferrableStepBudget);
            session?.AttachHeldReferences();
            TickBudgetedFrameWork(session, deferrableBudget);
            if (session is not null) session.Host.RunStep(_deps.GetInstructionBudget());
        }
        _deps.Flow.ReportNativeFailure();
        // Do not poll full-VM CaptureState() every 0.5s on the main thread; it serializes/hashes the entire
        // script VM (25ms at startup, 1,050-1,380ms in Vault 111/Commonwealth, causing a frame-rate death spiral).
        // InputEnableLayer = None releases immediately in O(1) via RadicleScriptHost.InputLayerReleased on property write.
        PrintDiagnosticsOnceSettled(delta, paused, session);
    }

    private void RunPlayerCriticalWork(double delta, bool paused, GameSession? session, bool stepSimulation, double simDelta, double eventDelta)
    {
        if (session is not null) _deps.References.DrainFastTravel(session);
        if (stepSimulation) RunPapyrusSimulationStep(paused, session, simDelta, eventDelta);
        _deps.Flow.PumpHeadlessUi();
        _deps.TickChargen(delta);
        PapyrusAudioUiWiring.TickPresentation(delta);
        PapyrusAudioUiWiring.TickVisualEffects(_deps.GetLiveEffects?.Invoke() ?? FindLiveEffects(), paused ? 0.0 : delta);
    }

    private void RunPapyrusSimulationStep(bool paused, GameSession? session, double simDelta, double eventDelta)
    {
        _deps.Flow.ConfigureStoryHost(_elapsedGameHours);
        if (session is not null)
        {
            if (!paused) RunTimedEvents(simDelta, session);
            RunUnpausedEvents(eventDelta, session);
        }
        _deps.Cells.TickAttachRetries(eventDelta);
        if (session is null) _deps.SceneState.Tick(simDelta);
        else
        {
            _pendingSceneDelta = simDelta;
            session.TickScenes(_tickSceneAction);
        }
    }

    private void TickBudgetedFrameWork(GameSession? session, TimeSpan deferrableBudget)
    {
        _deferStartTimestamp = Stopwatch.GetTimestamp();
        _pendingSession = session;
        try
        {
            PapyrusFrameBudget.RunBudgetedSteps(
                deferrableBudget,
                _deferElapsed,
                _stepCellAttach,
                _stepStoryEvents,
                _stepFragments);
        }
        finally
        {
            _pendingSession = null;
        }
    }

    private void PrintDiagnosticsOnceSettled(double delta, bool paused, GameSession? session)
    {
        if (session is null || paused) return;
        if (!ReferenceEquals(_timed, session))
        {
            _timed = session;
            _sinceSession = 0;
        }
        if (ReferenceEquals(_diagnosed, session)) return;
        _sinceSession += delta;
        if (_sinceSession < DiagnosticsDelaySeconds || session.QuestStages.QueuedFragments > 0) return;
        _diagnosed = session;
        PapyrusBinderLog.PrintRadicleDiagnostics(session.Host);
    }

    private void RunTimedEvents(double delta, GameSession session)
    {
        if (!ReferenceEquals(_cachedSessionForAlias, session))
        {
            _cachedSessionForAlias = session;
            _cachedResolveQuestAlias = session.ResolveQuestAlias;
        }
        var hours = _deps.References.ElapsedGameHours() ?? 0;
        _deps.Tables.Updates!.Drain(session.Host, delta, hours);
        _deps.Tables.Timers.Deliver(session.Host, delta);
        _distances.Deliver(session.Host, _cachedResolveQuestAlias, delta);
        _deps.Cells.TickPlayerLocation();
        PapyrusActorServiceWiring.SettleSpellTime(_deps.ActiveMagicEffects);
        PapyrusActorServiceWiring.RetestConditions(_deps.ActiveMagicEffects, session.Services?.ActorState, delta);
        _deps.Tables.GameTimers.Deliver(session.Host, hours);
        DestructibleHost.Advance(delta, session);
    }

    private void RunUnpausedEvents(double delta, GameSession session)
    {
        _deps.EffectScripts.Reconcile(session.Host);
        _deps.References.Audio.TickAnimationPlayback(session.Host, delta);
        _deps.Hazards.Advance(delta);
        _deps.Projectiles.Advance(delta);
        _deps.References.Activations?.Drain(delta);
        if (_deps.DelayedActivations.Pending > 0)
        {
            var dueList = _deps.DelayedActivations.Advance(delta);
            for (int i = 0; i < dueList.Count; i++)
                _deps.OnChildActivationDue(dueList[i]);
        }
        var customEvents = _deps.Tables.CustomEvents;
        customEvents.Drain(session.Host);
        var failures = customEvents.Failures;
        for (int i = 0; i < failures.Count; i++) Godot.GD.PushWarning($"Papyrus queued call rejected: {failures[i]}");
        if (_deps.References.ItemEvents is { Pending: > 0 } itemEvents)
        {
            _activeItemEventSession = session;
            try
            {
                itemEvents.Drain(session.Host, _relayItemEvent);
            }
            finally
            {
                _activeItemEventSession = null;
            }
        }
        _deps.DrainLooks();
    }
}
