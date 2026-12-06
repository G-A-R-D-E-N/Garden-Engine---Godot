namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class ScenePhaseRunner(
    Dictionary<string, SceneRun> runs,
    SceneActionExecutor actions,
    ISceneWorld world,
    SceneFragmentRunner? runFragment,
    Action<string, int, string, string> emit,
    Func<double> now)
{
    internal void Guarded(string scene, SceneRun run)
    {
        run.Action = null;
        try { Advance(scene, run); }
        catch (SceneRunInterrupted) { return; }
        catch (Exception error)
        {
            run.Report.Failed = true;
            emit(scene, run.Phase, "failed", $"action={run.Action ?? "-"} {error.GetType().Name}: {error.Message}");
            actions.ReleaseAll(scene, run, speech: true);
            if (IsCurrent(scene, run)) runs.Remove(scene);
        }
    }

    private bool IsCurrent(string scene, SceneRun run) => runs.TryGetValue(scene, out var current) && ReferenceEquals(current, run);

    private void RequireCurrent(string scene, SceneRun run)
    {
        if (!IsCurrent(scene, run)) throw new SceneRunInterrupted();
    }

    private void Advance(string scene, SceneRun run)
    {
        if (run.Hosted)
        {
            AdvanceHosted(scene, run);
            return;
        }
        if (run.Resuming)
        {
            run.Resuming = false;
            emit(scene, run.Phase, "resumed", $"{run.Def.Phases.Count} phase(s)");
            Enter(scene, run, resumed: true);
        }
        else if (run.Phase < 0)
        {
            if (run.Def.BeginStage is { } begin) SetStage(scene, run, begin, "begin stage");
            if (run.Def.Fragments?.OnBegin is { } beginFragment) RunFragment(scene, run, beginFragment.Script, beginFragment.Function, "begin");
            run.Phase = 0;
            emit(scene, 0, "begin", $"{run.Def.Phases.Count} phase(s), {run.Def.Actions.Count} action(s)");
            if (run.Def.Phases.Count > 0) Enter(scene, run);
        }
        while (run.Phase < run.Def.Phases.Count && run.Actions.All(state => state.Def.IgnoreForCompletion || Done(state)))
        {
            var phase = run.Def.Phases[run.Phase];
            emit(scene, run.Phase, "phase-complete", "");
            var current = now();
            foreach (var state in run.Actions.Where(s => s.Def.EndPhase <= run.Phase).ToArray())
            {
                if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage && current >= state.EndsAt)
                    SetStage(scene, run, timerStage, "timer quest stage");
                actions.Release(scene, run, state, speech: !Done(state));
                run.Actions.Remove(state);
            }
            foreach (var state in run.Actions.Where(s => !s.Def.IgnoreForCompletion && Done(s)).ToArray())
            {
                if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage)
                    SetStage(scene, run, timerStage, "timer quest stage");
                actions.Release(scene, run, state, speech: false);
                run.Actions.Remove(state);
            }
            if (phase.CompletionStage is { } completion) SetStage(scene, run, completion, "phase completion stage");
            RunPhaseFragments(scene, run, run.Phase, onEnd: true);
            run.Phase++;
            run.LastBlock = null;
            if (run.Phase < run.Def.Phases.Count) Enter(scene, run);
        }
        if (run.Phase >= run.Def.Phases.Count) Finish(scene, run);
        else
        {
            var pending = run.Actions.Where(state => !state.Def.IgnoreForCompletion && !Done(state))
                .Select(state => $"{state.Def.Name} kind={state.Def.Kind} endsAt={state.EndsAt:F2}");
            var block = string.Join("; ", pending);
            if (block != run.LastBlock) { run.LastBlock = block; emit(scene, run.Phase, "phase-blocked", block); }
        }
    }

    private bool Done(SceneActionState state) => state.SpeechCompletion?.Completed ?? now() >= state.EndsAt;

    private void AdvanceHosted(string scene, SceneRun run)
    {
        if (!run.Began)
        {
            run.Began = true;
            if (run.Def.BeginStage is { } begin) SetStage(scene, run, begin, "begin stage");
            if (run.Def.Fragments?.OnBegin is { } beginFragment) RunFragment(scene, run, beginFragment.Script, beginFragment.Function, "begin");
            emit(scene, -1, "begin", $"hosted, {run.Def.Phases.Count} phase(s), {run.Def.Actions.Count} action(s)");
        }
        while (run.Moves.TryDequeue(out var move))
        {
            if (move == SceneRun.EndMove)
            {
                LeavePhase(scene, run);
                Finish(scene, run);
                return;
            }
            if (move != run.Phase) EnterHosted(scene, run, move);
        }
    }

    private void LeavePhase(string scene, SceneRun run)
    {
        if (run.Phase >= 0)
        {
            if (run.Def.Phases[run.Phase].CompletionStage is { } completion) SetStage(scene, run, completion, "phase completion stage");
            RunPhaseFragments(scene, run, run.Phase, onEnd: true);
        }
    }

    private void EnterHosted(string scene, SceneRun run, int phase)
    {
        if (phase < 0 || phase >= run.Def.Phases.Count)
        {
            emit(scene, run.Phase, "host-phase-ignored", $"phase {phase} is not in the scene");
            return;
        }
        LeavePhase(scene, run);
        foreach (var state in run.Actions.Where(s => s.Def.StartPhase > phase || s.Def.EndPhase < phase).ToArray())
        {
            actions.Release(scene, run, state, speech: false);
            run.Actions.Remove(state);
        }
        run.Phase = phase;
        var def = run.Def.Phases[phase];
        emit(scene, phase, "phase-start", def.Name);
        if (def.StartStage is { } start) SetStage(scene, run, start, "phase start stage");
        RunPhaseFragments(scene, run, phase, onEnd: false);
        foreach (var action in SceneActionExecutor.Resumed(run.Def, phase))
        {
            if (action.Kind != SceneActionKind.Package && action.Kind != SceneActionKind.StartScene)
                emit(scene, phase, "host-action", $"{action.Name} is presented by the dialogue menu");
            else if (run.Actions.All(s => s.Def != action))
            {
                AddAction(scene, run, action);
                run.Action = null;
            }
        }
    }

    private void Enter(string scene, SceneRun run, bool resumed = false)
    {
        var phase = run.Def.Phases[run.Phase];
        emit(scene, run.Phase, "phase-start", phase.Name);
        if (!resumed && phase.StartStage is { } start) SetStage(scene, run, start, "phase start stage");
        if (!resumed) RunPhaseFragments(scene, run, run.Phase, onEnd: false);
        foreach (var def in resumed ? SceneActionExecutor.Resumed(run.Def, run.Phase) : run.Def.Actions.Where(action => action.StartPhase == run.Phase))
        {
            AddAction(scene, run, def);
            run.Action = null;
        }
    }

    private void AddAction(string scene, SceneRun run, SceneActionDef def)
    {
        var state = actions.Begin(scene, run, def);
        if (!IsCurrent(scene, run))
        {
            actions.Release(scene, run, state, speech: true);
            throw new SceneRunInterrupted();
        }
        run.Actions.Add(state);
    }

    private void Finish(string scene, SceneRun run)
    {
        foreach (var state in run.Actions) actions.Release(scene, run, state, speech: false);
        if (run.Def.EndStage is { } end) run.Report.EndStageSet = SetStage(scene, run, end, "end stage");
        if (run.Def.Fragments?.OnEnd is { } endFragment) RunFragment(scene, run, endFragment.Script, endFragment.Function, "end");
        run.Report.Completed = true;
        runs.Remove(scene);
        emit(scene, run.Def.Phases.Count, "end", run.Report.ToString());
    }

    private void RunPhaseFragments(string scene, SceneRun run, int phase, bool onEnd)
    {
        if (run.Def.Fragments is not { Phases.Count: > 0 } fragments) return;
        foreach (var fragment in fragments.Phases)
            if (fragment.PhaseIndex == phase && fragment.OnEnd == onEnd)
                RunFragment(scene, run, fragment.Script, fragment.Function, onEnd ? "phase-end" : "phase-begin");
    }

    private void RunFragment(string scene, SceneRun run, string script, string function, string kind)
    {
        if (runFragment is null || run.Def.Fragments is not { } fragments) return;
        try
        {
            var (completed, detail) = runFragment(scene, run.Def.Quest, fragments, script, function);
            emit(scene, run.Phase, completed ? "fragment" : "fragment-failed", $"{kind} {script}.{function} {detail}".TrimEnd());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            emit(scene, run.Phase, "fragment-failed", $"{kind} {script}.{function} threw {error.GetType().Name}: {error.Message}");
        }
        RequireCurrent(scene, run);
    }

    private bool SetStage(string scene, SceneRun run, int stage, string what)
    {
        var applied = world.SetStage(run.Def.Quest, stage);
        RequireCurrent(scene, run);
        emit(scene, run.Phase, "stage", $"{what} quest={run.Def.Quest} stage={stage} applied={applied}");
        return applied;
    }
}
}
