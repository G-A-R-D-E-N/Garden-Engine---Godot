namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;

internal sealed class ScenePhaseRunner(
    Dictionary<string, SceneRun> runs,
    SceneActionExecutor actions,
    ISceneWorld world,
    SceneFragmentRunner? runFragment,
    Action<string, int, string, string> emit,
    Func<double> now)
{
    private const double PackagePickupSeconds = 2;
    private const double PackageWalkCapSeconds = 90;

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
        if (EndedByLine(run))
        {
            Finish(scene, run);
            return;
        }
        run.Trailing.RemoveAll(Done);
        RepeatLoopingLines(scene, run);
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
            var first = run.Jump ?? 0;
            run.Jump = null;
            run.Phase = Eligible(scene, run, first);
            emit(scene, run.Phase, "begin", $"{run.Def.Phases.Count} phase(s), {run.Def.Actions.Count} action(s)");
            if (run.Phase < run.Def.Phases.Count) Enter(scene, run, jumped: first > 0, from: first);
        }
        while (run.Phase < run.Def.Phases.Count && !EndedByLine(run) && PhaseEnds(run))
        {
            var phase = run.Def.Phases[run.Phase];
            emit(scene, run.Phase, "phase-complete", "");
            var current = now();
            var jump = run.Jump;
            run.Jump = null;
            var next = jump ?? run.Phase + 1;
            foreach (var state in run.Actions.Where(s => s.Def.EndPhase <= run.Phase || s.Def.EndPhase < next).ToArray())
            {
                if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage && current >= state.EndsAt)
                    SetStage(scene, run, timerStage, "timer quest stage");
                var trails = !Done(state) && TalksOn(phase, state);
                actions.Release(scene, run, state, speech: !Done(state) && !trails);
                if (trails) run.Trailing.Add(state);
                run.Actions.Remove(state);
            }
            foreach (var state in run.Actions.Where(s => !s.Def.IgnoreForCompletion && s.Def.Kind != SceneActionKind.Package && Done(s)).ToArray())
            {
                if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage)
                    SetStage(scene, run, timerStage, "timer quest stage");
                actions.Release(scene, run, state, speech: false);
                run.Actions.Remove(state);
            }
            if (phase.CompletionStage is { } completion) SetStage(scene, run, completion, "phase completion stage");
            RunPhaseFragments(scene, run, run.Phase, onEnd: true);
            run.Phase = Eligible(scene, run, next);
            run.LastBlock = null;
            if (jump is not null || run.Phase != next)
                foreach (var state in run.Actions.Where(s => s.Def.StartPhase > run.Phase || s.Def.EndPhase < run.Phase).ToArray())
                {
                    actions.Release(scene, run, state, speech: false);
                    run.Actions.Remove(state);
                }
            if (run.Phase < run.Def.Phases.Count) Enter(scene, run, jumped: jump is not null, from: next);
        }
        if (run.Phase >= run.Def.Phases.Count) Finish(scene, run);
        else
        {
            var pending = CompletionHolds(run) is false ? new[] { "completion conditions" }
                : NextSpeakerBusy(run) ? new[] { "next speaker is still talking" }
                : run.Actions.Where(state => Blocks(run, state)).Select(state => $"{state.Def.Name} kind={state.Def.Kind} endsAt={state.EndsAt:F2}");
            var block = string.Join("; ", pending);
            if (block != run.LastBlock) { run.LastBlock = block; emit(scene, run.Phase, "phase-blocked", block); }
        }
    }

    private void RepeatLoopingLines(string scene, SceneRun run)
    {
        for (var i = 0; i < run.Actions.Count; i++)
        {
            var state = run.Actions[i];
            if (state.Def.Loop is not { } loop || !Done(state)) continue;
            if (state.NextLineAt is null) state.NextLineAt = now() + loop.Min + (loop.Max - loop.Min) * Random.Shared.NextDouble();
            else if (now() >= state.NextLineAt)
            {
                var next = actions.Begin(scene, run, state.Def);
                if (!IsCurrent(scene, run))
                {
                    actions.Release(scene, run, next, speech: true);
                    throw new SceneRunInterrupted();
                }
                run.Actions[i] = next;
                run.Action = null;
            }
        }
    }

    private bool Done(SceneActionState state) => state.SpeechCompletion?.Completed ?? now() >= state.EndsAt;

    private bool EndedByLine(SceneRun run) =>
        run.Actions.Concat(run.Trailing).Any(state => (state.EndsScene || state.SpeechCompletion?.EndsScene == true) && Done(state));

    private bool PhaseEnds(SceneRun run)
    {
        var holds = CompletionHolds(run);
        // Constraint: true Distance/Loaded/Live rows still wait for blocking actions; see docs/code-notes/scenes.md.
        var waitsForActions = holds is null || run.Def.Phases[run.Phase].CompletionConditions!.Any(condition => condition.Distance is not null || condition.Loaded || condition.Live);
        return !(waitsForActions && run.Actions.Any(state => Blocks(run, state))) && holds != false && !NextSpeakerBusy(run);
    }

    private bool NextSpeakerBusy(SceneRun run)
    {
        var phase = run.Def.Phases[run.Phase];
        var next = run.Jump ?? run.Phase + 1;
        return run.Trailing.Concat(run.Actions.Where(state => TalksOn(phase, state))).Any(line => !Done(line)
            && run.Def.Actions.Any(def => def.Kind == SceneActionKind.Dialogue && def.StartPhase == next && def.Alias == line.Def.Alias));
    }

    private bool? CompletionHolds(SceneRun run)
    {
        if (run.Def.Phases[run.Phase].CompletionConditions is not { } conditions) return null;
        var rules = new CtdaRule[conditions.Count];
        var values = new CtdaInput[conditions.Count];
        var live = conditions.Any(condition => condition.Live)
            ? world.ConditionInputs(run.Def.Key, conditions.Where(condition => condition.Live).Select(condition => condition.Rule).ToList())
            : null;
        for (int i = 0, next = 0; i < conditions.Count; i++)
        {
            var rule = conditions[i].Rule;
            rules[i] = new CtdaRule(rule.FlagsByte, rule.ComparisonRaw, rule.Function, rule.RunOn, rule.Reference);
            values[i] = !conditions[i].Live ? CtdaEvaluator.Input(rules[i], ValueOf(run, conditions[i]), () => null)
                : live is { } inputs && next < inputs.Count ? inputs[next++] : CtdaEvaluator.Unknown;
        }
        return CtdaEvaluator.Evaluate(rules, values).Verdict switch { CtdaVerdict.True => true, CtdaVerdict.False => false, _ => null };
    }

    private double? ValueOf(SceneRun run, SceneCompletionCondition condition)
    {
        var (rule, quest, action, percent, distance, loaded, reference, unfillable, _) = condition;
        if (distance is { } ends)
            return KeyOf(run, ends.From) is { } from && KeyOf(run, ends.To) is { } to ? world.Distance(from, to) : null;
        var done = loaded ? KeyOf(run, (reference, rule.Unknown3)) is { } subject ? world.Is3DLoaded(subject) : unfillable ? (bool?)null : false
            : action is not null ? ActionComplete(run, action) : world.StageDone(quest!, rule.Param2);
        return done is not { } holds ? null : percent ? Percent(run, action!, holds) : holds ? 1 : 0;
    }

    private string? KeyOf(SceneRun run, (string? Key, int Alias) end) => end.Key ?? world.ResolveReference(run.Def.Quest, end.Alias);

    private bool? ActionComplete(SceneRun run, string action) =>
        Playing(run, action) is { } state
            ? Done(state)
            : run.Def.Actions.FirstOrDefault(def => def.Name == action) is { } def ? def.StartPhase <= run.Phase : null;

    private double Percent(SceneRun run, string action, bool done) =>
        done ? 100
            : Playing(run, action) is { Length: > 0 } state
                ? Math.Clamp(1 - (state.EndsAt - now()) / state.Length, 0, 1) * 100
                : 0;

    private static SceneActionState? Playing(SceneRun run, string action) =>
        run.Actions.Concat(run.Trailing).FirstOrDefault(state => state.Def.Name == action);

    private static bool TalksOn(ScenePhaseDef phase, SceneActionState state) =>
        state.Def.Kind is SceneActionKind.Dialogue or SceneActionKind.Radio
        && phase.CompletionConditions?.Any(condition => condition.Percent && condition.Action == state.Def.Name) == true;

    private bool Blocks(SceneRun run, SceneActionState state) =>
        state.Def.Kind == SceneActionKind.Package
            ? StillWalking(run, state)
            : (!state.Def.IgnoreForCompletion || state.Def.Kind == SceneActionKind.PlayerDialogue)
                && (state.Def.EndPhase <= run.Phase || state.Def.Kind == SceneActionKind.StartScene)
                && !Done(state);

    private bool StillWalking(SceneRun run, SceneActionState state)
    {
        if (state.Def.IgnoreForCompletion || !state.PackageActive || run.Phase < state.Def.EndPhase) return false;
        var motion = world.MotionOf(state.PackageInvocation);
        if (motion == PackageMotion.Settled || motion == PackageMotion.NotStarted && state.Moved) return false;
        state.Moved |= motion != PackageMotion.NotStarted;
        if (motion == PackageMotion.HeldForPlayer)
        {
            state.MotionWaitSince = null;
            return true;
        }
        state.MotionWaitSince ??= now();
        return now() - state.MotionWaitSince < (motion == PackageMotion.Moving ? PackageWalkCapSeconds : PackagePickupSeconds);
    }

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

    private int Eligible(string scene, SceneRun run, int phase)
    {
        while (phase < run.Def.Phases.Count && run.Def.Phases[phase].StartConditions is { } conditions && !world.StartConditionsHold(scene, conditions))
            emit(scene, phase++, "phase-skipped", "start conditions do not hold");
        return phase;
    }

    private void Enter(string scene, SceneRun run, bool resumed = false, bool jumped = false, int? from = null)
    {
        var phase = run.Def.Phases[run.Phase];
        emit(scene, run.Phase, "phase-start", phase.Name);
        if (!resumed && phase.StartStage is { } start) SetStage(scene, run, start, "phase start stage");
        if (!resumed) RunPhaseFragments(scene, run, run.Phase, onEnd: false);
        var starting = resumed ? SceneActionExecutor.AfterLoad(run.Def, run.Phase)
            : jumped ? SceneActionExecutor.Resumed(run.Def, run.Phase).Where(action => run.Actions.All(state => state.Def != action))
            : run.Def.Actions.Where(action => action.StartPhase == run.Phase
                || action.StartPhase >= from && action.StartPhase < run.Phase && action.EndPhase >= run.Phase);
        foreach (var def in starting)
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
        if (world.IsUntunedRadioQuest(run.Def.Quest))
        {
            emit(scene, run.Phase, "fragment-skipped", $"{kind} {script}.{function} radio station {run.Def.Quest} is not tuned");
            return;
        }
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
