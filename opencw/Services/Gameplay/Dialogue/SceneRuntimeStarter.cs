using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public interface ISceneStarter
{
    EffectOutcome Start(FormKey scene);

    bool RunsScene(FormKey scene) => false;

    EffectOutcome StartHosted(FormKey scene) => Start(scene);

    void Phase(FormKey scene, int phase)
    {
    }

    void End(FormKey scene)
    {
    }

    void Cancel(FormKey scene)
    {
    }
}

public sealed class SceneRuntimeStarter(SceneRuntime scenes) : ISceneStarter
{
    public EffectOutcome Start(FormKey scene) => Outcome(scenes.Start(RecordKey.Format(scene)));

    public bool RunsScene(FormKey scene) => scenes.RunsItself(RecordKey.Format(scene));

    public EffectOutcome StartHosted(FormKey scene) => Outcome(scenes.StartHosted(RecordKey.Format(scene)));

    public void Phase(FormKey scene, int phase) => scenes.HostPhase(RecordKey.Format(scene), phase);

    public void End(FormKey scene) => scenes.HostEnd(RecordKey.Format(scene));

    public void Cancel(FormKey scene) => scenes.StopHosted(RecordKey.Format(scene));

    private static EffectOutcome Outcome(SceneStartResult result)
    {
        var applied = result.Outcome is SceneStartOutcome.Started or SceneStartOutcome.AlreadyPlaying;
        return new EffectOutcome("scene-start", applied ? EffectStatus.Applied : EffectStatus.Refused, result.Detail);
    }
}

internal sealed record DialogueChoiceMenu(
    IReadOnlyList<DialogueChoice> Choices,
    Func<int, DialogueNode?> Pick,
    (FormKey Scene, int Phase)? Enters = null,
    FormKey? EndsScene = null);

internal sealed class DialogueMenuHolder(Func<DialogueChoiceMenu> factory)
{
    public DialogueChoiceMenu Current { get; private set; } = factory();

    public void Refresh() => Current = factory();
}

internal sealed record DialogueSceneCallbacks(
    Func<DialogueTopicData, DialogueInfoData?> FirstSpoken,
    Func<DialogueInfoData, Func<DialogueChoiceMenu>, DialogueNode> Speak,
    Func<DialogueChoiceMenu, DialogueNode> Silent,
    Func<DialogueChoiceMenu> Hub);

internal sealed class DialogueSceneFlow(
    FormKey npc,
    FormKey? reference,
    IDialogueRecords records,
    ISceneStarter? scenes,
    DialogueEffectTracker effects,
    Func<Action<string>?> trace,
    ushort endRunningSceneFlag,
    DialogueSceneCallbacks callbacks)
{
    private static readonly SceneBranch[] BranchOrder = [SceneBranch.Positive, SceneBranch.Negative, SceneBranch.Neutral, SceneBranch.Question];

    private readonly HashSet<FormKey> _hosted = new();
    private readonly Dictionary<string, (DialogueChoiceMenu? Menu, DialogueMenuHolder? Holder, FormKey Info)> _hostFinished = new();

    public bool RunsItself(FormKey scene) => scenes?.RunsScene(scene) ?? false;

    public bool EndsRunningScene(DialogueInfoData info) => ((info.Info.Flags ?? 0) & endRunningSceneFlag) != 0;

    public EffectOutcome StartScene(FormKey scene)
    {
        if (scenes is null)
            return new EffectOutcome("scene-start", EffectStatus.Refused, $"no scene starter is wired, so scene {scene} was not started");
        try
        {
            bool hosted = !scenes.RunsScene(scene) && records.SceneOf(scene) is not null;
            var outcome = hosted ? scenes.StartHosted(scene) : scenes.Start(scene);
            if (hosted && outcome.Status == EffectStatus.Applied)
                _hosted.Add(scene);
            return outcome;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return DialogueEffectTracker.Failed("scene-start", ex);
        }
    }

    public void TrackSilent(string nodeId, DialogueChoiceMenu menu)
    {
        if (scenes is not null && (menu.Enters is not null || menu.EndsScene is not null))
            _hostFinished[nodeId] = (menu, null, npc);
    }

    public void TrackSpoken(string nodeId, DialogueMenuHolder holder, FormKey infoKey)
    {
        if (scenes is not null)
            _hostFinished[nodeId] = (null, holder, infoKey);
    }

    public void FinishNode(string nodeId)
    {
        if (!_hostFinished.Remove(nodeId, out var host) || scenes is null)
            return;
        var menu = host.Holder?.Current ?? host.Menu!;
        try
        {
            if (menu.Enters is { } enters && _hosted.Contains(enters.Scene))
                scenes.Phase(enters.Scene, enters.Phase);
            if (menu.EndsScene is { } ended && _hosted.Remove(ended))
                scenes.End(ended);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            effects.Log(host.Info, DialogueEffectTracker.Failed("scene-host", ex), trace());
        }
    }

    public void Close()
    {
        if (scenes is null)
            return;
        foreach (var scene in _hosted.ToArray())
        {
            _hosted.Remove(scene);
            try
            {
                scenes.Cancel(scene);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                effects.Log(npc, DialogueEffectTracker.Failed("scene-cancel", ex), trace());
            }
        }
    }

    public DialogueChoiceMenu? SceneMenu(DialogueInfoData info, FormKey sceneKey)
    {
        if (records.SceneOf(sceneKey) is not { } scene)
        {
            trace()?.Invoke($"scene {sceneKey} has no readable player dialogue; falling back to the topic menu");
            return null;
        }
        int start = info.Result?.StartScenePhase is { } name ? PhaseIndex(scene, name) : 0;
        return ScenePhaseMenu(scene, start < 0 ? 0 : start);
    }

    private static int PhaseIndex(SceneData scene, string name) =>
        scene.Phases.ToList().FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private DialogueChoiceMenu? ScenePhaseMenu(SceneData scene, int from)
    {
        for (int p = from; p < scene.Phases.Count; p++)
        {
            var phase = scene.Phases[p];
            if (!records.PhaseOpen(npc, reference, scene, phase))
            {
                trace()?.Invoke($"scene {scene.Key} phase {p} '{phase.Name}' skipped: start conditions are not true");
                continue;
            }
            int index = p;
            var shown = phase.Options
                .Select(o => (Option: o, Line: callbacks.FirstSpoken(o.Player)))
                .Where(x => x.Line is not null)
                .OrderBy(x => Array.IndexOf(BranchOrder, x.Option.Branch))
                .ToList();
            if (shown.Count > 0)
            {
                var choices = shown.Select(x => new DialogueChoice(
                    string.IsNullOrWhiteSpace(x.Line!.Prompt) ? x.Option.Player.Name ?? x.Line.Key.ToString() : x.Line.Prompt,
                    Slot: Array.IndexOf(BranchOrder, x.Option.Branch))).ToList();
                return new DialogueChoiceMenu(choices, slot =>
                {
                    var picked = shown.FirstOrDefault(x => Array.IndexOf(BranchOrder, x.Option.Branch) == slot);
                    return picked.Line is null
                        ? null
                        : callbacks.Speak(picked.Line, () => EndsRunningScene(picked.Line)
                            ? Ended(scene)
                            : new DialogueChoiceMenu([], _ => SceneReply(scene, index, picked.Option)));
                }, (scene.Key, index));
            }
            if (phase.NpcTopic is { } topic && callbacks.FirstSpoken(topic) is { } line)
            {
                return new DialogueChoiceMenu([], _ => callbacks.Speak(line, () => EndsRunningScene(line)
                    ? Ended(scene)
                    : Onward(scene, index + 1)), (scene.Key, index));
            }
        }
        trace()?.Invoke($"scene {scene.Key} has no further phase with dialogue from phase {from}");
        return null;
    }

    private DialogueChoiceMenu Ended(SceneData scene) => callbacks.Hub() with { EndsScene = scene.Key };

    private DialogueChoiceMenu Onward(SceneData scene, int next) => ScenePhaseMenu(scene, next) ?? Ended(scene);

    private DialogueNode SceneReply(SceneData scene, int phase, SceneOption option)
    {
        var reply = callbacks.FirstSpoken(option.Reply);
        int next = phase + 1;
        bool ends = reply is not null && EndsRunningScene(reply);
        if (!ends && reply?.Info.StartScene == scene.Key && reply.Result?.StartScenePhase is { } name && PhaseIndex(scene, name) is >= 0 and var jump)
            next = jump;
        DialogueChoiceMenu After() => ends ? Ended(scene) : Onward(scene, next);
        return reply is null ? callbacks.Silent(After()) : callbacks.Speak(reply, After);
    }
}
