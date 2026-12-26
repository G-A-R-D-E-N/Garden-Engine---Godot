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

    bool IsWalkAwayPhase(FormKey scene, int phase) => false;

    EffectOutcome StartHosted(FormKey scene, out object? run)
    {
        run = scene;
        return Start(scene);
    }

    EffectOutcome StartHosted(FormKey scene, FormKey? hostRef, out object? run) => StartHosted(scene, out run);

    void Phase(FormKey scene, object run, int phase)
    {
    }

    void End(FormKey scene, object run)
    {
    }

    void Cancel(FormKey scene, object run)
    {
    }

    void Discard(FormKey scene, object run)
    {
    }
}

public sealed class SceneRuntimeStarter(SceneRuntime scenes) : ISceneStarter
{
    public EffectOutcome Start(FormKey scene) => Outcome(scenes.Start(RecordKey.Format(scene)));

    public bool RunsScene(FormKey scene) => scenes.RunsItself(RecordKey.Format(scene));

    public bool IsWalkAwayPhase(FormKey scene, int phase) => scenes.IsWalkAwayPhase(RecordKey.Format(scene), phase);

    public EffectOutcome StartHosted(FormKey scene, out object? run) => StartHosted(scene, null, out run);

    public EffectOutcome StartHosted(FormKey scene, FormKey? hostRef, out object? run)
    {
        var result = scenes.StartHosted(RecordKey.Format(scene), hostRef is { } r ? RecordKey.Format(r) : null);
        run = result.Run;
        return Outcome(result);
    }

    public void Phase(FormKey scene, object run, int phase) => scenes.HostPhase(RecordKey.Format(scene), phase, run);

    public void End(FormKey scene, object run) => scenes.HostEnd(RecordKey.Format(scene), run);

    public void Cancel(FormKey scene, object run) => scenes.StopHosted(RecordKey.Format(scene), run);

    public void Discard(FormKey scene, object run) => scenes.DiscardHosted(RecordKey.Format(scene), run);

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
    Func<DialogueChoiceMenu> Hub,
    Action<bool?>? ChallengeRolled = null);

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
    private readonly DialogueSceneHosting _hosting = new(npc, reference, records, scenes, effects, trace);

    public bool RunsItself(FormKey scene) => scenes?.RunsScene(scene) ?? false;

    public bool EndsRunningScene(DialogueInfoData info) => ((info.Info.Flags ?? 0) & endRunningSceneFlag) != 0;

    public EffectOutcome StartScene(FormKey scene) => _hosting.StartScene(scene);

    public void TrackSilent(string nodeId, DialogueChoiceMenu menu) => _hosting.TrackSilent(nodeId, menu);

    public void TrackSpoken(string nodeId, DialogueMenuHolder holder, FormKey infoKey) => _hosting.TrackSpoken(nodeId, holder, infoKey);

    public void FinishNode(string nodeId) => _hosting.FinishNode(nodeId);

    public void Close() => _hosting.Close();

    public void Abandon() => _hosting.Abandon();

    public DialogueChoiceMenu? SceneMenu(DialogueInfoData info, FormKey sceneKey)
    {
        if (records.SceneOf(sceneKey) is not { } scene)
        {
            trace()?.Invoke($"scene {sceneKey} has no readable player dialogue; falling back to the topic menu");
            return null;
        }
        int start = info.Result?.StartScenePhase is { } name ? DialogueScenePhases.PhaseIndex(scene, name) : 0;
        return new DialogueScenePhases(npc, reference, records, trace, callbacks, EndsRunningScene, (key, phase) => scenes?.IsWalkAwayPhase(key, phase) == true).Menu(scene, start < 0 ? 0 : start);
    }
}

internal sealed class DialogueSceneHosting(
    FormKey npc,
    FormKey? reference,
    IDialogueRecords records,
    ISceneStarter? scenes,
    DialogueEffectTracker effects,
    Func<Action<string>?> trace)
{
    private readonly DialogueSceneLauncher _launcher = new(records, scenes, reference ?? npc);
    private readonly DialogueHostedLedger _ledger = new(npc, scenes, effects, trace);

    public EffectOutcome StartScene(FormKey scene) => _launcher.Start(_ledger, scene);

    public void TrackSilent(string nodeId, DialogueChoiceMenu menu) => _ledger.TrackSilent(nodeId, menu);

    public void TrackSpoken(string nodeId, DialogueMenuHolder holder, FormKey infoKey) => _ledger.TrackSpoken(nodeId, holder, infoKey);

    public void FinishNode(string nodeId) => _ledger.FinishNode(nodeId);

    public void Close() => _ledger.Close();

    public void Abandon() => _ledger.Abandon();
}

internal sealed class DialogueSceneLauncher(IDialogueRecords records, ISceneStarter? scenes, FormKey? hostRef = null)
{
    public EffectOutcome Start(DialogueHostedLedger ledger, FormKey scene)
    {
        if (scenes is null)
            return new EffectOutcome("scene-start", EffectStatus.Refused, $"no scene starter is wired, so scene {scene} was not started");
        try
        {
            return Launch(ledger, scene);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return DialogueEffectTracker.Failed("scene-start", ex);
        }
    }

    private EffectOutcome Launch(DialogueHostedLedger ledger, FormKey scene)
    {
        if (!IsHosted(scene)) return scenes!.Start(scene);
        var outcome = scenes!.StartHosted(scene, hostRef, out var run);
        if (outcome.Status == EffectStatus.Applied && run is not null)
            ledger.Host(scene, run);
        return outcome;
    }

    private bool IsHosted(FormKey scene) => !scenes!.RunsScene(scene) && records.SceneOf(scene) is not null;
}

internal sealed class DialogueHostedLedger(
    FormKey npc,
    ISceneStarter? scenes,
    DialogueEffectTracker effects,
    Func<Action<string>?> trace)
{
    private readonly Dictionary<FormKey, object> _hosted = new();
    private readonly Dictionary<FormKey, object> _ending = new();
    private readonly Dictionary<string, PendingHost> _pending = new();

    private sealed record PendingHost(DialogueChoiceMenu? Menu, DialogueMenuHolder? Holder, FormKey Info);

    public void Host(FormKey scene, object run) => _hosted[scene] = run;

    public void TrackSilent(string nodeId, DialogueChoiceMenu menu)
    {
        if (scenes is null || (menu.Enters is null && menu.EndsScene is null)) return;
        _pending[nodeId] = new PendingHost(menu, null, npc);
    }

    public void TrackSpoken(string nodeId, DialogueMenuHolder holder, FormKey infoKey)
    {
        if (scenes is null) return;
        _pending[nodeId] = new PendingHost(null, holder, infoKey);
    }

    public void FinishNode(string nodeId)
    {
        if (!_pending.Remove(nodeId, out var host)) return;
        try
        {
            Apply(host);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            effects.Log(host.Info, DialogueEffectTracker.Failed("scene-host", ex), trace());
        }
    }

    public void Close()
    {
        if (scenes is null) return;
        foreach (var (scene, run) in _hosted.ToArray())
            Release(scene, run, discard: false);
    }

    public void Abandon()
    {
        if (scenes is null) return;
        foreach (var (scene, run) in _hosted.Concat(_ending).ToArray())
            Release(scene, run, discard: true);
        _ending.Clear();
    }

    private void Apply(PendingHost host)
    {
        if (scenes is null) return;
        var menu = host.Holder?.Current ?? host.Menu!;
        Enter(menu);
        End(menu);
    }

    private void Enter(DialogueChoiceMenu menu)
    {
        if (menu.Enters is not { } enters || !_hosted.TryGetValue(enters.Scene, out var run)) return;
        scenes!.Phase(enters.Scene, run, enters.Phase);
    }

    private void End(DialogueChoiceMenu menu)
    {
        if (menu.EndsScene is not { } ended || !_hosted.Remove(ended, out var run)) return;
        _ending[ended] = run;
        scenes!.End(ended, run);
    }

    private void Release(FormKey scene, object run, bool discard)
    {
        _hosted.Remove(scene);
        try
        {
            if (discard) scenes!.Discard(scene, run);
            else scenes!.Cancel(scene, run);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            effects.Log(npc, DialogueEffectTracker.Failed(discard ? "scene-discard" : "scene-cancel", ex), trace());
        }
    }
}

internal sealed class DialogueScenePhases(
    FormKey npc,
    FormKey? reference,
    IDialogueRecords records,
    Func<Action<string>?> trace,
    DialogueSceneCallbacks callbacks,
    Func<DialogueInfoData, bool> endsRunningScene,
    Func<FormKey, int, bool> walkAwayPhase)
{
    private static readonly SceneBranch[] BranchOrder = [SceneBranch.Positive, SceneBranch.Negative, SceneBranch.Neutral, SceneBranch.Question];

    public static int PhaseIndex(SceneData scene, string name) =>
        scene.Phases.ToList().FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public DialogueChoiceMenu? Menu(SceneData scene, int from)
    {
        for (int p = from; p < scene.Phases.Count; p++)
        {
            if (walkAwayPhase(scene.Key, p)) continue;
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
                    Challenge: SpeechBands.ChallengeOf(records.ChallengeDifficulty(x.Line!)),
                    Slot: Array.IndexOf(BranchOrder, x.Option.Branch),
                    FullText: DialogueChoice.FullLine(x.Line.Texts))
                {
                    SpeechTint = records.SpeechTintOf(x.Line!),
                }).ToList();
                return new DialogueChoiceMenu(choices, slot =>
                {
                    var picked = shown.FirstOrDefault(x => Array.IndexOf(BranchOrder, x.Option.Branch) == slot);
                    if (picked.Line is null) return null;
                    callbacks.ChallengeRolled?.Invoke(records.ChooseLine(picked.Option.Player, picked.Line));
                    return callbacks.Speak(picked.Line, () => endsRunningScene(picked.Line)
                        ? Ended(scene)
                        : new DialogueChoiceMenu([], _ => SceneReply(scene, index, picked.Option)));
                }, (scene.Key, index));
            }
            if (phase.NpcTopic is { } topic && callbacks.FirstSpoken(topic) is { } line)
            {
                return new DialogueChoiceMenu([], _ => callbacks.Speak(line, () => endsRunningScene(line)
                    ? Ended(scene)
                    : Onward(scene, index + 1)), (scene.Key, index));
            }
        }
        trace()?.Invoke($"scene {scene.Key} has no further phase with dialogue from phase {from}");
        return null;
    }

    private DialogueChoiceMenu Ended(SceneData scene) => callbacks.Hub() with { EndsScene = scene.Key };

    private DialogueChoiceMenu Onward(SceneData scene, int next) => Menu(scene, next) ?? Ended(scene);

    private DialogueNode SceneReply(SceneData scene, int phase, SceneOption option)
    {
        var reply = option.Reply is { } topic ? callbacks.FirstSpoken(topic) : null;
        int next = phase + 1;
        bool ends = reply is not null && endsRunningScene(reply);
        if (!ends && reply?.Info.StartScene == scene.Key && reply.Result?.StartScenePhase is { } name && PhaseIndex(scene, name) is >= 0 and var jump)
            next = jump;
        DialogueChoiceMenu After() => ends ? Ended(scene) : Onward(scene, next);
        return reply is null ? callbacks.Silent(After()) : callbacks.Speak(reply, After);
    }
}
