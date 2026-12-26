namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;

public sealed class SceneResumeQueue
{
    public const double MaxWaitSeconds = 30;

    private sealed record Entry(SceneRunState State, double Age);

    private readonly List<Entry> _pending = new();
    private readonly List<SceneRunState> _failed = new();
    private SceneRuntime? _followed;

    public int Pending => _pending.Count;

    public IReadOnlyList<SceneRunState> States => _pending.Select(entry => entry.State).Concat(_failed).ToArray();

    public IReadOnlyList<string> Refusals { get; private set; } = new List<string>();

    public void Enqueue(IEnumerable<SceneRunState> states)
    {
        foreach (var state in states)
        {
            if (_pending.Any(entry => FormKeyComparer.Instance.Equals(entry.State.Scene, state.Scene))) continue;
            _failed.RemoveAll(failed => FormKeyComparer.Instance.Equals(failed.Scene, state.Scene));
            _pending.Add(new Entry(state, 0));
        }
    }

    internal IReadOnlyList<SceneRunState> Retire(Func<SceneRunState, bool> retired)
    {
        var taken = States.Where(retired).ToArray();
        _pending.RemoveAll(entry => taken.Contains(entry.State));
        _failed.RemoveAll(state => taken.Contains(state));
        return taken;
    }

    internal void Follow(SceneRuntime runtime)
    {
        if (ReferenceEquals(_followed, runtime)) return;
        if (_followed is not null) _followed.Admitted -= Supersede;
        runtime.Admitted += Supersede;
        _followed = runtime;
    }

    private void Supersede(string scene) => Retire(state => FormKeyComparer.Instance.Equals(state.Scene, scene));

    public void Clear()
    {
        _pending.Clear();
        _failed.Clear();
        Refusals = new List<string>();
    }

    public (int resumed, IReadOnlyList<string> newRefusals) Tick(double seconds, SceneRuntime runtime)
    {
        Follow(runtime);
        if (!double.IsFinite(seconds) || seconds < 0 || _pending.Count == 0) return (0, Array.Empty<string>());
        var resumed = 0;
        var refusalStart = Refusals.Count;
        var refusals = new List<string>(Refusals);
        foreach (var entry in _pending.ToArray())
        {
            if (!_pending.Contains(entry)) continue;
            var age = entry.Age + seconds;
            SceneStartResult result;
            try
            {
                if (!runtime.Ready(entry.State) && age < MaxWaitSeconds)
                {
                    _pending[_pending.IndexOf(entry)] = entry with { Age = age };
                    continue;
                }
                _pending.Remove(entry);
                result = runtime.Resume(entry.State);
            }
            catch (Exception error)
            {
                _pending.Remove(entry);
                _failed.Add(entry.State);
                refusals.Add($"scene {entry.State.Scene} resume threw {error.GetType().Name}: {error.Message}");
                continue;
            }
            if (result.Outcome is SceneStartOutcome.Started) resumed++;
            else if (result.Outcome is not SceneStartOutcome.AlreadyPlaying)
            {
                _failed.Add(entry.State);
                refusals.Add(result.Detail);
            }
        }
        Refusals = refusals;
        var added = refusals.Count - refusalStart;
        return (resumed, added > 0 ? refusals.GetRange(refusalStart, added) : Array.Empty<string>());
    }
}

public sealed class SceneRuntime
{
    public const int TraceCapacity = 1024;
    public const double ParkedRecheckIntervalSeconds = 1.0;
    public const int PlayerAliasId = SceneActionExecutor.PlayerAliasId;
#pragma warning disable GRD007 // the engine fixes the player NPC_/REFR ids and the game master; Radicle holds the same constants and no record lists them
    public const string PlayerRefKey = "000014:Fallout4.esm";
    public const string PlayerBaseKey = "000007:Fallout4.esm";
#pragma warning restore GRD007

    private const int SettlePasses = 16;

    private readonly Func<string, SceneDef?> _define;
    private readonly ISceneWorld _world;
    private readonly Action<string>? _log;
    private readonly Func<string, IReadOnlyList<string>>? _questStartScenes;
    private readonly Dictionary<string, SceneRun> _runs = new(FormKeyComparer.Instance);
    private readonly Dictionary<string, SceneRunReport> _reports = new(FormKeyComparer.Instance);
    private readonly Dictionary<string, SceneRun> _suspended = new(FormKeyComparer.Instance);
    private readonly HashSet<string> _dropped = new(FormKeyComparer.Instance);
    private readonly List<SceneEvent> _trace = new();
    private readonly SceneActionExecutor _actions;
    private readonly ScenePhaseRunner _phases;
    private readonly Queue<(string Scene, string? Phase)> _lineStarts = new();
    private readonly Queue<string> _tickQueue = new();
    private readonly Dictionary<string, double> _pendingRunSeconds = new(FormKeyComparer.Instance);
    private double _now;

    public bool HasPendingTick => _tickQueue.Count > 0;

    public SceneRuntime(
        Func<string, SceneDef?> define,
        ISceneWorld world,
        Action<string>? log = null,
        Func<string, IReadOnlyList<string>>? questStartScenes = null,
        SceneFragmentRunner? runFragment = null,
        Func<bool>? inScriptCall = null)
    {
        _define = define;
        _world = world;
        _log = log;
        _questStartScenes = questStartScenes;
        _actions = new SceneActionExecutor(world, scene => Start(scene), Emit, () => _now);
        _phases = new ScenePhaseRunner(_runs, _actions, world, runFragment, Emit, () => _now, inScriptCall);
    }

    internal event Action<string>? Admitted;

    internal void QuestBegan(string quest) => _phases.QuestBegan(quest);

    public bool SettleHeldEndings()
    {
        for (var pass = 0; pass < SettlePasses && _phases.RunDeferredEndings(); pass++) { }
        return !_phases.HoldsEndings;
    }

    public IReadOnlyList<SceneEvent> Trace => _trace;

    public IEnumerable<SceneEvent> TraceSince(double at) => _trace.Where(e => e.At >= at);

    public long TraceDropped { get; private set; }

    public double Now => _now;

    public bool IsPlaying(string scene) => _runs.ContainsKey(scene);

    public bool IsPaused(string scene) => _runs.TryGetValue(scene, out var run) && run.Paused;

    public ScenePauseReason PauseReasonsOf(string scene) => _runs.TryGetValue(scene, out var run) ? run.PauseReasons : ScenePauseReason.None;

    public bool IsParked(string scene) => _runs.TryGetValue(scene, out var run) && run.Parked;

    public int ParkedCount => _runs.Values.Count(run => run.Parked);

    public IReadOnlyCollection<string> ActiveScenes => _runs.Keys;

    public SceneRunReport? ReportOf(string scene) => _reports.GetValueOrDefault(scene);

    public string? QuestOf(string scene) => _define(scene)?.Quest;

    public int StartQuestScenes(string quest)
    {
        if (_questStartScenes is null) return 0;
        var started = 0;
        foreach (var scene in _questStartScenes(quest))
        {
            var result = Start(scene);
            if (result.Outcome == SceneStartOutcome.Started) started++;
            else if (result.Outcome == SceneStartOutcome.Refused) _log?.Invoke(result.Detail);
        }
        return started;
    }

    private bool ParentQuestBlocks(SceneDef def) =>
        !string.IsNullOrEmpty(def.Quest) && _world.IsQuestEnabledForScene(def.Quest) == false;

    public SceneStartResult Start(string scene, bool force = false)
    {
        if (_runs.ContainsKey(scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {scene} is already playing");
        if (_define(scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {shape}");
        if (ParentQuestBlocks(def)) return new(SceneStartOutcome.Refused, $"scene {scene} refused: parent quest {def.Quest} is not enabled or is stopping");
        var notes = new List<string>();
        if (def.Notes is { } warnings) notes.Add(warnings);
        if (force) notes.Add("ForceStart: conditions ignored");
        if (def.HostRefusal is { } host) notes.Add($"running without dialogue host ({host})");
        if (_suspended.Remove(scene)) _dropped.Add(scene);
        _reports[scene] = new SceneRunReport();
        _runs[scene] = new SceneRun(def, _reports[scene]);
        Admitted?.Invoke(scene);
        Emit(scene, -1, "start", notes.Count == 0 ? "queued" : $"queued ({string.Join("; ", notes)})");
        return new(SceneStartOutcome.Started, $"scene {scene} queued");
    }

    public void LineStartsScene(string scene, string? phase) => _lineStarts.Enqueue((scene, phase));

    private void StartFromLine(string scene, string? phase)
    {
        if (!_runs.TryGetValue(scene, out var run))
        {
            if (_define(scene) is { Refusal: null } next)
            {
                if (ParentQuestBlocks(next))
                {
                    _log?.Invoke($"scene {scene} refused: parent quest {next.Quest} is not enabled or is stopping");
                    return;
                }
                var actors = ActorsOf(scene).Where(actor => !FormKeyComparer.Instance.Equals(actor, PlayerRefKey)).ToArray();
                foreach (var other in _runs.Where(pair => !pair.Value.Hosted && ActorsOf(pair.Key).Intersect(actors, FormKeyComparer.Instance).Any()).Select(pair => pair.Key).ToArray())
                {
                    if (!_runs.TryGetValue(other, out var contender)) continue;
                    if (FormKeyComparer.Instance.Equals(contender.Def.Quest, next.Quest)) Stop(other);
                    else Discard(other, out _);
                }
            }
            var started = Start(scene);
            if (!_runs.TryGetValue(scene, out run))
            {
                _log?.Invoke(started.Detail);
                return;
            }
        }
        if (phase is null || run.Hosted) return;
        for (var index = 0; index < run.Def.Phases.Count; index++)
        {
            if (!string.Equals(run.Def.Phases[index].Name, phase, StringComparison.OrdinalIgnoreCase)) continue;
            run.Jump = index;
            Emit(scene, run.Phase, "line-jump", $"to phase {index} '{phase}'");
            if (run.Parked && !_phases.ShouldParkForAbsentActors(scene, run))
            {
                run.Parked = false;
                Emit(scene, index, "unparked", $"line-jump to phase {index} '{phase}'");
            }
            return;
        }
        Emit(scene, run.Phase, "line-jump-ignored", $"no phase named '{phase}'");
    }

    public SceneStartResult StartHosted(string scene, string? hostActor = null)
    {
        if (RunsItself(scene)) return Start(scene);
        if (_runs.ContainsKey(scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {scene} is already playing");
        if (_define(scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {shape}");
        if (ParentQuestBlocks(def)) return new(SceneStartOutcome.Refused, $"scene {scene} refused: parent quest {def.Quest} is not enabled or is stopping");
        if (def.ConditionRefusal is { } conditions && !def.PhaseConditionsOnly) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {conditions}");
        if (_suspended.Remove(scene)) _dropped.Add(scene);
        _reports[scene] = new SceneRunReport();
        var run = new SceneRun(def, _reports[scene]) { Hosted = true, HostActor = hostActor };
        _runs[scene] = run;
        Admitted?.Invoke(scene);
        Emit(scene, -1, "start", def.Notes is { } warnings ? $"queued (hosted by the dialogue menu; {warnings})" : "queued (hosted by the dialogue menu)");
        return new(SceneStartOutcome.Started, $"scene {scene} queued, hosted by the dialogue menu", run);
    }

    public bool IsHostDialogue(string scene, string? dialogueActor) =>
        _runs.TryGetValue(scene, out var run)
        && run.Hosted
        && !string.IsNullOrEmpty(dialogueActor)
        && !string.IsNullOrEmpty(run.HostActor)
        && FormKeyComparer.Instance.Equals(run.HostActor, dialogueActor);

    public bool RunsItself(string scene) => _define(scene) is { Refusal: null, HostRefusal: null, ConditionRefusal: null };

    public bool RunsAsTape(string scene) => _define(scene) is { Refusal: null, HostRefusal: null };

    public bool HostPhase(string scene, int phase, object? held = null) => phase >= 0 && Host(scene, phase, held);

    public bool HostEnd(string scene, object? held = null) => Host(scene, SceneRun.EndMove, held);

    public bool StopHosted(string scene, object? held = null) => HostedRun(scene, held) is { } run && (_phases.TryLeaveBehind(run) || Stop(scene));

    public bool DiscardHosted(string scene, object? held = null) => HostedRun(scene, held) is not null && Discard(scene, out _);

    private SceneRun? HostedRun(string scene, object? held) =>
        _runs.TryGetValue(scene, out var run) && run.Hosted && (held is null || ReferenceEquals(run, held)) ? run : null;

    public bool IsWalkAwayPhase(string scene, int phase) =>
        _define(scene) is { } def && phase >= 0 && phase < def.Phases.Count && def.Phases[phase].IsWalkAway;

    private bool Host(string scene, int move, object? held)
    {
        if (HostedRun(scene, held) is not { } run) return false;
        run.Moves.Enqueue(move);
        return true;
    }

    public IReadOnlyList<SceneRunState> Capture() => _runs.Where(pair => !pair.Value.Hosted).Select(pair => new SceneRunState(pair.Key, pair.Value.Phase, pair.Value.WalkAwayRequested && !pair.Value.WalkingAway)).ToArray();

    public IReadOnlyList<SceneRunState> InspectRuns() => _runs.Select(pair => new SceneRunState(pair.Key, pair.Value.Phase)).ToArray();

    public SceneStartResult Resume(SceneRunState state)
    {
        if (_dropped.Remove(state.Scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {state.Scene} ended while it was parked");
        if (state.Phase < 0)
        {
            _suspended.Remove(state.Scene);
            return Start(state.Scene, force: true);
        }
        if (_runs.ContainsKey(state.Scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {state.Scene} is already playing");
        if (_define(state.Scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {state.Scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {state.Scene} refused: {shape}");
        var betweenPasses = def.Repeats && state.Phase == def.Phases.Count;
        if (state.Phase >= def.Phases.Count && !betweenPasses) return new(SceneStartOutcome.Refused, $"scene {state.Scene} has no phase {state.Phase} in this plugin set");
        _suspended.Remove(state.Scene);
        _reports[state.Scene] = new SceneRunReport();
        var onWalkAway = !betweenPasses && def.Phases[state.Phase].IsWalkAway;
        var walkAwayDue = state.WalkAway && !betweenPasses && !onWalkAway;
        _runs[state.Scene] = new SceneRun(def, _reports[state.Scene]) { Phase = state.Phase, Resuming = !betweenPasses && !walkAwayDue, WalkingAway = onWalkAway, WalkAwayRequested = walkAwayDue };
        Emit(state.Scene, state.Phase, "resume", $"queued: the phase's actions start again, stages are not set again{(def.Notes is { } warnings ? $"; {warnings}" : "")}");
        return new(SceneStartOutcome.Started, $"scene {state.Scene} resume queued at phase {state.Phase}");
    }

    public bool Ready(SceneRunState state) =>
        state.Phase < 0 || _define(state.Scene) is not { } def
        || SceneActionExecutor.AfterLoad(def, state.Phase).All(action => !SceneActionExecutor.HasActorAlias(action.Alias) || _world.ResolveActor(def.Quest, action.Alias) is not null);

    public IReadOnlyList<string> ActorsOf(string scene) =>
        _define(scene) is { } def
            ? def.Actions.Where(action => SceneActionExecutor.HasActorAlias(action.Alias)).Select(action => _world.ResolveActor(def.Quest, action.Alias)).OfType<string>().Distinct().ToArray()
            : Array.Empty<string>();

    public string? SceneOf(string actor) =>
        _runs.Keys.FirstOrDefault(scene => ActorsOf(scene).Contains(actor, FormKeyComparer.Instance));

    public bool Pause(string scene, bool paused) => Pause(scene, ScenePauseReason.Script, paused);

    public bool Pause(string scene, ScenePauseReason reason, bool paused)
    {
        if (!_runs.TryGetValue(scene, out var run)) return false;
        if (reason == ScenePauseReason.None) return true;
        if (paused) run.PauseActorsDirty = true;
        var wasPaused = run.Paused;
        var nextReasons = paused ? (run.PauseReasons | reason) : (run.PauseReasons & ~reason);
        if (nextReasons == run.PauseReasons) return true;
        run.PauseReasons = nextReasons;
        var nowPaused = run.Paused;
        if (!wasPaused && nowPaused)
        {
            _actions.SetPaused(scene, run, paused: true);
            Emit(scene, run.Phase, "pause", reason.ToString());
        }
        else if (wasPaused && !nowPaused)
        {
            _actions.SetPaused(scene, run, paused: false);
            _actions.RestartRunningActions(scene, run, _phases.IsActionDone);
            Emit(scene, run.Phase, "unpause", reason.ToString());
        }
        else
        {
            Emit(scene, run.Phase, paused ? "pause-reason-added" : "pause-reason-cleared", $"{reason} (remaining={run.PauseReasons})");
        }
        return true;
    }

    public bool Stop(string scene) => Stop(scene, questStopped: false);

    public void QuestStopped(string quest, bool forLoad, bool rollingBack, SceneResumeQueue? resumes = null)
    {
        if (forLoad) return;
        var queued = resumes?.Retire(state => _define(state.Scene) is { } def && FormKeyComparer.Instance.Equals(def.Quest, quest))
            ?? Array.Empty<SceneRunState>();
        if (rollingBack)
        {
            DiscardQuestScenes(quest);
            return;
        }
        var unadmitted = queued.Where(state => !_dropped.Contains(state.Scene) && !_runs.ContainsKey(state.Scene) && !_suspended.ContainsKey(state.Scene)).ToArray();
        StopQuestScenes(quest);
        foreach (var state in unadmitted) EndUnadmitted(state);
    }

    private void EndUnadmitted(SceneRunState state)
    {
        if (_define(state.Scene) is not { Refusal: null } def) return;
        _reports[state.Scene] = new SceneRunReport { Stopped = true };
        _phases.Stopped(state.Scene, new SceneRun(def, _reports[state.Scene]) { Phase = state.Phase }, setEndStage: false);
    }

    public void StopQuestScenes(string quest)
    {
        foreach (var scene in ScenesOwnedBy(quest)) Stop(scene, questStopped: true);
    }

    private void DiscardQuestScenes(string quest)
    {
        _phases.DropDeferredEndings(quest);
        foreach (var scene in ScenesOwnedBy(quest))
            if (!Discard(scene, out _) && _suspended.Remove(scene)) _dropped.Add(scene);
    }

    private string[] ScenesOwnedBy(string quest) => _runs.Concat(_suspended)
        .Where(pair => FormKeyComparer.Instance.Equals(pair.Value.Def.Quest, quest))
        .Select(pair => pair.Key)
        .ToArray();

    private bool Stop(string scene, bool questStopped)
    {
        if (!_runs.Remove(scene, out var run))
        {
            if (!_suspended.Remove(scene, out run)) return false;
            _dropped.Add(scene);
        }
        run.Report.Stopped = true;
        _phases.Stopped(scene, run, setEndStage: !questStopped);
        return true;
    }

    public bool Suspend(string scene)
    {
        if (!Discard(scene, out var run)) return false;
        _suspended[scene] = run;
        _dropped.Remove(scene);
        return true;
    }

    public bool IsDropped(string scene) => _dropped.Contains(scene);

    public void StopAll()
    {
        _lineStarts.Clear();
        _phases.DropDeferredEndings();
        foreach (var scene in _runs.Keys.ToArray()) Discard(scene, out _);
        _suspended.Clear();
        _dropped.Clear();
    }

    private bool Discard(string scene, out SceneRun run)
    {
        if (!_runs.Remove(scene, out run!)) return false;
        run.Report.Stopped = true;
        _actions.ReleaseAll(scene, run, speech: true, stopRadio: true);
        run.Actions.Clear();
        run.Trailing.Clear();
        Emit(scene, run.Phase, "discard", "dropped without end handling");
        return true;
    }

    public void ForgetReports() => _reports.Clear();

    public int WakeParkedScenes() => WakeParked(null);

    public int NotifyActorLoaded(string actorOrAliasRef) =>
        string.IsNullOrWhiteSpace(actorOrAliasRef) ? 0 : WakeParked(actorOrAliasRef);

    private int WakeParked(string? actorOrAliasRef)
    {
        var woken = 0;
        foreach (var (scene, run) in _runs)
        {
            if (actorOrAliasRef is not null) run.PauseActorsDirty = true;
            if (!_phases.CanWake(scene, run, actorOrAliasRef)) continue;
            run.Parked = false;
            run.PauseActorsDirty = true;
            woken++;
            Emit(scene, run.Jump ?? 0, "unparked", actorOrAliasRef is null ? "live actor(s) available" : $"actor {actorOrAliasRef} loaded");
        }
        return woken;
    }

    public void Tick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return;
        _tickQueue.Clear();
        _pendingRunSeconds.Clear();
        _now += seconds;
        _phases.RunDeferredEndings();
        while (_lineStarts.TryDequeue(out var request)) StartFromLine(request.Scene, request.Phase);
        var count = _runs.Count;
        if (count == 0) return;
        var keys = ArrayPool<string>.Shared.Rent(count);
        try
        {
            _runs.Keys.CopyTo(keys, 0);
            for (var i = 0; i < count; i++) TickRun(keys[i], seconds);
        }
        finally { ArrayPool<string>.Shared.Return(keys, clearArray: true); }
    }

    public int TickBudgeted(double seconds, TimeSpan budget)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return 0;
        _now += seconds;
        _phases.RunDeferredEndings();
        while (_lineStarts.TryDequeue(out var request)) StartFromLine(request.Scene, request.Phase);
        if (_runs.Count == 0)
        {
            _tickQueue.Clear();
            _pendingRunSeconds.Clear();
            return 0;
        }
        foreach (var key in _runs.Keys)
            _pendingRunSeconds[key] = _pendingRunSeconds.GetValueOrDefault(key) + seconds;
        if (_pendingRunSeconds.Count > _runs.Count) PrunePendingRunSeconds();
        if (_tickQueue.Count == 0)
            foreach (var key in _runs.Keys) _tickQueue.Enqueue(key);
        bool timed = budget > TimeSpan.Zero;
        long start = timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        int ticked = 0;
        while (_tickQueue.Count > 0)
        {
            if (ticked > 0 && timed && System.Diagnostics.Stopwatch.GetElapsedTime(start) >= budget)
                break;
            var key = _tickQueue.Dequeue();
            if (!_runs.ContainsKey(key))
            {
                _pendingRunSeconds.Remove(key);
                continue;
            }
            double elapsed = _pendingRunSeconds.Remove(key, out var accumulated) ? accumulated : seconds;
            TickRun(key, elapsed);
            ticked++;
        }
        return ticked;
    }

    private void PrunePendingRunSeconds()
    {
        List<string>? stale = null;
        foreach (var key in _pendingRunSeconds.Keys)
            if (!_runs.ContainsKey(key))
                (stale ??= new List<string>()).Add(key);
        if (stale == null) return;
        for (int i = 0; i < stale.Count; i++) _pendingRunSeconds.Remove(stale[i]);
    }

    private void TickRun(string scene, double seconds)
    {
        if (!_runs.TryGetValue(scene, out var run)) return;
        if (ParentQuestBlocks(run.Def))
        {
            Stop(scene, questStopped: true);
            return;
        }
        if (run.Parked)
        {
            if (_now < run.NextWakeCheckAt) return;
            run.NextWakeCheckAt = _now + ParkedRecheckIntervalSeconds;
            if (!_phases.CanWake(scene, run, null)) return;
            run.Parked = false;
            Emit(scene, run.Jump ?? 0, "unparked", "live actor(s) available");
        }
        SyncLivePauseReasons(scene, run);
        if (run.Paused)
        {
            HoldClocks(run.Actions, seconds);
            HoldClocks(run.Trailing, seconds);
            TryAutoUnpause(scene, run);
            return;
        }
        _phases.Guarded(scene, run);
    }

    private List<string> FillActors(SceneRun run, bool refresh)
    {
        var list = run.ActorsScratch;
        if (!refresh) return list;
        run.PauseActorsDirty = false;
        list.Clear();
        var actions = run.Def.Actions;
        for (var i = 0; i < actions.Count; i++)
        {
            var alias = actions[i].Alias;
            if (!SceneActionExecutor.HasActorAlias(alias)) continue;
            if (_world.ResolveActor(run.Def.Quest, alias) is not { } actor) continue;
            var seen = false;
            for (var j = 0; j < list.Count; j++)
                if (FormKeyComparer.Instance.Equals(list[j], actor)) { seen = true; break; }
            if (!seen) list.Add(actor);
        }
        return list;
    }

    private bool? IsInNonHostDialogue(string scene, SceneRun run, List<string> actors)
    {
        if (!run.Hosted || string.IsNullOrEmpty(run.HostActor))
            return _world.IsSceneActorInPlayerDialogue(scene, actors);
        var others = run.NonHostActorsScratch;
        others.Clear();
        for (var i = 0; i < actors.Count; i++)
            if (!FormKeyComparer.Instance.Equals(actors[i], run.HostActor))
                others.Add(actors[i]);
        return others.Count == 0 ? false : _world.IsSceneActorInPlayerDialogue(scene, others);
    }

    private void SyncLivePauseReasons(string scene, SceneRun run)
    {
        if (_world.IsTimeFrozen == true && (run.PauseReasons & ScenePauseReason.Freeze) == 0)
            Pause(scene, ScenePauseReason.Freeze, true);
        var actors = FillActors(run, refresh: run.PauseActorsDirty || run.Paused);
        if (actors.Count == 0) return;
        if (IsInNonHostDialogue(scene, run, actors) == true && (run.PauseReasons & ScenePauseReason.Dialogue) == 0)
            Pause(scene, ScenePauseReason.Dialogue, true);
        if (_world.AreSceneActorsInCombat(scene, actors) == true && (run.PauseReasons & ScenePauseReason.Combat) == 0)
            Pause(scene, ScenePauseReason.Combat, true);
        if (_world.AreSceneActorsObservingCombat(scene, actors) == true && (run.PauseReasons & ScenePauseReason.ObserveCombat) == 0)
            Pause(scene, ScenePauseReason.ObserveCombat, true);
    }

    private void TryAutoUnpause(string scene, SceneRun run)
    {
        if ((run.PauseReasons & ScenePauseReason.Freeze) != 0
            && _world.IsTimeFrozen == false
            && (run.PauseReasons & (ScenePauseReason.Combat | ScenePauseReason.ObserveCombat | ScenePauseReason.Dialogue)) == 0)
        {
            Pause(scene, ScenePauseReason.Freeze, false);
            return;
        }
        var actors = FillActors(run, refresh: false);
        if ((run.PauseReasons & ScenePauseReason.Combat) != 0 && _world.AreSceneActorsInCombat(scene, actors) == false)
        {
            Pause(scene, ScenePauseReason.Combat, false);
            return;
        }
        if ((run.PauseReasons & ScenePauseReason.ObserveCombat) != 0 && _world.AreSceneActorsObservingCombat(scene, actors) == false)
        {
            Pause(scene, ScenePauseReason.ObserveCombat, false);
            return;
        }
        if ((run.PauseReasons & ScenePauseReason.Dialogue) != 0 && IsInNonHostDialogue(scene, run, actors) == false)
        {
            Pause(scene, ScenePauseReason.Dialogue, false);
        }
    }

    private static void HoldClocks(List<SceneActionState> actions, double seconds)
    {
        foreach (var action in actions)
        {
            action.EndsAt += seconds;
            action.MotionWaitSince += seconds;
            action.NextLineAt += seconds;
        }
    }

    private void Emit(string scene, int phase, string kind, string detail)
    {
        var line = new SceneEvent(_now, scene, phase, kind, detail);
        if (_trace.Count == TraceCapacity) { _trace.RemoveAt(0); TraceDropped++; }
        _trace.Add(line);
        _log?.Invoke(line.ToString());
    }
}
}
