namespace OpenCommonwealth.Services.Papyrus.Quest
{
using System;
using System.Collections.Generic;
using System.Linq;

public enum QuestState
{
    NotStarted,
    Running,
    Stopped,
    Completed,
    Stopping,
}

[Flags]
public enum QuestShutdown
{
    None = 0,
    StagesDue = 1,
    Reset = 2,
    Start = 4,
}

public enum QuestNative
{
    Start,
    Stop,
    Reset,
    CompleteQuest,
    SetActive,
    SetStage,
}

public sealed record NativeBinding(QuestNative Native, bool Bound, string Key, string Reason);

public sealed record NativeReport(IReadOnlyList<NativeBinding> Natives, int Bound, int Blocked);

public sealed record QueuedFragment(string Quest, int Stage, int LogEntry, string Script, string Function);

public sealed record QuestObjectiveState(bool Displayed, bool Completed, bool Failed);

public sealed record QuestObjectiveChange(string Quest, int Objective, bool Displayed, bool Completed, bool Failed);

public sealed record QuestObjectiveEntry(int Id, bool Displayed, bool Completed, bool Failed);

public sealed record QuestJournalEntry(int Stage, int Entry);

public sealed record QuestStageRules(IReadOnlySet<int> Stages, bool RepeatableStages,
    IReadOnlyList<int>? StopStages = null, bool StartGameEnabled = false, bool Miscellaneous = false,
    IReadOnlySet<int>? KeepInstanceStages = null);

public sealed record QuestStateEntry(
    string Quest,
    QuestState? State,
    int? Stage,
    IReadOnlyList<int> Done,
    bool Active = false,
    IReadOnlyList<QuestObjectiveEntry>? Objectives = null,
    bool Completed = false,
    bool Started = false,
    bool Failed = false,
    IReadOnlyList<QuestJournalEntry>? Journal = null,
    bool? Announced = null,
    QuestShutdown Shutdown = QuestShutdown.None,
    bool KeepInstance = false);

public sealed record QuestStateSnapshot(IReadOnlyList<QuestStateEntry> Quests, IReadOnlyList<QueuedFragment>? Queued = null)
{
    public static QuestStateSnapshot Empty { get; } = new(Array.Empty<QuestStateEntry>());

    public IReadOnlyList<QueuedFragment> QueuedOrEmpty => Queued ?? Array.Empty<QueuedFragment>();

    public bool IsEmpty => Quests.Count == 0 && QueuedOrEmpty.Count == 0;

    public void Validate()
    {
        foreach (var entry in Quests)
            if (entry.Stage is { } stage && !entry.Done.Contains(stage))
                throw new FormatException($"quest {entry.Quest} has stage {stage} that is not in its done set");
        foreach (var entry in Quests)
            if (entry.Objectives is { } objectives && (objectives.Select(item => item.Id).Distinct().Count() != objectives.Count || objectives.Any(item => item.Completed && item.Failed)))
                throw new FormatException($"quest {entry.Quest} has invalid objective state");
        foreach (var queued in QueuedOrEmpty)
            if (!Quests.Any(entry => entry.Quest == queued.Quest && entry.Done.Contains(queued.Stage)))
                throw new FormatException($"queued fragment {queued.Script}.{queued.Function} is for stage {queued.Stage} of quest {queued.Quest}, which is not in its done set");
    }
}

internal static class QuestStateKeys
{
    internal const string Lifecycle = "quest.native.lifecycle";
    internal const string SetActive = "quest.native.set_active";
    internal const string FragmentTiming = "quest.runtime.fragment_dispatch_timing";
}
}
