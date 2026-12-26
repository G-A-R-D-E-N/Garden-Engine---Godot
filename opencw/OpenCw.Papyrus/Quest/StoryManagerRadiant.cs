using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.LiveState;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public sealed record StoryNodeCondition(IReadOnlyList<QuestStoredCondition> Conditions, bool Supported);

public sealed record StoryQuestEntry(FormKey Quest, double? HoursUntilReset);

public enum StoryTreeNodeKind
{
    Event,
    Branch,
    Quest,
}

public sealed record StoryNodeHeader(
    StoryTreeNodeKind Kind,
    uint EventType = 0,
    StoryManagerNodeFlags Flags = default,
    int UnresolvedLinkCount = 0,
    FormKey Key = default);

public sealed record StoryNodeLimits(
    uint? MaxConcurrentQuests = null,
    uint? NumQuestsToRun = null,
    double? HoursUntilReset = null);

public sealed record StoryTreeNode(
    StoryNodeHeader Header,
    IReadOnlyList<int> Children,
    IReadOnlyList<StoryQuestEntry> Quests,
    StoryNodeCondition? Conditions,
    StoryNodeLimits Limits)
{
    public bool IsEvent => Header.Kind == StoryTreeNodeKind.Event;
    public bool IsBranch => Header.Kind == StoryTreeNodeKind.Branch;
    public bool IsQuest => Header.Kind == StoryTreeNodeKind.Quest;
    public uint EventType => Header.EventType;
    public StoryManagerNodeFlags Flags => Header.Flags;
    public int UnresolvedLinkCount => Header.UnresolvedLinkCount;
    public uint? MaxConcurrentQuests => Limits.MaxConcurrentQuests;
    public uint? NumQuestsToRun => Limits.NumQuestsToRun;
    public double? HoursUntilReset => Limits.HoursUntilReset;

    public static StoryTreeNode Event(uint eventType, IReadOnlyList<int> children,
        StoryNodeCondition? conditions = null, int unresolved = 0, StoryManagerNodeFlags flags = default) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Event, eventType, flags, unresolved),
            children, Array.Empty<StoryQuestEntry>(), conditions, new StoryNodeLimits());

    public static StoryTreeNode Branch(IReadOnlyList<int> children, StoryNodeCondition? conditions = null,
        uint? maxConcurrent = null, uint? numToRun = null, double? hoursUntilReset = null, int unresolved = 0,
        StoryManagerNodeFlags flags = default) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Branch, 0, flags, unresolved),
            children, Array.Empty<StoryQuestEntry>(), conditions,
            new StoryNodeLimits(maxConcurrent, numToRun, hoursUntilReset));

    public static StoryTreeNode Quest(IReadOnlyList<StoryQuestEntry> quests, StoryNodeCondition? conditions = null,
        uint? maxConcurrent = null, uint? numToRun = null, double? hoursUntilReset = null, int unresolved = 0,
        StoryManagerNodeFlags flags = default) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Quest, 0, flags, unresolved),
            Array.Empty<int>(), quests, conditions,
            new StoryNodeLimits(maxConcurrent, numToRun, hoursUntilReset));
}

public sealed record StoryManagerTree(IReadOnlyList<StoryTreeNode> Nodes, IReadOnlyList<int> Roots);

public sealed record StoryDispatchContext(
    Func<StoryTreeNode, IReadOnlyList<QuestStoredCondition>, RuleVerdict> Verdict,
    Func<FormKey, bool> IsRunning,
    Func<int> Chooser,
    Func<FormKey, bool>? CanStart = null,
    Func<FormKey, bool>? IsRunOnce = null,
    Func<FormKey, bool>? CountsTowardLimit = null);

public sealed record StoryQuestRun(FormKey Quest);

public static class StoryManagerRadiant
{
    public static bool TryParseFormKey(string? text, out FormKey key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var sep = text.IndexOf(':');
        if (sep <= 0 || sep >= text.Length - 1) return false;
        if (!uint.TryParse(text.AsSpan(0, sep), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id))
            return false;
        key = new FormKey(text[(sep + 1)..], id);
        return true;
    }

    public static StoryManagerTree FromRadicle(StoryManagerStoredTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return new StoryManagerTree(tree.Nodes.Select(ToNode).ToArray(), tree.Roots.ToArray());
    }

    private static StoryTreeNode ToNode(StoryManagerStoredNode node)
    {
        var kind = node.Kind switch
        {
            Radicle.Interop.Native.StoryManagerNodeKind.Event => StoryTreeNodeKind.Event,
            Radicle.Interop.Native.StoryManagerNodeKind.Branch => StoryTreeNodeKind.Branch,
            _ => StoryTreeNodeKind.Quest,
        };
        var quests = node.Quests.Select(quest => new StoryQuestEntry(quest.Quest, quest.HoursUntilReset)).ToArray();
        return new StoryTreeNode(
            new StoryNodeHeader(kind, node.EventType ?? 0u, node.Flags, node.UnresolvedLinkCount, node.Key),
            node.Children.ToArray(),
            quests,
            node.Conditions.Count == 0 ? null : new StoryNodeCondition(node.Conditions.ToArray(), true),
            new StoryNodeLimits(node.MaxConcurrentQuests, node.NumQuestsToRun, node.HoursUntilReset));
    }

    public static IReadOnlyList<StoryQuestRun> Dispatch(StoryManagerTree tree, uint eventType, StoryDispatchContext context,
        StoryRadiantTracker? tracker = null, double nowHours = double.NaN)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(context);
        tracker ??= new StoryRadiantTracker();
        tracker.ObserveClock(nowHours);
        var walk = new StoryManagerWalk(tree, context, tracker, nowHours);
        foreach (var root in tree.Roots)
            if (IsEventRoot(tree, root, eventType) && walk.Visit(root)) break;
        return walk.Runs;
    }

    public static bool HasEvent(StoryManagerTree tree, uint eventType)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Roots.Any(root => IsEventRoot(tree, root, eventType));
    }

    private static bool IsEventRoot(StoryManagerTree tree, int index, uint eventType) =>
        index >= 0 && index < tree.Nodes.Count && tree.Nodes[index].IsEvent && tree.Nodes[index].EventType == eventType;
}
