using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    int UnresolvedLinkCount = 0);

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
        StoryNodeCondition? conditions = null, int unresolved = 0) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Event, eventType, default, unresolved),
            children, Array.Empty<StoryQuestEntry>(), conditions, new StoryNodeLimits());

    public static StoryTreeNode Branch(IReadOnlyList<int> children, StoryNodeCondition? conditions = null,
        uint? maxConcurrent = null, uint? numToRun = null, double? hoursUntilReset = null, int unresolved = 0) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Branch, 0, default, unresolved),
            children, Array.Empty<StoryQuestEntry>(), conditions,
            new StoryNodeLimits(maxConcurrent, numToRun, hoursUntilReset));

    public static StoryTreeNode Quest(IReadOnlyList<StoryQuestEntry> quests, StoryNodeCondition? conditions = null,
        uint? maxConcurrent = null, uint? numToRun = null, double? hoursUntilReset = null, int unresolved = 0) =>
        new(new StoryNodeHeader(StoryTreeNodeKind.Quest, 0, default, unresolved),
            Array.Empty<int>(), quests, conditions,
            new StoryNodeLimits(maxConcurrent, numToRun, hoursUntilReset));
}

public sealed record StoryManagerTree(IReadOnlyList<StoryTreeNode> Nodes, IReadOnlyList<int> Roots);

public sealed record StoryDispatchContext(
    Func<StoryTreeNode, IReadOnlyList<QuestStoredCondition>, RuleVerdict> Verdict,
    Func<FormKey, bool> IsRunning,
    Func<int> Chooser);

public sealed record StoryQuestRun(FormKey Quest, double? HoursUntilReset, uint? MaxConcurrentQuests = null);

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

    public static void RegisterGroups(StoryManagerTree tree, StoryRadiantTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(tracker);
        foreach (var root in tree.Roots)
            if (ValidIndex(tree, root)) RegisterGroupNode(tree, root, null, tracker, new HashSet<int>());
    }

    private static void RegisterGroupNode(StoryManagerTree tree, int index, int? groupNode,
        StoryRadiantTracker tracker, HashSet<int> visited)
    {
        if (!visited.Add(index)) return;
        var node = tree.Nodes[index];
        var nextGroup = node.MaxConcurrentQuests is not null ? index : groupNode;
        if (node.IsQuest)
        {
            var groupId = nextGroup is { } id ? $"node:{id}" : $"node:{index}";
            foreach (var entry in node.Quests) tracker.RegisterGroup(entry.Quest, groupId);
            return;
        }
        foreach (var child in node.Children)
            if (ValidIndex(tree, child)) RegisterGroupNode(tree, child, nextGroup, tracker, visited);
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
            new StoryNodeHeader(kind, node.EventType ?? 0u, node.Flags, node.UnresolvedLinkCount),
            node.Children.ToArray(),
            quests,
            node.Conditions.Count == 0 ? null : new StoryNodeCondition(node.Conditions.ToArray(), true),
            new StoryNodeLimits(node.MaxConcurrentQuests, node.NumQuestsToRun, node.HoursUntilReset));
    }

    public static IReadOnlyList<StoryQuestRun> Dispatch(StoryManagerTree tree, uint eventType, StoryDispatchContext context)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(context);
        var runs = new List<StoryQuestRun>();
        foreach (var root in tree.Roots)
        {
            if (!ValidIndex(tree, root) || !tree.Nodes[root].IsEvent || tree.Nodes[root].EventType != eventType) continue;
            DispatchNode(tree, root, null, context, runs, new HashSet<int>());
        }
        return runs.OrderBy(run => run.Quest.ToString(), StringComparer.Ordinal).ToArray();
    }

    private static void DispatchNode(StoryManagerTree tree, int index, uint? inheritedMaxConcurrent,
        StoryDispatchContext context, List<StoryQuestRun> runs, HashSet<int> visited)
    {
        if (!visited.Add(index) || !Valid(tree.Nodes[index]) || !ConditionsPass(tree.Nodes[index], context)) return;
        var node = tree.Nodes[index];
        var maxConcurrent = CombineMaxConcurrent(inheritedMaxConcurrent, node.MaxConcurrentQuests);
        if (node.IsQuest)
        {
            AddQuestRuns(node, maxConcurrent, context, runs);
            return;
        }
        foreach (var child in node.Children)
            if (ValidIndex(tree, child)) DispatchNode(tree, child, maxConcurrent, context, runs, visited);
    }

    private static uint? CombineMaxConcurrent(uint? inherited, uint? current) =>
        inherited is { } a && current is { } b ? Math.Min(a, b) : current ?? inherited;

    private static void AddQuestRuns(StoryTreeNode node, uint? maxConcurrent, StoryDispatchContext context, List<StoryQuestRun> runs)
    {
        var eligible = Eligible(node, context);
        if (eligible.Count == 0) return;
        foreach (var entry in Pick(node, maxConcurrent, eligible, context))
            runs.Add(new StoryQuestRun(entry.Quest, entry.HoursUntilReset ?? node.HoursUntilReset, maxConcurrent));
    }

    private static List<StoryQuestEntry> Eligible(StoryTreeNode node, StoryDispatchContext context) =>
        node.Quests.Where(entry => !context.IsRunning(entry.Quest)).ToArray().ToList();

    private static IReadOnlyList<StoryQuestEntry> Pick(StoryTreeNode node, uint? maxConcurrent, List<StoryQuestEntry> eligible, StoryDispatchContext context)
    {
        var take = Take(node, maxConcurrent, eligible.Count);
        if (take <= 0) return Array.Empty<StoryQuestEntry>();
        if (take >= eligible.Count) return eligible;
        var first = Math.Clamp(context.Chooser(), 0, eligible.Count - 1);
        var picked = new List<StoryQuestEntry>(take);
        for (var i = 0; i < take; i++) picked.Add(eligible[(first + i) % eligible.Count]);
        return picked;
    }

    private static int Take(StoryTreeNode node, uint? maxConcurrent, int eligible)
    {
        var want = node.NumQuestsToRun is { } count ? (int)Math.Min(count, (uint)eligible) : eligible;
        if (maxConcurrent is { } max) want = Math.Min(want, (int)Math.Min(max, (uint)eligible));
        return Math.Clamp(want, 0, eligible);
    }

    private static bool ConditionsPass(StoryTreeNode node, StoryDispatchContext context)
    {
        if (node.Conditions is null) return true;
        if (!node.Conditions.Supported) return false;
        return context.Verdict(node, node.Conditions.Conditions) == RuleVerdict.True;
    }

    private static bool Valid(StoryTreeNode node) => node.UnresolvedLinkCount == 0;

    private static bool ValidIndex(StoryManagerTree tree, int index) => index >= 0 && index < tree.Nodes.Count;
}

public sealed class StoryRadiantTracker
{
    public const string SectionName = "quests.storycooldowns.json";

    private readonly Dictionary<string, double> _lastStart = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _groupOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);

    public void RegisterGroup(FormKey quest, string? group)
    {
        if (string.IsNullOrWhiteSpace(group)) return;
        _groupOf[quest.ToString()] = group;
    }

    public bool GroupFull(FormKey quest, uint? maxConcurrent)
    {
        if (maxConcurrent is not { } max) return false;
        return _groupOf.TryGetValue(quest.ToString(), out var group)
            && _running.Count(other => _groupOf.TryGetValue(other, out var its) && string.Equals(its, group, StringComparison.OrdinalIgnoreCase)) >= max;
    }

    public bool InCooldown(FormKey quest, double? hoursUntilReset, double now)
    {
        if (hoursUntilReset is not { } hours || hours <= 0) return false;
        if (!_lastStart.TryGetValue(quest.ToString(), out var last)) return false;
        if (double.IsNaN(now) || double.IsNaN(last)) return true;
        return now - last < hours;
    }

    public void NoteStarted(FormKey quest, double now)
    {
        var key = quest.ToString();
        if (!double.IsNaN(now) || !_lastStart.ContainsKey(key)) _lastStart[key] = now;
        _running.Add(key);
    }

    public void NoteFinished(FormKey quest)
    {
        _running.Remove(quest.ToString());
    }

    public void Clear()
    {
        _lastStart.Clear();
        _groupOf.Clear();
        _running.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>();
        if (_lastStart.Count == 0 && _running.Count == 0) return sections;
        var starts = new JsonObject(_lastStart.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key, double.IsFinite(pair.Value) ? (JsonNode?)JsonValue.Create(pair.Value) : null)));
        var running = new JsonArray(_running.OrderBy(quest => quest, StringComparer.OrdinalIgnoreCase)
            .Select(quest => (JsonNode?)JsonValue.Create(quest)).ToArray());
        sections[SectionName] = Encoding.UTF8.GetBytes(new JsonObject { ["lastStart"] = starts, ["running"] = running }.ToJsonString());
        return sections;
    }

    // A null start time is one taken without a game clock; it reads back as NaN so the cooldown stays closed.
    public static (IReadOnlyDictionary<string, double> LastStart, IReadOnlyList<string> Running) Parse(IReadOnlyDictionary<string, byte[]> saved)
    {
        var starts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var running = new List<string>();
        if (!saved.TryGetValue(SectionName, out var payload)) return (starts, running);
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload))!.AsObject();
            foreach (var (quest, hours) in root["lastStart"]!.AsObject())
                starts[quest] = hours?.GetValue<double>() ?? double.NaN;
            foreach (var quest in root["running"]!.AsArray())
                running.Add(quest!.GetValue<string>());
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw new FormatException("story cooldowns are not readable", error);
        }
        return (starts, running);
    }

    // Groups come from the story tree, not the save, so they are kept.
    public void Apply(IReadOnlyDictionary<string, byte[]> saved)
    {
        var (starts, running) = Parse(saved);
        _lastStart.Clear();
        _running.Clear();
        foreach (var (quest, hours) in starts) _lastStart[quest] = hours;
        _running.UnionWith(running);
    }
}
