namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class SceneActionExecutor(
    ISceneWorld world,
    Func<string, SceneStartResult> startScene,
    Action<string, int, string, string> emit,
    Func<double> now)
{
    internal const int PlayerAliasId = -2;

    internal const double OffAirRadioLineSeconds = 1.0;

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
        var actor = HasActorAlias(def.Alias) ? world.ResolveActor(run.Def.Quest, def.Alias) : null;
        var current = now();
        var state = new SceneActionState(def, actor) { EndsAt = current };
        var context = Context(run, def);
        switch (def.Kind)
        {
            case SceneActionKind.Dialogue:
            case SceneActionKind.Radio:
                var topic = def.Replies is null ? def.Target
                    : run.PlayerReply?.Choice is { } tone ? def.Replies.ElementAtOrDefault(tone) : null;
                var speech = actor is null && def.Kind != SceneActionKind.Radio
                    ? new SpeechResult(SpeechStatus.ActorAbsent, 0, $"alias {def.Alias} has no live actor")
                    : def.Replies is not null && topic is null
                    ? new SpeechResult(SpeechStatus.NoLine, 0, "no reply for the player's choice")
                    : def.Kind == SceneActionKind.Radio && def.Target is null && def.Sound is { } sound
                        ? world.PlayRadioSound(context, sound, run.Def.Quest)
                        : def.Alias == PlayerAliasId ? world.SpeakSceneLine(context, topic ?? "", actor)
                        : world.Speak(context, topic ?? "", actor);
                state.SpeechCompletion = speech.Completion;
                state.EndsScene = speech.EndsScene;
                switch (speech.Status)
                {
                    case SpeechStatus.Spoken:
                        run.Report.Spoken++;
                        state.EndsAt = current + Math.Max(0, speech.Seconds);
                        break;
                    case SpeechStatus.NoLine:
                        run.Report.NoLine++;
                        if (def.Kind == SceneActionKind.Radio && world.IsUntunedRadioQuest(run.Def.Quest))
                            state.EndsAt = current + OffAirRadioLineSeconds;
                        break;
                    case SpeechStatus.MissingAudio:
                        run.Report.MissingAudio++;
                        state.EndsAt = current + Math.Max(2, speech.Seconds);
                        break;
                    default: run.Report.ActorAbsent++; break;
                }
                emit(scene, run.Phase, "dialogue", $"{def.Name} alias={def.Alias} actor={actor ?? "-"} topic={topic} sound={def.Sound ?? "-"} {speech.Status} seconds={speech.Seconds:F2} {speech.Detail}");
                break;
            case SceneActionKind.StartScene:
                var picked = def.StartEntries?.FirstOrDefault(entry => entry.Conditions.Count == 0 || world.StartConditionsHold(scene, entry.Conditions));
                var chosen = def.StartEntries is null ? def.Target : picked?.Scene;
                if (chosen is null)
                {
                    emit(scene, run.Phase, "start-scene", $"{def.Name} no scene entry's conditions hold");
                    break;
                }
                if (picked is { Phase: > 0 })
                {
                    run.Jump = picked.Phase;
                    emit(scene, run.Phase, "start-scene", $"{def.Name} skips this scene to phase {picked.Phase}");
                    break;
                }
                var result = startScene(chosen);
                emit(scene, run.Phase, "start-scene", $"{def.Name} target={chosen} {result.Outcome} {result.Detail}");
                break;
            case SceneActionKind.Timer:
                state.EndsAt = current + def.Seconds;
                emit(scene, run.Phase, "timer", $"{def.Name} seconds={def.Seconds:F2}");
                break;
            case SceneActionKind.PlayerDialogue:
                state.SpeechCompletion = run.PlayerReply = world.AskPlayer(run.Def.Key, run.Phase, actor);
                emit(scene, run.Phase, "player-dialogue", $"{def.Name} actor={actor ?? "-"} {(state.SpeechCompletion is null ? "no reply could be offered" : "waiting for the player's reply")}");
                break;
            default:
                var package = actor is null
                    ? new PackageResult(false, $"alias {def.Alias} has no live actor")
                    : world.BeginPackage(context, def.Target ?? "", actor);
                state.PackageActive = package.Applied;
                state.PackageInvocation = package.Invocation;
                if (package.Applied) run.Report.PackagesApplied++;
                else run.Report.PackagesNotApplied++;
                emit(scene, run.Phase, "package", $"{def.Name} alias={def.Alias} actor={actor ?? "-"} package={def.Target} applied={package.Applied} {package.Detail}");
                break;
        }
        state.Length = state.EndsAt - current;
        return state;
    }

    internal void Release(string scene, SceneRun run, SceneActionState state, bool speech)
    {
        if (state.Def.Kind == SceneActionKind.PlayerDialogue) state.SpeechCompletion?.Complete();
        if (state.PackageActive)
        {
            world.EndPackage(state.Def.Target ?? "", state.Actor, state.PackageInvocation);
            state.PackageInvocation = null;
            state.PackageActive = false;
            emit(scene, run.Phase, "package-end", $"{state.Def.Name} package={state.Def.Target} actor={state.Actor}");
        }
        if (speech && (state.Def.Kind == SceneActionKind.Dialogue || state.Def.Kind == SceneActionKind.Radio))
            world.StopSpeech(Context(run, state.Def), state.Actor ?? "");
    }

    internal void ReleaseAll(string scene, SceneRun run, bool speech)
    {
        foreach (var state in run.Actions.Concat(run.Trailing))
        {
            try { Release(scene, run, state, speech); }
            catch (Exception error) { emit(scene, run.Phase, "release-failed", $"action={state.Def.Name} {error.GetType().Name}: {error.Message}"); }
        }
    }

    private static string Context(SceneRun run, SceneActionDef def) => $"scene {run.Def.Key} action {def.Name}";
}
}
