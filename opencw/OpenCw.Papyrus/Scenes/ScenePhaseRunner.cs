namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;

internal sealed class ScenePhaseRunner
{
    private const double PackagePickupSeconds = 2;
    private const double PackageWalkCapSeconds = 90;
    private static readonly Func<double?> NoComparison = () => null;

    private readonly Dictionary<string, SceneRun> runs;
    private readonly SceneActionExecutor actions;
    private readonly ISceneWorld world;
    private readonly SceneFragmentRunner? runFragment;
    private readonly Action<string, int, string, string> emit;
    private readonly Func<double> now;
    private readonly Predicate<SceneActionState> isDone;
    private readonly HashSet<ushort> reportedUnknown = new();
    private readonly Dictionary<string, Func<double?>> comparisons = new(StringComparer.Ordinal);
    private readonly Queue<(string Scene, SceneRun Run, bool StopsQuest)> endings = new();
    private readonly Dictionary<string, int> begun = new(FormKeyComparer.Instance);
    private readonly Func<bool>? inScriptCall;

    internal ScenePhaseRunner(
        Dictionary<string, SceneRun> runs,
        SceneActionExecutor actions,
        ISceneWorld world,
        SceneFragmentRunner? runFragment,
        Action<string, int, string, string> emit,
        Func<double> now,
        Func<bool>? inScriptCall)
    {
        this.inScriptCall = inScriptCall;
        this.runs = runs;
        this.actions = actions;
        this.world = world;
        this.runFragment = runFragment;
        this.emit = emit;
        this.now = now;
        isDone = Done;
    }

    internal void Guarded(string scene, SceneRun run)
    {
        run.Action = null;
        try { Advance(scene, run); }
        catch (SceneRunInterrupted) { return; }
        catch (Exception error)
        {
            run.Report.Failed = true;
            emit(scene, run.Phase, "failed", $"action={run.Action ?? "-"} {error.GetType().Name}: {error.Message}");
            actions.ReleaseAll(scene, run, speech: true, stopRadio: true);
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
        if (run.Trailing.Count > 0) run.Trailing.RemoveAll(isDone);
        RetryPendingPlayerDialogue(scene, run);
        RepeatLoopingLines(scene, run);
        if (!EnsurePhaseEntered(scene, run)) return;
        if (LeftBehind(run)) WalkAway(scene, run);
        bool hasHolds = false;
        bool? lastHolds = null;
        while (run.Phase < run.Def.Phases.Count && !EndedByLine(run))
        {
            hasHolds = true;
            if (!PhaseEnds(scene, run, out lastHolds)) break;
            hasHolds = false;
            CompleteCurrentPhase(scene, run);
        }
        if (run.Phase < run.Def.Phases.Count)
        {
            run.PassHadWait = true;
            ReportPhaseBlocked(scene, run, hasHolds ? lastHolds : CompletionHolds(scene, run));
        }
        else if (RepeatHolds(scene, run))
        {
            var current = now();
            if (run.Jump is null && current < run.RepeatHoldUntil) return;
            if (run.Jump is null && run.RepeatHoldUntil == 0 && HoldZeroTimeRepeat(scene, run, current)) return;
            Repeat(scene, run);
        }
        else Finish(scene, run);
    }

    private bool RepeatHolds(string scene, SceneRun run)
    {
        if (!run.Def.Repeats || run.WalkingAway || EndedByLine(run)) return false;
        if (run.Def.RepeatConditions is not { } conditions) return true;
        var outcome = Judge(run, conditions);
        if (outcome.Verdict == CtdaVerdict.Unevaluable && reportedUnknown.Add(outcome.FirstUnevaluableFunction))
            emit(scene, run.Phase, "condition-unknown", $"function {outcome.FirstUnevaluableFunction} has no value, so this scene does not repeat");
        return outcome.Verdict == CtdaVerdict.True;
    }

    private bool HoldZeroTimeRepeat(string scene, SceneRun run, double current)
    {
        if (run.PassHadWait || run.Report.Spoken != run.PassSpokenBefore)
            return false;
        run.RepeatHoldUntil = current + SceneActionExecutor.OffAirRadioLineSeconds;
        if (run.LastBlock != "repeat-hold")
        {
            run.LastBlock = "repeat-hold";
            emit(scene, run.Phase, "repeat-hold", $"zero-duration silent pass; holding repeat for {SceneActionExecutor.OffAirRadioLineSeconds:F2}s");
        }
        return true;
    }

    private void Repeat(string scene, SceneRun run)
    {
        foreach (var state in run.Actions) actions.Release(scene, run, state, speech: false);
        run.Actions.Clear();
        var jump = run.Jump;
        var from = jump ?? 0;
        run.Jump = null;
        var completed = run.Phase;
        run.Phase = -1;
        var first = PeekEligiblePhase(scene, run, from);
        if (first >= run.Def.Phases.Count || TrailingSpeakerNext(run, first))
        {
            run.Phase = completed;
            return;
        }

        if (jump is null) emit(scene, completed, "repeat", "");
        run.LastBlock = null;
        run.PassHadWait = false;
        run.PassSpokenBefore = run.Report.Spoken;
        run.RepeatHoldUntil = 0;
        run.Phase = Eligible(scene, run, from);
        if (run.Phase < run.Def.Phases.Count)
        {
            Enter(scene, run, jumped: jump is not null, from: from);
            if (!PhaseEnds(scene, run, out _))
                run.PassHadWait = true;
        }
    }

    internal bool TryLeaveBehind(SceneRun run)
    {
        if (!run.Def.CanWalkAway || run.Phase < 0 || !run.Def.Phases.Skip(run.Phase + 1).Any(phase => phase.IsWalkAway)) return false;
        if (Limit(run) is not { } limit || PartnerDistance(run) is not { } apart || apart <= limit) return false;
        run.Hosted = false;
        run.Moves.Clear();
        run.WalkAwayRequested = true;
        return true;
    }

    private bool LeftBehind(SceneRun run)
    {
        if (run.WalkingAway || !run.Def.CanWalkAway) return false;
        if (run.WalkAwayRequested) return true;
        if (Limit(run) is not { } limit || PartnerDistance(run) is not { } apart) return false;
        if (apart > limit) return run.PartnerWasNear;
        run.PartnerWasNear = true;
        return false;
    }

    private double? Limit(SceneRun run) => run.Def.DialogueDistance ?? world.MaxDialogueDistance;

    private double? PartnerDistance(SceneRun run)
    {
        double? nearest = null;
        foreach (var action in run.Def.Actions)
        {
            if (action.Kind != SceneActionKind.PlayerDialogue || world.ResolveActor(run.Def.Quest, action.Alias) is not { } actor) continue;
            if (world.Distance(SceneRuntime.PlayerRefKey, actor) is { } apart) nearest = nearest is { } best ? Math.Min(best, apart) : apart;
        }
        return nearest;
    }

    private void WalkAway(string scene, SceneRun run)
    {
        run.WalkingAway = true;
        run.Jump = null;
        run.LastBlock = null;
        emit(scene, run.Phase, "walk-away", "");
        var next = Eligible(scene, run, run.Phase + 1);
        run.Phase = next;
        foreach (var state in run.Actions.Where(s => s.Def.Kind == SceneActionKind.PlayerDialogue || s.Def.StartPhase > next || s.Def.EndPhase < next).ToArray())
        {
            actions.Release(scene, run, state, speech: true);
            run.Actions.Remove(state);
        }
        foreach (var state in run.Trailing) actions.Release(scene, run, state, speech: true);
        run.Trailing.Clear();
        if (next < run.Def.Phases.Count) Enter(scene, run, jumped: true);
    }

    private bool EnsurePhaseEntered(string scene, SceneRun run)
    {
        if (run.Resuming)
        {
            run.Resuming = false;
            emit(scene, run.Phase, "resumed", $"{run.Def.Phases.Count} phase(s)");
            Enter(scene, run, resumed: true);
            return true;
        }
        if (run.Phase >= 0) return true;
        if (ShouldParkForAbsentActors(scene, run))
        {
            run.Parked = true;
            run.NextWakeCheckAt = now() + SceneRuntime.ParkedRecheckIntervalSeconds;
            emit(scene, PeekEligiblePhase(scene, run, run.Jump ?? 0), "parked", "waiting for live actor(s)");
            return false;
        }
        if (run.Def.BeginStage is { } begin) SetStage(scene, run, begin, "begin stage");
        if (run.Def.Fragments?.OnBegin is { } beginFragment) RunFragment(scene, run, beginFragment.Script, beginFragment.Function, "begin");
        var first = run.Jump ?? 0;
        run.Jump = null;
        run.Phase = Eligible(scene, run, first);
        emit(scene, run.Phase, "begin", $"{run.Def.Phases.Count} phase(s), {run.Def.Actions.Count} action(s)");
        if (run.Phase < run.Def.Phases.Count) Enter(scene, run, jumped: first > 0, from: first);
        return true;
    }

    private void CompleteCurrentPhase(string scene, SceneRun run)
    {
        var phase = run.Def.Phases[run.Phase];
        emit(scene, run.Phase, "phase-complete", "");
        var jump = run.Jump;
        run.Jump = null;
        var next = jump ?? run.Phase + 1;
        ReleaseEndingActions(scene, run, phase, next);
        ReleaseCompletedActions(scene, run);
        if (phase.CompletionStage is { } completion) SetStage(scene, run, completion, "phase completion stage");
        RunPhaseFragments(scene, run, run.Phase, onEnd: true);
        run.Phase = Eligible(scene, run, next);
        run.LastBlock = null;
        if (jump is not null || run.Phase != next) ReleaseOutOfRangeActions(scene, run);
        if (run.Phase < run.Def.Phases.Count) Enter(scene, run, jumped: jump is not null, from: next);
    }

    private void ReleaseEndingActions(string scene, SceneRun run, ScenePhaseDef phase, int next)
    {
        var current = now();
        foreach (var state in run.Actions.Where(s => s.Def.EndPhase <= run.Phase || s.Def.EndPhase < next).ToArray())
        {
            if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage && current >= state.EndsAt)
                SetStage(scene, run, timerStage, "timer quest stage");
            var trails = !Done(state) && TalksOn(phase, state);
            actions.Release(scene, run, state, speech: !Done(state) && !trails);
            if (trails) run.Trailing.Add(state);
            run.Actions.Remove(state);
        }
    }

    private void ReleaseCompletedActions(string scene, SceneRun run)
    {
        foreach (var state in run.Actions.Where(s => !s.Def.IgnoreForCompletion && s.Def.Kind != SceneActionKind.Package && Done(s)).ToArray())
        {
            if (state.Def.Kind == SceneActionKind.Timer && state.Def.QuestStage is { } timerStage)
                SetStage(scene, run, timerStage, "timer quest stage");
            actions.Release(scene, run, state, speech: false);
            run.Actions.Remove(state);
        }
    }

    private void ReleaseOutOfRangeActions(string scene, SceneRun run)
    {
        foreach (var state in run.Actions.Where(s => s.Def.StartPhase > run.Phase || s.Def.EndPhase < run.Phase).ToArray())
        {
            actions.Release(scene, run, state, speech: false);
            run.Actions.Remove(state);
        }
    }

    private void ReportPhaseBlocked(string scene, SceneRun run, bool? completionHolds)
    {
        var kind = completionHolds is false ? SceneBlockKind.Conditions
            : NextSpeakerBusy(run) ? SceneBlockKind.Speaker
            : SceneBlockKind.Actions;
        var changed = kind == SceneBlockKind.Actions && RefreshBlockers(run);
        if (run.LastBlock is not null && kind == run.LastBlockKind && !changed) return;
        run.LastBlockKind = kind;
        var block = kind == SceneBlockKind.Conditions ? "completion conditions"
            : kind == SceneBlockKind.Speaker ? "next speaker is still talking"
            : string.Join("; ", run.Blockers.Select(entry => $"{entry.State.Def.Name} kind={entry.State.Def.Kind} endsAt={entry.EndsAt:F2}"));
        if (block != run.LastBlock) { run.LastBlock = block; emit(scene, run.Phase, "phase-blocked", block); }
    }

    private bool RefreshBlockers(SceneRun run)
    {
        var blockers = run.Blockers;
        var count = 0;
        var changed = false;
        foreach (var state in run.Actions)
        {
            if (!Blocks(run, state)) continue;
            if (count == blockers.Count) { blockers.Add((state, state.EndsAt)); changed = true; }
            else if (!ReferenceEquals(blockers[count].State, state) || blockers[count].EndsAt != state.EndsAt) { blockers[count] = (state, state.EndsAt); changed = true; }
            count++;
        }
        if (count < blockers.Count) { blockers.RemoveRange(count, blockers.Count - count); changed = true; }
        return changed;
    }

    private void RetryPendingPlayerDialogue(string scene, SceneRun run)
    {
        for (var i = 0; i < run.Actions.Count; i++)
        {
            var state = run.Actions[i];
            if (!state.AwaitingPrompt) continue;
            actions.RetryPlayerDialogue(scene, run, state);
            if (!IsCurrent(scene, run))
            {
                actions.Release(scene, run, state, speech: true);
                throw new SceneRunInterrupted();
            }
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

    internal bool IsActionDone(SceneActionState state) => Done(state);

    private bool Done(SceneActionState state) => state.SpeechCompletion?.Completed ?? (!state.AwaitingPrompt && now() >= state.EndsAt);

    private bool EndedByLine(SceneRun run) => EndsSceneNow(run.Actions) || EndsSceneNow(run.Trailing);

    private bool EndsSceneNow(List<SceneActionState> states)
    {
        foreach (var state in states)
            if ((state.EndsScene || state.SpeechCompletion?.EndsScene == true) && Done(state)) return true;
        return false;
    }

    private bool AnyBlocking(SceneRun run)
    {
        foreach (var state in run.Actions)
            if (Blocks(run, state)) return true;
        return false;
    }

    private bool PhaseEnds(string scene, SceneRun run, out bool? holds)
    {
        holds = CompletionHolds(scene, run);
        // Constraint: true Distance/Loaded/Live rows still wait for blocking actions; see docs/code-notes/scenes.md.
        var waitsForActions = holds is null || HasWorldRow(run.Def.Phases[run.Phase].CompletionConditions!);
        return !(waitsForActions && AnyBlocking(run)) && holds != false && !NextSpeakerBusy(run);
    }

    private bool NextSpeakerBusy(SceneRun run)
    {
        var phase = run.Def.Phases[run.Phase];
        var next = run.Jump ?? run.Phase + 1;
        if (TrailingSpeakerNext(run, next)) return true;
        foreach (var line in run.Actions)
            if (TalksOn(phase, line) && SpeaksNext(run, line, next)) return true;
        return false;
    }

    private bool TrailingSpeakerNext(SceneRun run, int next)
    {
        foreach (var line in run.Trailing)
            if (SpeaksNext(run, line, next)) return true;
        return false;
    }

    private bool SpeaksNext(SceneRun run, SceneActionState line, int next)
    {
        if (Done(line)) return false;
        var defs = run.Def.Actions;
        for (var i = 0; i < defs.Count; i++)
            if (defs[i].Kind == SceneActionKind.Dialogue && defs[i].StartPhase == next && defs[i].Alias == line.Def.Alias) return true;
        return false;
    }

    private bool? CompletionHolds(string scene, SceneRun run)
    {
        if (run.Def.Phases[run.Phase].CompletionConditions is not { } conditions) return null;
        var outcome = Judge(run, conditions);
        if (outcome.Verdict == CtdaVerdict.Unevaluable && reportedUnknown.Add(outcome.FirstUnevaluableFunction))
            emit(scene, run.Phase, "condition-unknown", $"function {outcome.FirstUnevaluableFunction} has no value, so this phase does not complete");
        return outcome.Verdict == CtdaVerdict.True;
    }

    private CtdaOutcome Judge(SceneRun run, IReadOnlyList<SceneCompletionCondition> conditions)
    {
        if (run.CompletionRules.Length != conditions.Count)
        {
            run.CompletionRules = new CtdaRule[conditions.Count];
            run.CompletionInputs = new CtdaInput[conditions.Count];
        }
        var rules = run.CompletionRules;
        var values = run.CompletionInputs;
        run.LiveRules.Clear();
        for (var i = 0; i < conditions.Count; i++)
            if (conditions[i].Live) run.LiveRules.Add(conditions[i].Rule);
        var live = run.LiveRules.Count > 0 ? world.ConditionInputs(run.Def.Key, run.LiveRules) : null;
        for (int i = 0, next = 0; i < conditions.Count; i++)
        {
            var rule = conditions[i].Rule;
            rules[i] = new CtdaRule(rule.FlagsByte, rule.ComparisonRaw, rule.Function, rule.RunOn, rule.Reference);
            values[i] = !conditions[i].Live ? CtdaEvaluator.Input(rules[i], ValueOf(run, conditions[i]), ComparisonOf(conditions[i].ComparisonGlobal))
                : live is { } inputs && next < inputs.Count ? inputs[next++] : CtdaEvaluator.Unknown;
        }
        return CtdaEvaluator.Evaluate(rules, values);
    }

    private Func<double?> ComparisonOf(string? global)
    {
        if (global is null) return NoComparison;
        if (!comparisons.TryGetValue(global, out var read)) comparisons[global] = read = Reading(global);
        return read;
    }

    private Func<double?> Reading(string global) => () => world.GlobalValue(global);

    private bool Starts(string scene, SceneRun run, ScenePhaseDef phase)
    {
        if (phase.StartConditions is not { } conditions) return true;
        var outcome = phase.StartRules is { } rules ? Judge(run, rules) : world.JudgeStartConditions(scene, conditions);
        if (outcome.Verdict != CtdaVerdict.Unevaluable) return outcome.Verdict == CtdaVerdict.True;
        if (reportedUnknown.Add(outcome.FirstUnevaluableFunction))
            emit(scene, phase.Index, "condition-unknown", $"function {outcome.FirstUnevaluableFunction} has no value, so this phase is skipped");
        return false;
    }

    private static bool HasWorldRow(IReadOnlyList<SceneCompletionCondition> conditions)
    {
        for (var i = 0; i < conditions.Count; i++)
            if (conditions[i].Distance is not null || conditions[i].Loaded || conditions[i].Live) return true;
        return false;
    }

    private double? ValueOf(SceneRun run, SceneCompletionCondition condition)
    {
        var (rule, quest, action, percent, distance, loaded, reference, unfillable, _, _) = condition;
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
            : Named(run.Def.Actions, action) is { } def ? def.StartPhase <= run.Phase : null;

    private static SceneActionDef? Named(IReadOnlyList<SceneActionDef> defs, string action)
    {
        for (var i = 0; i < defs.Count; i++)
            if (defs[i].Name == action) return defs[i];
        return null;
    }

    private double Percent(SceneRun run, string action, bool done) =>
        done ? 100
            : Playing(run, action) is { Length: > 0 } state
                ? Math.Clamp(1 - (state.EndsAt - now()) / state.Length, 0, 1) * 100
                : 0;

    private static SceneActionState? Playing(SceneRun run, string action)
    {
        foreach (var state in run.Actions)
            if (state.Def.Name == action) return state;
        foreach (var state in run.Trailing)
            if (state.Def.Name == action) return state;
        return null;
    }

    private static bool TalksOn(ScenePhaseDef phase, SceneActionState state)
    {
        if (state.Def.Kind is not (SceneActionKind.Dialogue or SceneActionKind.Radio) || phase.CompletionConditions is not { } conditions) return false;
        for (var i = 0; i < conditions.Count; i++)
            if (conditions[i].Percent && conditions[i].Action == state.Def.Name) return true;
        return false;
    }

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
        for (; phase < run.Def.Phases.Count; phase++)
        {
            var def = run.Def.Phases[phase];
            if (def.IsWalkAway != run.WalkingAway) continue;
            if (Starts(scene, run, def)) break;
            emit(scene, phase, "phase-skipped", "start conditions do not hold");
        }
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
        runs.Remove(scene);
        foreach (var state in run.Actions) actions.Release(scene, run, state, speech: false, stopRadio: true);
        foreach (var state in run.Trailing)
            if (state.Def.Kind == SceneActionKind.Radio) actions.Release(scene, run, state, speech: false, stopRadio: true);
        run.Actions.Clear();
        run.Trailing.Clear();
        RunEndHandling(scene, run, setEndStage: true);
        run.Report.Completed = true;
        emit(scene, run.Def.Phases.Count, "end", run.Report.ToString());
    }

    internal void Stopped(string scene, SceneRun run, bool setEndStage)
    {
        actions.ReleaseAll(scene, run, speech: true, stopRadio: true);
        run.Actions.Clear();
        run.Trailing.Clear();
        try { RunEndHandling(scene, run, setEndStage); }
        catch (Exception error) when (error is not OutOfMemoryException) { EndingFailed(scene, run, error); }
        emit(scene, run.Phase, "stop", "stopped");
    }

    private void EndingFailed(string scene, SceneRun run, Exception error)
    {
        run.Report.Failed = true;
        emit(scene, run.Phase, "failed", $"end handling {error.GetType().Name}: {error.Message}");
    }

    private void RunEndHandling(string scene, SceneRun run, bool setEndStage)
    {
        if (setEndStage && run.Def.EndStage is { } end) run.Report.EndStageSet = ApplyStage(scene, run, end, "end stage");
        if (inScriptCall?.Invoke() == true) endings.Enqueue((scene, run, setEndStage));
        else RunEndScript(scene, run, stopsQuest: true);
    }

    private void RunEndScript(string scene, SceneRun run, bool stopsQuest)
    {
        var runNumber = begun.GetValueOrDefault(run.Def.Quest);
        if (run.Def.Fragments?.OnEnd is { } endFragment) InvokeFragment(scene, run, endFragment.Script, endFragment.Function, "end");
        if (!stopsQuest || begun.GetValueOrDefault(run.Def.Quest) != runNumber || !run.Def.StopsQuestOnEnd || IsOffAirRadioScene(run)) return;
        emit(scene, run.Phase, "stop-quest", run.Def.Quest);
        world.StopQuest(run.Def.Quest);
    }

    internal bool RunDeferredEndings()
    {
        if (inScriptCall?.Invoke() == true) return false;
        for (var due = endings.Count; due > 0 && endings.TryDequeue(out var ending); due--)
        {
            try { RunEndScript(ending.Scene, ending.Run, ending.StopsQuest); }
            catch (Exception error) when (error is not OutOfMemoryException) { EndingFailed(ending.Scene, ending.Run, error); }
        }

        return endings.Count > 0;
    }

    internal void QuestBegan(string quest)
    {
        begun[quest] = begun.GetValueOrDefault(quest) + 1;
        for (var left = endings.Count; left > 0; left--)
        {
            var (scene, run, stopsQuest) = endings.Dequeue();
            endings.Enqueue((scene, run, stopsQuest && !FormKeyComparer.Instance.Equals(run.Def.Quest, quest)));
        }
    }

    internal bool HoldsEndings => endings.Count > 0;

    internal void DropDeferredEndings() => endings.Clear();

    internal void DropDeferredEndings(string quest)
    {
        for (var left = endings.Count; left > 0; left--)
        {
            var ending = endings.Dequeue();
            if (!FormKeyComparer.Instance.Equals(ending.Run.Def.Quest, quest)) endings.Enqueue(ending);
        }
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
        InvokeFragment(scene, run, script, function, kind);
        RequireCurrent(scene, run);
    }

    private void InvokeFragment(string scene, SceneRun run, string script, string function, string kind)
    {
        if (IsOffAirRadioScene(run))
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
    }

    private bool SetStage(string scene, SceneRun run, int stage, string what)
    {
        var applied = ApplyStage(scene, run, stage, what);
        RequireCurrent(scene, run);
        return applied;
    }

    private bool ApplyStage(string scene, SceneRun run, int stage, string what)
    {
        if (IsOffAirRadioScene(run))
        {
            emit(scene, run.Phase, "stage-skipped", $"{what} quest={run.Def.Quest} stage={stage} radio station {run.Def.Quest} is not tuned");
            return false;
        }
        var applied = world.SetStage(run.Def.Quest, stage);
        emit(scene, run.Phase, "stage", $"{what} quest={run.Def.Quest} stage={stage} applied={applied}");
        return applied;
    }

    private static bool HasBeginEffects(SceneRun run) =>
        run.Def.BeginStage is not null || run.Def.Fragments?.OnBegin is not null;

    private bool IsOffAirRadioScene(SceneRun run)
    {
        if (world.IsUntunedRadioQuest(run.Def.Quest)) return true;
        return HasRadioAction(run) && !world.IsRadioQuestTuned(run.Def.Quest);
    }

    private static bool HasRadioAction(SceneRun run)
    {
        var defs = run.Def.Actions;
        for (var i = 0; i < defs.Count; i++)
            if (defs[i].Kind == SceneActionKind.Radio) return true;
        return false;
    }

    private bool HasEntryFragment(SceneRun run, int phase) =>
        runFragment is not null
        && run.Def.Fragments is { } fragments
        && !IsOffAirRadioScene(run)
        && (fragments.OnBegin is not null
            || fragments.Phases.Any(fragment => fragment.PhaseIndex == phase && !fragment.OnEnd));

    private bool PhaseRequiresAbsentActors(SceneRun run, int from, int phase)
    {
        var hasActorAction = false;
        foreach (var action in EntryActionsFor(run, from, phase))
        {
            if (!IsActorBearing(action)) continue;
            hasActorAction = true;
            if (world.ResolveActor(run.Def.Quest, action.Alias) is not null) return false;
        }
        return hasActorAction;
    }

    internal bool ShouldParkForAbsentActors(string scene, SceneRun run)
    {
        if (run.Hosted || run.Resuming || run.Phase >= 0) return false;
        var from = run.Jump ?? 0;
        var phase = PeekEligiblePhase(scene, run, from);
        if (phase < 0 || phase >= run.Def.Phases.Count) return false;
        if (HasEntryFragment(run, phase)) return false;
        if (HasBeginEffects(run))
            for (var skipped = from; skipped < phase; skipped++)
                if (!PhaseRequiresAbsentActors(run, from, skipped)) return false;
        return PhaseRequiresAbsentActors(run, from, phase);
    }

    private bool PhaseHasMatchingLiveActor(SceneRun run, int from, int phase, string? actorOrAliasRef, out bool hasActorAction)
    {
        hasActorAction = false;
        foreach (var action in EntryActionsFor(run, from, phase))
        {
            if (!IsActorBearing(action)) continue;
            hasActorAction = true;
            var resolved = world.ResolveActor(run.Def.Quest, action.Alias);
            if (resolved is null) continue;
            if (actorOrAliasRef is null || FormKeyComparer.Instance.Equals(resolved, actorOrAliasRef))
                return true;
        }
        return false;
    }

    internal bool CanWake(string scene, SceneRun run, string? actorOrAliasRef)
    {
        if (!run.Parked) return false;
        var from = run.Jump ?? 0;
        var phase = PeekEligiblePhase(scene, run, from);
        if (phase < 0 || phase >= run.Def.Phases.Count) return true;
        if (HasEntryFragment(run, phase)) return true;
        if (HasBeginEffects(run))
            for (var skipped = from; skipped < phase; skipped++)
                if (PhaseHasMatchingLiveActor(run, from, skipped, actorOrAliasRef, out var skippedActors) || !skippedActors)
                    return true;
        return PhaseHasMatchingLiveActor(run, from, phase, actorOrAliasRef, out var hasActorAction) || !hasActorAction;
    }

    private int PeekEligiblePhase(string scene, SceneRun run, int phase)
    {
        while (phase < run.Def.Phases.Count && (run.Def.Phases[phase].IsWalkAway != run.WalkingAway || !Starts(scene, run, run.Def.Phases[phase])))
            phase++;
        return phase;
    }

    private static IEnumerable<SceneActionDef> EntryActionsFor(SceneRun run, int from, int phase) =>
        from > 0
            ? SceneActionExecutor.Resumed(run.Def, phase)
            : run.Def.Actions.Where(action => action.StartPhase == phase
                || (action.StartPhase >= from && action.StartPhase < phase && action.EndPhase >= phase));

    private static bool IsActorBearing(SceneActionDef action) =>
        action.Kind is SceneActionKind.Dialogue or SceneActionKind.Package or SceneActionKind.PlayerDialogue
        && SceneActionExecutor.HasActorAlias(action.Alias);
}
}
