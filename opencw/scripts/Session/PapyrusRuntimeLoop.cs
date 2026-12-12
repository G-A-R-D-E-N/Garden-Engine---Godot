using System;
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
        HazardHost hazards,
        ProjectileHost projectiles,
        DelayedActivationQueue delayedActivations,
        Action<DueChildActivation> onChildActivationDue)
    {
        ActiveMagicEffects = activeMagicEffects;
        Hazards = hazards;
        Projectiles = projectiles;
        DelayedActivations = delayedActivations;
        OnChildActivationDue = onChildActivationDue;
    }

    public ActiveMagicEffects ActiveMagicEffects { get; }
    public HazardHost Hazards { get; }
    public ProjectileHost Projectiles { get; }
    public DelayedActivationQueue DelayedActivations { get; }
    public Action<DueChildActivation> OnChildActivationDue { get; }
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
    public HazardHost Hazards => Effects.Hazards;
    public ProjectileHost Projectiles => Effects.Projectiles;
    public DelayedActivationQueue DelayedActivations => Effects.DelayedActivations;
    public Action<DueChildActivation> OnChildActivationDue => Effects.OnChildActivationDue;
    public Action DrainLooks => Callbacks.DrainLooks;
    public Action<double> TickChargen => Callbacks.TickChargen;
    public Func<TimeSpan> GetFragmentBudget => Callbacks.GetFragmentBudget;
    public Func<int> GetInstructionBudget => Callbacks.GetInstructionBudget;
}

internal sealed class PapyrusRuntimeLoop
{
    private const double DiagnosticsDelaySeconds = 10;
    private const double ControlLayerSweepSeconds = 0.5;
    private readonly PapyrusRuntimeLoopDeps _deps;
    private readonly DroppedControlLayers _controlLayers = new();
    private readonly ReferenceDistanceEvents _distances;
    private double _sinceControlSweep;
    private GameSession? _timed;
    private GameSession? _diagnosed;
    private double _sinceSession;

    internal PapyrusRuntimeLoop(PapyrusRuntimeLoopDeps deps)
    {
        _deps = deps;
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

    internal void TickActiveFrame(double delta, bool paused, GameSession? session)
    {
        RunReferenceEvents(delta, paused, session);
        TickSceneAndSession(delta, paused, session);
        ReleaseDroppedControlLayers(delta, session);
        PrintDiagnosticsOnceSettled(delta, paused, session);
    }

    private void TickSceneAndSession(double delta, bool paused, GameSession? session)
    {
        _deps.Cells.TickAttachRetries(delta);
        if (session is null) _deps.SceneState.Tick(delta);
        else session.TickScenes(() => _deps.SceneState.Tick(delta));
        _deps.Flow.PumpHeadlessUi();
        _deps.TickChargen(delta);
        PapyrusAudioUiWiring.TickPresentation(delta);
        PapyrusAudioUiWiring.TickVisualEffects(FindLiveEffects(), paused ? 0.0 : delta);
        _deps.Flow.DrainStoryEvents();
        session?.RunQueuedFragments(_deps.GetFragmentBudget());
        session?.Host.RunStep(_deps.GetInstructionBudget());
        _deps.Flow.ReportNativeFailure();
    }

    private void ReleaseDroppedControlLayers(double delta, GameSession? session)
    {
        _sinceControlSweep += delta;
        if (_sinceControlSweep < ControlLayerSweepSeconds || session?.Host is not RadicleScriptHost host) return;
        _sinceControlSweep = 0;
        var controls = PlayerControlLock.Current;
        var locking = controls.Capture().Where(entry => entry.Mask != PlayerControlMask.None || entry.FastTravelDisabled);
        foreach (var layer in _controlLayers.Find(host, locking.Select(entry => entry.Id)))
            controls.Delete(layer);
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

    private void RunReferenceEvents(double delta, bool paused, GameSession? session)
    {
        if (session is null) return;
        _deps.References.DrainFastTravel(session);
        if (!paused) RunTimedEvents(delta, session);
        RunUnpausedEvents(delta, session);
    }

    private void RunTimedEvents(double delta, GameSession session)
    {
        var hours = _deps.References.ElapsedGameHours() ?? 0;
        _deps.Tables.Updates!.Drain(session.Host, delta, hours);
        _deps.Tables.Timers.Deliver(session.Host, delta);
        _distances.Deliver(session.Host, session.ResolveQuestAlias, delta);
        _deps.Cells.TickPlayerLocation();
        _deps.ActiveMagicEffects.Advance(hours * 3600);
        _deps.Tables.GameTimers.Deliver(session.Host, hours);
    }

    private void RunUnpausedEvents(double delta, GameSession session)
    {
        _deps.References.TickAnimationPlayback(session.Host, delta);
        _deps.Hazards.Advance(delta);
        _deps.Projectiles.Advance(delta);
        _deps.References.Activations?.Drain(delta);
        foreach (var due in _deps.DelayedActivations.Advance(delta))
            _deps.OnChildActivationDue(due);
        _deps.Tables.CustomEvents.Drain(session.Host);
        _deps.References.ItemEvents?.Drain(session.Host);
        _deps.DrainLooks();
    }
}
