using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth.Services.Dialogue;

public enum EffectStatus
{
    Applied,
    Refused,
    Failed,
}

public sealed record EffectOutcome(string Effect, EffectStatus Status, string Detail)
{
    public override string ToString() => $"{Effect}: {Status} ({Detail})";
}

public interface IDialogueEffects
{
    IReadOnlyList<EffectOutcome> RunEffects(DialogueInfoData info, bool end);
}

public interface IDialogueFragmentHost
{
    (int Ran, int Refused) DrainQuestFragments();
    bool CanRunInfoFragments { get; }
    (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? quest = null);
}

public sealed class QuestStageEffects(QuestStateMachine stages, IDialogueFragmentHost host) : IDialogueEffects
{
    private readonly HashSet<FormKey> _unreadable = new();

    public const string FragmentNotRead = "the INFO has a VMAD subrecord but it was not read into fragment rows";

    public static QuestStageEffects For(GameSession session, string? speaker = null) =>
        new(session.QuestStages, new SessionFragmentHost(session, speaker));

    private sealed class SessionFragmentHost(GameSession session, string? speaker) : IDialogueFragmentHost
    {
        public bool CanRunInfoFragments => true;

        public (int Ran, int Refused) DrainQuestFragments()
        {
            int refused = session.FragmentsRefused;
            int ran = session.RunQueuedFragments();
            return (ran, session.FragmentsRefused - refused);
        }

        public (bool Completed, string Detail) RunInfoFragment(string info, InfoVmadParse parse, InfoFragmentRow row, string? quest = null) =>
            session.RunInfoFragment(info, parse, row, speaker, quest);
    }

    // Requires: called on the main thread outside a native callback, because the drain and the fragment run Papyrus.
    public IReadOnlyList<EffectOutcome> RunEffects(DialogueInfoData info, bool end)
    {
        var outcomes = new List<EffectOutcome>();
        if (info.Result is not { } result)
            return outcomes;
        if ((end ? result.StageOnEnd : result.StageOnBegin) is { } stage)
            outcomes.Add(SetStage(info, stage, end ? "set-stage-on-end" : "set-stage-on-begin"));
        if (result.HasVmad && Fragment(info, result, end) is { } fragment)
            outcomes.Add(fragment);
        return outcomes;
    }

    private EffectOutcome? Fragment(DialogueInfoData info, InfoResult result, bool end)
    {
        var name = end ? "info-fragment-end" : "info-fragment-begin";
        if (result.Vmad is not { } parse)
            return Unreadable(info, name, FragmentNotRead);
        if (parse.Failure is { } failure)
            return Unreadable(info, name, failure);
        if (parse.Rows.FirstOrDefault(row => row.End == end) is not { } row)
            return null;
        if (!host.CanRunInfoFragments)
            return new EffectOutcome(name, EffectStatus.Refused, "no Papyrus session runs INFO fragments");
        try
        {
            var (completed, detail) = host.RunInfoFragment(info.Key.ToString(), parse, row, info.Quest?.ToString());
            return new EffectOutcome(name, completed ? EffectStatus.Applied : EffectStatus.Refused, detail);
        }
        catch (Exception ex)
        {
            return new EffectOutcome(name, EffectStatus.Failed, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private EffectOutcome? Unreadable(DialogueInfoData info, string name, string reason) =>
        _unreadable.Add(info.Key) ? new EffectOutcome(name, EffectStatus.Refused, reason) : null;

    private EffectOutcome SetStage(DialogueInfoData info, int stage, string name)
    {
        if (info.Quest is not { } quest)
            return new EffectOutcome(name, EffectStatus.Refused, "the INFO's topic names no parent quest");
        var key = quest.ToString();
        try
        {
            var state = stages.StateOf(key);
            if (state != QuestState.Running)
                return new EffectOutcome(name, EffectStatus.Refused, $"quest {key} is {state}, not Running");
            if (!stages.Apply(key, QuestNative.SetStage, stage))
                return new EffectOutcome(name, EffectStatus.Refused, $"the quest state machine refused stage {stage} of {key}");
            var (ran, refused) = host.DrainQuestFragments();
            return new EffectOutcome(name, EffectStatus.Applied, $"quest {key} stage {stage}; {ran} quest fragment(s) ran, {refused} refused");
        }
        catch (Exception ex)
        {
            return new EffectOutcome(name, EffectStatus.Failed, $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}

public static class SceneLineEffects
{
    public static Action Begin(QuestStateMachine stages, string? quest, int? beginStage, int? endStage, InfoVmadParse parse,
        Func<InfoFragmentRow, (bool Completed, string Detail)> runFragment, Action? startScene, bool startsOnEnd, Action<string> warn)
    {
        void Run(int? stage, bool end)
        {
            if (stage is { } index
                && (quest is null || stages.StateOf(quest) != QuestState.Running
                    || !stages.Apply(quest, QuestNative.SetStage, index)))
                warn($"stage {index} of quest {quest} was not set.");
            if (parse.Rows.FirstOrDefault(row => row.End == end) is { } fragment)
            {
                var (completed, detail) = runFragment(fragment);
                if (!completed) warn(detail);
            }
            if (end == startsOnEnd)
                startScene?.Invoke();
        }
        Run(beginStage, false);
        return () => Run(endStage, true);
    }
}

internal sealed class DialogueEffectTracker(IDialogueEffects? effects)
{
    private readonly HashSet<string> _ran = new(StringComparer.OrdinalIgnoreCase);

    public List<(FormKey Info, EffectOutcome Outcome)> EffectLog { get; } = new();

    public event Action<FormKey, EffectOutcome>? EffectReported;

    public bool MarkSceneStarted(FormKey sceneKey) => _ran.Add($"scene:{sceneKey}");

    public static EffectOutcome Failed(string effect, Exception ex) =>
        new(effect, EffectStatus.Failed, $"{ex.GetType().Name}: {ex.Message}");

    public void RunTracked(DialogueInfoData info, bool end, Action<string>? trace)
    {
        if (info.Result is not { Any: true } || !_ran.Add($"{info.Key}:{(end ? "end" : "begin")}"))
            return;
        if (effects is null)
        {
            if (!info.Result.HasVmad && (end ? info.Result.StageOnEnd : info.Result.StageOnBegin) is null)
                return;
            Log(info.Key, new EffectOutcome(end ? "info-end" : "info-begin", EffectStatus.Refused, "no dialogue effects runner is wired"), trace);
            return;
        }
        IReadOnlyList<EffectOutcome> outcomes;
        try
        {
            outcomes = effects.RunEffects(info, end);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcomes = [Failed(end ? "info-end" : "info-begin", ex)];
        }
        foreach (var outcome in outcomes)
            Log(info.Key, outcome, trace);
    }

    public void Log(FormKey info, EffectOutcome outcome, Action<string>? trace)
    {
        EffectLog.Add((info, outcome));
        trace?.Invoke($"effect info={info} {outcome}");
        try
        {
            EffectReported?.Invoke(info, outcome);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            trace?.Invoke($"effect sink threw {ex.GetType().Name}: {ex.Message}");
        }
    }
}
