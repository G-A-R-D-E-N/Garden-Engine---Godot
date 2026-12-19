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

    public void Clear()
    {
        _pending.Clear();
        _failed.Clear();
        Refusals = new List<string>();
    }

    public (int resumed, IReadOnlyList<string> newRefusals) Tick(double seconds, SceneRuntime runtime)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || _pending.Count == 0) return (0, Array.Empty<string>());
        var resumed = 0;
        var refusalStart = Refusals.Count;
        var refusals = new List<string>(Refusals);
        foreach (var entry in _pending.ToArray())
        {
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
    public const string PlayerRefKey = "000014:Fallout4.esm";
    public const string PlayerBaseKey = "000007:Fallout4.esm";

    private readonly Func<string, SceneDef?> _define;
    private readonly ISceneWorld _world;
    private readonly Action<string>? _log;
    private readonly Func<string, IReadOnlyList<string>>? _questStartScenes;
    private readonly Dictionary<string, SceneRun> _runs = new(FormKeyComparer.Instance);
    private readonly Dictionary<string, SceneRunReport> _reports = new(FormKeyComparer.Instance);
    private readonly List<SceneEvent> _trace = new();
    private readonly SceneActionExecutor _actions;
    private readonly ScenePhaseRunner _phases;
    private readonly Queue<(string Scene, string? Phase)> _lineStarts = new();
    private double _now;

    public SceneRuntime(
        Func<string, SceneDef?> define,
        ISceneWorld world,
        Action<string>? log = null,
        Func<string, IReadOnlyList<string>>? questStartScenes = null,
        SceneFragmentRunner? runFragment = null)
    {
        _define = define;
        _world = world;
        _log = log;
        _questStartScenes = questStartScenes;
        _actions = new SceneActionExecutor(world, scene => Start(scene), Emit, () => _now);
        _phases = new ScenePhaseRunner(_runs, _actions, world, runFragment, Emit, () => _now);
    }

    public IReadOnlyList<SceneEvent> Trace => _trace;

    public IEnumerable<SceneEvent> TraceSince(double at) => _trace.Where(e => e.At >= at);

    public long TraceDropped { get; private set; }

    public double Now => _now;

    public bool IsPlaying(string scene) => _runs.ContainsKey(scene);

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

    public SceneStartResult Start(string scene, bool force = false)
    {
        if (_runs.ContainsKey(scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {scene} is already playing");
        if (_define(scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {shape}");
        var notes = new List<string>();
        if (def.Notes is { } warnings) notes.Add(warnings);
        if (force) notes.Add("ForceStart: conditions ignored");
        else if (def.ConditionRefusal is { } conditions) notes.Add($"conditions defaulted ({conditions})");
        if (def.HostRefusal is { } host) notes.Add($"running without dialogue host ({host})");
        _reports[scene] = new SceneRunReport();
        _runs[scene] = new SceneRun(def, _reports[scene]);
        Emit(scene, -1, "start", notes.Count == 0 ? "queued" : $"queued ({string.Join("; ", notes)})");
        return new(SceneStartOutcome.Started, $"scene {scene} queued");
    }

    public void LineStartsScene(string scene, string? phase) => _lineStarts.Enqueue((scene, phase));

    private void StartFromLine(string scene, string? phase)
    {
        if (!_runs.TryGetValue(scene, out var run))
        {
            if (_define(scene) is { Refusal: null })
            {
                var actors = ActorsOf(scene).Where(actor => !FormKeyComparer.Instance.Equals(actor, PlayerRefKey)).ToArray();
                foreach (var other in _runs.Where(pair => !pair.Value.Hosted && ActorsOf(pair.Key).Intersect(actors, FormKeyComparer.Instance).Any()).Select(pair => pair.Key).ToArray())
                    Stop(other);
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

    public SceneStartResult StartHosted(string scene)
    {
        if (RunsItself(scene)) return Start(scene);
        if (_runs.ContainsKey(scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {scene} is already playing");
        if (_define(scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {shape}");
        if (def.ConditionRefusal is { } conditions && !def.PhaseConditionsOnly) return new(SceneStartOutcome.Refused, $"scene {scene} refused: {conditions}");
        _reports[scene] = new SceneRunReport();
        _runs[scene] = new SceneRun(def, _reports[scene]) { Hosted = true };
        Emit(scene, -1, "start", def.Notes is { } warnings ? $"queued (hosted by the dialogue menu; {warnings})" : "queued (hosted by the dialogue menu)");
        return new(SceneStartOutcome.Started, $"scene {scene} queued, hosted by the dialogue menu");
    }

    public bool RunsItself(string scene) => _define(scene) is { Refusal: null, HostRefusal: null, ConditionRefusal: null };

    public bool RunsAsTape(string scene) => _define(scene) is { Refusal: null, HostRefusal: null };

    public bool HostPhase(string scene, int phase) => phase >= 0 && Host(scene, phase);

    public bool HostEnd(string scene) => Host(scene, SceneRun.EndMove);

    public bool StopHosted(string scene) => _runs.TryGetValue(scene, out var run) && run.Hosted && Stop(scene);

    private bool Host(string scene, int move)
    {
        if (!_runs.TryGetValue(scene, out var run) || !run.Hosted) return false;
        run.Moves.Enqueue(move);
        return true;
    }

    public IReadOnlyList<SceneRunState> Capture() => _runs.Where(pair => !pair.Value.Hosted).Select(pair => new SceneRunState(pair.Key, pair.Value.Phase)).ToArray();

    public IReadOnlyList<SceneRunState> InspectRuns() => _runs.Select(pair => new SceneRunState(pair.Key, pair.Value.Phase)).ToArray();

    public SceneStartResult Resume(SceneRunState state)
    {
        if (state.Phase < 0) return Start(state.Scene, force: true);
        if (_runs.ContainsKey(state.Scene)) return new(SceneStartOutcome.AlreadyPlaying, $"scene {state.Scene} is already playing");
        if (_define(state.Scene) is not { } def) return new(SceneStartOutcome.Unknown, $"scene {state.Scene} is not a known scene record");
        if (def.Refusal is { } shape) return new(SceneStartOutcome.Refused, $"scene {state.Scene} refused: {shape}");
        if (state.Phase >= def.Phases.Count) return new(SceneStartOutcome.Refused, $"scene {state.Scene} has no phase {state.Phase} in this plugin set");
        _reports[state.Scene] = new SceneRunReport();
        _runs[state.Scene] = new SceneRun(def, _reports[state.Scene]) { Phase = state.Phase, Resuming = true };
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

    public bool Pause(string scene, bool paused)
    {
        if (!_runs.TryGetValue(scene, out var run)) return false;
        if (run.Paused == paused) return true;
        run.Paused = paused;
        Emit(scene, run.Phase, paused ? "pause" : "unpause", "");
        return true;
    }

    public bool Stop(string scene)
    {
        if (!_runs.TryGetValue(scene, out var run)) return false;
        _runs.Remove(scene);
        run.Report.Stopped = true;
        _actions.ReleaseAll(scene, run, speech: true);
        Emit(scene, run.Phase, "stop", "cancelled; end stage not set");
        return true;
    }

    public void StopAll()
    {
        _lineStarts.Clear();
        foreach (var scene in _runs.Keys.ToArray()) Stop(scene);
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
            if (!_phases.CanWake(scene, run, actorOrAliasRef)) continue;
            run.Parked = false;
            woken++;
            Emit(scene, run.Jump ?? 0, "unparked", actorOrAliasRef is null ? "live actor(s) available" : $"actor {actorOrAliasRef} loaded");
        }
        return woken;
    }

    public void Tick(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return;
        _now += seconds;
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

    private void TickRun(string scene, double seconds)
    {
        if (!_runs.TryGetValue(scene, out var run)) return;
        if (run.Parked)
        {
            if (_now < run.NextWakeCheckAt) return;
            run.NextWakeCheckAt = _now + ParkedRecheckIntervalSeconds;
            if (!_phases.CanWake(scene, run, null)) return;
            run.Parked = false;
            Emit(scene, run.Jump ?? 0, "unparked", "live actor(s) available");
        }
        if (run.Paused)
        {
            HoldClocks(run.Actions, seconds);
            HoldClocks(run.Trailing, seconds);
            return;
        }
        _phases.Guarded(scene, run);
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
