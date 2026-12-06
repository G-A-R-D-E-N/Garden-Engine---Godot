using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Dialogue;

public static class DialogueBuildScope
{
    public static IDisposable? Pin(IQuestState? quests, IAliasState? aliases) => LiveStateStore.BeginBuild(quests, aliases);

    internal static IQuestState? PinnedQuests => LiveStateStore.PinnedQuests;

    internal static IAliasState? PinnedAliases => LiveStateStore.PinnedAliases;
}

public sealed class FrozenQuestState(QuestStateSnapshot snapshot) : IQuestState
{
    private readonly Dictionary<string, QuestStateEntry> _entries = snapshot.Quests.ToDictionary(entry => entry.Quest, StringComparer.Ordinal);

    public QuestState StateOf(FormKey quest) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.State is { } state ? state : QuestState.NotStarted;

    public int StageOf(FormKey quest) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.Stage is { } stage ? stage : 0;

    public bool StageDone(FormKey quest, int stage) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.Done.Contains(stage);

    public bool IsKnown(FormKey quest) => _entries.ContainsKey(quest.ToString());
}