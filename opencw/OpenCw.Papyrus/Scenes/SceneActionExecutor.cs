namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class SceneActionExecutor
{
    internal const int PlayerAliasId = -2;

    internal const double OffAirRadioLineSeconds = 1.0;

    private readonly ISceneWorld _world;
    private readonly Func<string, SceneStartResult> _startScene;
    private readonly Action<string, int, string, string> _emit;
    private readonly Func<double> _now;

    internal SceneActionExecutor(
        ISceneWorld world,
        Func<string, SceneStartResult> startScene,
        Action<string, int, string, string> emit,
        Func<double> now)
    {
        _world = world;
        _startScene = startScene;
        _emit = emit;
        _now = now;
    }

    internal static bool HasActorAlias(int alias) => alias >= 0 || alias == PlayerAliasId;

    internal static IEnumerable<SceneActionDef> Resumed(SceneDef def, int phase) =>
        def.Actions.Where(action => action.StartPhase == phase || action.Kind == SceneActionKind.Package && action.StartPhase < phase && action.EndPhase >= phase);

    internal static IEnumerable<SceneActionDef> AfterLoad(SceneDef def, int phase) =>
        Resumed(def, phase).Union(def.Actions.Where(action => action.StartPhase < phase && action.EndPhase >= phase
            && action.Kind != SceneActionKind.StartScene
            && (!action.IgnoreForCompletion || action.Kind == SceneActionKind.PlayerDialogue)));

    internal SceneActionState Begin(string scene, SceneRun run, SceneActionDef def)
    {
        run.Action = def.Name;
        var actor = HasActorAlias(def.Alias) ? _world.ResolveActor(run.Def.Quest, def.Alias) : null;
        var current = _now();
        var state = new SceneActionState(def, actor) { EndsAt = current };
        var context = Context(run, def);
        if (def.Kind is SceneActionKind.Dialogue or SceneActionKind.Radio)
            BeginSpeech(scene, run, def, state, actor, context, current);
        else if (def.Kind == SceneActionKind.StartScene)
            BeginStartScene(scene, run, def);
        else if (def.Kind == SceneActionKind.Timer)
            BeginTimer(scene, run, def, state, current);
        else if (def.Kind == SceneActionKind.PlayerDialogue)
            BeginPlayerDialogue(scene, run, def, state, actor);
        else if (def.Kind == SceneActionKind.Package)
            BeginPackage(scene, run, def, state, actor, context);
        else
            _emit(scene, run.Phase, "action-unsupported", $"{def.Name} kind={def.Kind} is not supported and was skipped");
        state.Length = state.EndsAt - current;
        return state;
    }

    private void BeginSpeech(string scene, SceneRun run, SceneActionDef def, SceneActionState state, string? actor, string context, double current)
    {
        var topic = ResolveSpeechTopic(run, def);
        var speech = DispatchSpeech(run, def, actor, context, topic);
        state.SpeechCompletion = speech.Completion;
        state.EndsScene = speech.EndsScene;
        ApplySpeechStatus(run, def, state, speech, current);
        _emit(scene, run.Phase, "dialogue", $"{def.Name} alias={def.Alias} actor={actor ?? "-"} topic={topic} sound={def.Sound ?? "-"} {speech.Status} seconds={speech.Seconds:F2} {speech.Detail}");
    }

    private static string? ResolveSpeechTopic(SceneRun run, SceneActionDef def)
    {
        if (def.Replies is null) return def.Target;
        return run.PlayerReply?.Choice is { } tone ? def.Replies.ElementAtOrDefault(tone) : null;
    }

    private SpeechResult DispatchSpeech(SceneRun run, SceneActionDef def, string? actor, string context, string? topic)
    {
        if (actor is null && def.Kind != SceneActionKind.Radio)
            return new SpeechResult(SpeechStatus.ActorAbsent, 0, $"alias {def.Alias} has no live actor");
        if (def.Replies is not null && topic is null)
            return new SpeechResult(SpeechStatus.NoLine, 0, "no reply for the player's choice");
        if (def.Kind == SceneActionKind.Radio && def.Target is null && def.Sound is { } sound)
            return _world.PlayRadioSound(context, sound, run.Def.Quest);
        return def.Alias == PlayerAliasId
            ? _world.SpeakSceneLine(context, topic ?? "", actor)
            : _world.Speak(context, topic ?? "", actor);
    }

    private void ApplySpeechStatus(SceneRun run, SceneActionDef def, SceneActionState state, SpeechResult speech, double current)
    {
        if (speech.Status == SpeechStatus.Spoken)
        {
            run.Report.Spoken++;
            state.EndsAt = current + SafeSeconds(speech.Seconds, 0);
            return;
        }
        if (speech.Status == SpeechStatus.NoLine)
        {
            run.Report.NoLine++;
            if (def.Kind == SceneActionKind.Radio && _world.IsUntunedRadioQuest(run.Def.Quest))
                state.EndsAt = current + OffAirRadioLineSeconds;
            return;
        }
        if (speech.Status == SpeechStatus.MissingAudio)
        {
            run.Report.MissingAudio++;
            state.EndsAt = current + SafeSeconds(speech.Seconds, 2);
            return;
        }
        run.Report.ActorAbsent++;
    }

    private void BeginStartScene(string scene, SceneRun run, SceneActionDef def)
    {
        var picked = def.StartEntries?.FirstOrDefault(entry => entry.Conditions.Count == 0 || _world.StartConditionsHold(scene, entry.Conditions));
        var chosen = def.StartEntries is null ? def.Target : picked?.Scene;
        if (chosen is null)
        {
            _emit(scene, run.Phase, "start-scene", $"{def.Name} no scene entry's conditions hold");
            return;
        }
        if (picked is { Phase: > 0 })
        {
            run.Jump = picked.Phase;
            _emit(scene, run.Phase, "start-scene", $"{def.Name} skips this scene to phase {picked.Phase}");
            return;
        }
        var result = _startScene(chosen);
        _emit(scene, run.Phase, "start-scene", $"{def.Name} target={chosen} {result.Outcome} {result.Detail}");
    }

    private void BeginTimer(string scene, SceneRun run, SceneActionDef def, SceneActionState state, double current)
    {
        state.EndsAt = current + SafeSeconds(def.Seconds, 0);
        _emit(scene, run.Phase, "timer", $"{def.Name} seconds={def.Seconds:F2}");
    }

    private void BeginPlayerDialogue(string scene, SceneRun run, SceneActionDef def, SceneActionState state, string? actor)
    {
        var completion = _world.AskPlayer(run.Def.Key, run.Phase, actor);
        if (completion is null && actor is not null)
        {
            state.AwaitingPrompt = true;
            _emit(scene, run.Phase, "player-dialogue", $"{def.Name} actor={actor} waiting for player dialogue");
            return;
        }
        state.SpeechCompletion = run.PlayerReply = completion;
        _emit(scene, run.Phase, "player-dialogue", $"{def.Name} actor={actor ?? "-"} {(state.SpeechCompletion is null ? "actor absent, action ended" : "waiting for the player's reply")}");
    }

    internal void RetryPlayerDialogue(string scene, SceneRun run, SceneActionState state)
    {
        if (!state.AwaitingPrompt) return;
        var completion = _world.AskPlayer(run.Def.Key, run.Phase, state.Actor);
        if (completion is null) return;
        state.AwaitingPrompt = false;
        state.SpeechCompletion = run.PlayerReply = completion;
        _emit(scene, run.Phase, "player-dialogue", $"{state.Def.Name} actor={state.Actor ?? "-"} waiting for the player's reply");
    }

    private void BeginPackage(string scene, SceneRun run, SceneActionDef def, SceneActionState state, string? actor, string context)
    {
        var package = actor is null
            ? new PackageResult(false, $"alias {def.Alias} has no live actor")
            : _world.BeginPackage(context, def.Target ?? "", actor);
        state.PackageActive = package.Applied;
        state.PackageInvocation = package.Invocation;
        if (package.Applied) run.Report.PackagesApplied++;
        else run.Report.PackagesNotApplied++;
        _emit(scene, run.Phase, "package", $"{def.Name} alias={def.Alias} actor={actor ?? "-"} package={def.Target} applied={package.Applied} {package.Detail}");
    }

    internal void Release(string scene, SceneRun run, SceneActionState state, bool speech, bool stopRadio = false)
    {
        if (state.Def.Kind == SceneActionKind.PlayerDialogue)
        {
            state.AwaitingPrompt = false;
            state.SpeechCompletion?.Complete();
        }
        if (state.PackageActive)
        {
            _world.EndPackage(state.Def.Target ?? "", state.Actor, state.PackageInvocation);
            state.PackageInvocation = null;
            state.PackageActive = false;
            _emit(scene, run.Phase, "package-end", $"{state.Def.Name} package={state.Def.Target} actor={state.Actor}");
        }
        if ((stopRadio && state.Def.Kind == SceneActionKind.Radio)
            || (speech && (state.Def.Kind == SceneActionKind.Dialogue || state.Def.Kind == SceneActionKind.Radio)))
            _world.StopSpeech(Context(run, state.Def), state.Actor ?? "");
    }

    internal void ReleaseAll(string scene, SceneRun run, bool speech, bool stopRadio = false)
    {
        foreach (var state in run.Actions.Concat(run.Trailing))
        {
            try { Release(scene, run, state, speech, stopRadio); }
            catch (Exception error) { _emit(scene, run.Phase, "release-failed", $"action={state.Def.Name} {error.GetType().Name}: {error.Message}"); }
        }
    }

    internal void SetPaused(string scene, SceneRun run, bool paused)
    {
        foreach (var state in run.Actions.Concat(run.Trailing))
        {
            if (state.PackageActive)
                _world.PausePackage(state.Def.Target ?? "", state.Actor, state.PackageInvocation, paused);
            if (state.Def.Kind is SceneActionKind.Dialogue or SceneActionKind.Radio)
                _world.PauseSpeech(Context(run, state.Def), state.Actor ?? "", paused);
        }
    }

    internal void RestartRunningActions(string scene, SceneRun run, Predicate<SceneActionState> isDone)
    {
        for (var i = 0; i < run.Actions.Count; i++)
        {
            var state = run.Actions[i];
            if (state.Def.Kind is SceneActionKind.Dialogue or SceneActionKind.PlayerDialogue) continue;
            var running = state.Def.Kind == SceneActionKind.Package ? state.PackageActive : !isDone(state);
            if (!running) continue;
            if (state.PackageActive)
            {
                _world.EndPackage(state.Def.Target ?? "", state.Actor, state.PackageInvocation);
                state.PackageInvocation = null;
                state.PackageActive = false;
            }
            if (state.Def.Kind == SceneActionKind.Radio)
                _world.StopSpeech(Context(run, state.Def), state.Actor ?? "");
            var restarted = Begin(scene, run, state.Def);
            run.Actions[i] = restarted;
            run.Action = null;
            _emit(scene, run.Phase, "action-restart", $"{state.Def.Name} kind={state.Def.Kind}");
        }
    }

    private static double SafeSeconds(double seconds, double minimum) =>
        double.IsFinite(seconds) ? Math.Max(minimum, seconds) : minimum;

    private static string Context(SceneRun run, SceneActionDef def) => $"scene {run.Def.Key} action {def.Name}";
}
}
