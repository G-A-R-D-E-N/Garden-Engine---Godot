using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus.Quest;

internal sealed class StoryManagerWalk(StoryManagerTree tree, StoryDispatchContext context, StoryRadiantTracker tracker, double nowHours)
{
    private readonly HashSet<int> _visited = new();
    private readonly StoryQuestPicker _picker = new(context, tracker, nowHours);

    public IReadOnlyList<StoryQuestRun> Runs => _picker.Runs;

    public bool Visit(int index)
    {
        if (index < 0 || index >= tree.Nodes.Count || !_visited.Add(index)) return false;
        var node = tree.Nodes[index];
        if (node.UnresolvedLinkCount != 0) return false;
        var id = node.Header.Key.Plugin is { Length: > 0 } ? node.Header.Key.ToString() : $"#{index}";
        bool Full() => StoryNodeCapacity.Full(tree, context.CountsTowardLimit ?? context.IsRunning, index);
        if (Full() || !ConditionsPass(node)) return false;
        return node.IsQuest ? _picker.Visit(node, id, Full) : VisitChildren(node);
    }

    private bool VisitChildren(StoryTreeNode node)
    {
        var remaining = node.Children.ToList();
        while (remaining.Count > 0)
            if (Visit(_picker.Take(node, remaining))) return true;
        return false;
    }

    private bool ConditionsPass(StoryTreeNode node)
    {
        if (node.Conditions is null) return true;
        if (!node.Conditions.Supported) return false;
        return context.Verdict(node, node.Conditions.Conditions) == RuleVerdict.True;
    }
}

internal static class StoryNodeCapacity
{
    public static bool Full(StoryManagerTree tree, Func<FormKey, bool> counts, int index) =>
        tree.Nodes[index].MaxConcurrentQuests is { } max && max > 0 && Count(tree, counts, index, new HashSet<int>()) >= max;

    private static long Count(StoryManagerTree tree, Func<FormKey, bool> counts, int index, HashSet<int> path)
    {
        if (index < 0 || index >= tree.Nodes.Count || !path.Add(index)) return 0;
        var node = tree.Nodes[index];
        var total = (long)node.Quests.Count(entry => counts(entry.Quest));
        foreach (var child in node.Children) total += Count(tree, counts, child, path);
        path.Remove(index);
        return total;
    }
}
