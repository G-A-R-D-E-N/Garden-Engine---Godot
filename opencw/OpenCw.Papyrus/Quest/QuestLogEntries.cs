using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vm;
using QuestScope = Radicle.Interop.Native.QuestScope;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public readonly record struct QuestLogPick(int Entry, byte Flags = 0, bool HasText = false);

public sealed class QuestLogPicks(IReadOnlyList<QuestLogPick> entries)
{
    public IReadOnlyList<QuestLogPick> Entries { get; } = entries;

    public int FirstEntry => Entries.Count == 0 ? -1 : Entries[0].Entry;

    public bool Holds(int entry) => Entries.Any(pick => pick.Entry == entry);

    public static implicit operator QuestLogPicks(int entry) => new(entry < 0 ? [] : [new QuestLogPick(entry)]);
}

public static class QuestLogEntries
{
    public static int? Select(IRecordEnvironment env, FormKey quest, int stage, Func<FormKey, double?> global,
        LiveStateStore? store = null, Func<int, string?>? alias = null, QuestConditionFill? fill = null) =>
        Passing(env, quest, stage, global, store, alias, fill)?.FirstEntry;

    // Invariant: an entry that cannot be evaluated fails the selection only while no earlier entry has passed.
    public static QuestLogPicks? Passing(IRecordEnvironment env, FormKey quest, int stage, Func<FormKey, double?> global,
        LiveStateStore? store = null, Func<int, string?>? alias = null, QuestConditionFill? fill = null)
    {
        if (env.Winner(quest) is not { } record || env.ReadQuestStructure(quest) is not { } read)
            throw new InvalidOperationException($"Unable to read quest structure for {quest}.");
        var live = store ?? new LiveStateStore();
        var context = new QuestConditionContext(live, global, alias, fill);
        return SelectBy(read.Structure, stage, conditions => QuestConditions.Verdict(env, record, quest, conditions, context));
    }

    public static int? Select(QuestStoredStructure structure, int stage, Func<uint, double?> global) =>
        Passing(structure, stage, global)?.FirstEntry;

    public static QuestLogPicks? Passing(QuestStoredStructure structure, int stage, Func<uint, double?> global) =>
        SelectBy(structure, stage, conditions => Verdict(conditions, global));

    private static QuestLogPicks? SelectBy(QuestStoredStructure structure, int stage, Func<IReadOnlyList<QuestStoredCondition>, RuleVerdict> verdictOf)
    {
        var position = -1;
        for (var i = 0; i < structure.Stages.Count && position < 0; i++)
            if (structure.Stages[i].Index == stage) position = i;
        if (position < 0) throw new InvalidOperationException($"Quest stage {stage} was not found.");
        var logs = structure.Stages[position].Logs;
        if (logs.Count == 0) return null;
        var picks = new List<QuestLogPick>();
        for (var entry = 0; entry < logs.Count; entry++)
        {
            var list = structure.ConditionLists.FirstOrDefault(candidate => candidate.Scope == QuestScope.LogEntry
                && candidate.Primary == (nuint)position && candidate.Secondary == (nuint)entry);
            if (list is { Conditions.Count: > 0 })
            {
                var verdict = list.Supported ? verdictOf(list.Conditions) : RuleVerdict.Unevaluable;
                if (verdict == RuleVerdict.Unevaluable)
                {
                    var reason = $"Unable to evaluate log conditions for quest stage {stage}, entry {entry}.";
                    if (picks.Count == 0) throw new InvalidOperationException(reason);
                    global::OpenCommonwealth.Core.GardenLog.Warn($"[Quest] {reason} The entry is left out.");
                }
                if (verdict != RuleVerdict.True) continue;
            }
            picks.Add(new(entry, logs[entry].Flags, logs[entry].Text is { StringId: > 0 } or { StringId: null, InlineBytes.Length: > 0 }));
        }
        return new(picks);
    }

    private static RuleVerdict Verdict(IReadOnlyList<QuestStoredCondition> conditions, Func<uint, double?> global)
    {
        var values = new ConditionInput[conditions.Count];
        for (var i = 0; i < conditions.Count; i++)
        {
            var row = conditions[i];
            var rule = new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
            var value = row.Function == QuestConditions.GetGlobalValue && (row.FlagsByte & QuestConditions.FlagsNeedingMoreContext) == 0 ? global((uint)row.Param1) : null;
            values[i] = RadicleCtdaAdapter.Input(rule, value, () => global(row.ComparisonRaw));
        }
        var rules = conditions.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        try { return RadicleCtdaAdapter.Evaluate(rules, values).Verdict; }
        catch (RadicleException) { return RuleVerdict.Unevaluable; }
    }
}

public static class StoryEventRouting
{
    public static FormKey? FindSingleQuest(StoryManagerStoredTree tree, uint eventType)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.Roots.Any(index => index < 0 || index >= tree.Nodes.Count || tree.Nodes[index].ParentIndex is not null || tree.Nodes[index].ParentNode is not null)) return null;
        var rootKeys = new HashSet<FormKey>();
        foreach (var root in tree.Roots)
        {
            var node = tree.Nodes[root];
            if ((node.PreviousNode is { } previous && !rootKeys.Contains(previous)) || !rootKeys.Add(node.Key)) return null;
        }
        var roots = tree.Roots.Where(index => index >= 0 && index < tree.Nodes.Count
            && tree.Nodes[index].Kind == Radicle.Interop.Native.StoryManagerNodeKind.Event
            && tree.Nodes[index].EventType == eventType).ToArray();
        if (roots.Length != 1) return null;
        var seen = new HashSet<int>();
        var index = roots[0];
        while (true)
        {
            if (index < 0 || index >= tree.Nodes.Count || !seen.Add(index)) return null;
            var node = tree.Nodes[index];
            if (node.UnresolvedLinkCount != 0 || node.Conditions.Count != 0
                || (node.Flags & ~StoryManagerNodeFlags.WarnIfNoChildQuestStarted) != 0
                || node.MaxConcurrentQuests is not null || node.NumQuestsToRun is not null
                || node.HoursUntilReset is not null) return null;
            if (node.Kind == Radicle.Interop.Native.StoryManagerNodeKind.Quest)
            {
                if (node.Children.Count != 0 || node.Quests.Count != 1 || node.Quests[0].HoursUntilReset is not null) return null;
                return node.Quests[0].Quest;
            }
            if (index != roots[0] && node.Kind != Radicle.Interop.Native.StoryManagerNodeKind.Branch) return null;
            if (node.Children.Count != 1) return null;
            var child = node.Children[0];
            if (child < 0 || child >= tree.Nodes.Count || tree.Nodes[child].ParentIndex != index
                || tree.Nodes[child].ParentNode != node.Key || tree.Nodes[child].PreviousNode is not null) return null;
            index = child;
        }
    }
}

public sealed class StoryEventQueue
{
    private sealed record Pending(uint EventType, string EventName, PapyrusValue[] Arguments, long Token, Func<double, IReadOnlyList<string>> Walk);
    private readonly Queue<Pending> _pending = new();
    private StoryRadiantTracker _tracker;

    public StoryEventQueue(StoryRadiantTracker? tracker = null) => _tracker = tracker ?? new StoryRadiantTracker();

    public StoryRadiantTracker Tracker => _tracker;

    public StoryEventData? Dispatching { get; private set; }

    public void UseTracker(StoryRadiantTracker tracker) => _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));

    public bool Enqueue(StoryManagerTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, StoryDispatchContext context, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(context);
        if (!StoryManagerRadiant.HasEvent(tree, eventType)) return false;
        _pending.Enqueue(new Pending(eventType, eventName, arguments.ToArray(), token, nowHours =>
            StoryManagerRadiant.Dispatch(tree, eventType, context, _tracker, nowHours)
                .Select(run => run.Quest.ToString()).ToArray()));
        return true;
    }

    public bool Enqueue(StoryManagerStoredTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (StoryEventRouting.FindSingleQuest(tree, eventType) is not { } quest) return false;
        string[] picks = [quest.ToString()];
        _pending.Enqueue(new Pending(eventType, eventName, arguments.ToArray(), token, _ => picks));
        return true;
    }

    public int Drain(Func<string, bool> startNew, Action<string, string, IReadOnlyList<PapyrusValue>> send, Action<long, bool>? completed = null) =>
        Drain(startNew, send, completed, null, double.NaN);

    public int Drain(Func<string, bool> startNew, Action<string, string, IReadOnlyList<PapyrusValue>> send,
        Action<long, bool>? completed, Func<string, bool>? isRunning, double nowHours)
    {
        ArgumentNullException.ThrowIfNull(startNew);
        ArgumentNullException.ThrowIfNull(send);
        int sent = 0;
        _tracker.ObserveClock(nowHours);
        int count = _pending.Count;
        var answers = new List<(long Token, bool Started)>();
        for (int i = 0; i < count; i++)
        {
            var pending = _pending.Dequeue();
            var started = false;
            var (name, arguments) = Handler(pending.EventName, pending.Arguments);
            Dispatching = StoryEventData.From(pending.EventType, arguments);
            try
            {
                foreach (var pick in Walk(pending, nowHours))
                {
                    if (!TryStart(pick, startNew, isRunning)) continue;
                    send(pick, name, arguments);
                    started = true;
                    sent++;
                }
            }
            finally { Dispatching = null; }
            if (pending.Token != 0) answers.Add((pending.Token, started));
        }
        foreach (var (token, started) in answers) completed?.Invoke(token, started);
        return sent;
    }

    private static IReadOnlyList<string> Walk(Pending pending, double nowHours)
    {
        try { return pending.Walk(nowHours); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            global::OpenCommonwealth.Core.GardenLog.Warn($"[Quest] story event {pending.EventName} was not dispatched: {error.Message}");
            return Array.Empty<string>();
        }
    }

    private static (string Name, PapyrusValue[] Arguments) Handler(string eventName, PapyrusValue[] a) => eventName switch
    {
        "OnLocationChange" when a.Length >= 3 => ("OnStoryChangeLocation", [a[2], a[1], a[0]]),
        "OnCraftItem" when a.Length >= 6 => ("OnStoryCraftItem", [a[0], a.Length >= 7 ? a[6] : PapyrusValue.None, a[5]]),
        _ => (eventName, a),
    };

    private static bool TryStart(string pick, Func<string, bool> startNew, Func<string, bool>? isRunning) =>
        isRunning?.Invoke(pick) != true && startNew(pick);

    public IReadOnlyList<long> Clear()
    {
        var waiting = _pending.Where(pending => pending.Token != 0).Select(pending => pending.Token).Distinct().ToArray();
        _pending.Clear();
        return waiting;
    }
}
