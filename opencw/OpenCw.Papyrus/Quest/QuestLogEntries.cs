using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vm;
using QuestScope = Radicle.Interop.Native.QuestScope;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public static class QuestLogEntries
{
    public static int? Select(IRecordEnvironment env, FormKey quest, int stage, Func<FormKey, double?> global,
        LiveStateStore? store = null, Func<int, string?>? alias = null, QuestConditionFill? fill = null)
    {
        if (env.Winner(quest) is not { } record || env.ReadQuestStructure(quest) is not { } read)
            throw new InvalidOperationException($"Unable to read quest structure for {quest}.");
        var live = store ?? new LiveStateStore();
        var context = new QuestConditionContext(live, global, alias, fill);
        return SelectBy(read.Structure, stage, conditions => QuestConditions.Verdict(env, record, quest, conditions, context));
    }

    public static int? Select(QuestStoredStructure structure, int stage, Func<uint, double?> global) =>
        SelectBy(structure, stage, conditions => Verdict(conditions, global));

    private static int? SelectBy(QuestStoredStructure structure, int stage, Func<IReadOnlyList<QuestStoredCondition>, RuleVerdict> verdictOf)
    {
        var position = -1;
        for (var i = 0; i < structure.Stages.Count && position < 0; i++)
            if (structure.Stages[i].Index == stage) position = i;
        if (position < 0) throw new InvalidOperationException($"Quest stage {stage} was not found.");
        if (structure.Stages[position].Logs.Count == 0) return null;
        for (var entry = 0; entry < structure.Stages[position].Logs.Count; entry++)
        {
            var list = structure.ConditionLists.FirstOrDefault(candidate => candidate.Scope == QuestScope.LogEntry
                && candidate.Primary == (nuint)position && candidate.Secondary == (nuint)entry);
            if (list is null || list.Conditions.Count == 0) return entry;
            if (!list.Supported) throw new InvalidOperationException($"Unsupported log conditions for quest stage {stage}, entry {entry}.");
            var verdict = verdictOf(list.Conditions);
            if (verdict == RuleVerdict.Unevaluable) throw new InvalidOperationException($"Unable to evaluate log conditions for quest stage {stage}, entry {entry}.");
            if (verdict == RuleVerdict.True) return entry;
        }
        return -1;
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
    private sealed record Pending(string Quest, string EventName, PapyrusValue[] Arguments, long Token, double? HoursUntilReset, uint? MaxConcurrentQuests);
    private readonly Queue<Pending> _pending = new();
    private StoryRadiantTracker _tracker;

    public StoryEventQueue(StoryRadiantTracker? tracker = null) => _tracker = tracker ?? new StoryRadiantTracker();

    public StoryRadiantTracker Tracker => _tracker;

    public void UseTracker(StoryRadiantTracker tracker) => _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));

    public bool Enqueue(StoryManagerTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, StoryDispatchContext context, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(context);
        var runs = StoryManagerRadiant.Dispatch(tree, eventType, context);
        if (runs.Count == 0) return false;
        foreach (var run in runs)
            _pending.Enqueue(new Pending(run.Quest.ToString(), eventName, arguments.ToArray(), token, run.HoursUntilReset, run.MaxConcurrentQuests));
        return true;
    }

    public bool Enqueue(StoryManagerStoredTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (StoryEventRouting.FindSingleQuest(tree, eventType) is not { } quest) return false;
        _pending.Enqueue(new Pending(quest.ToString(), eventName, arguments.ToArray(), token, null, null));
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
        int count = _pending.Count;
        var tokenOrder = new List<long>();
        var tokenStarted = new Dictionary<long, bool>();
        for (int i = 0; i < count; i++)
        {
            var pending = _pending.Dequeue();
            var started = TryStart(pending, startNew, isRunning, nowHours);
            if (started)
            {
                var (name, arguments) = Handler(pending.EventName, pending.Arguments);
                send(pending.Quest, name, arguments);
                sent++;
            }
            if (pending.Token != 0)
            {
                if (!tokenStarted.TryGetValue(pending.Token, out var anyStarted)) tokenOrder.Add(pending.Token);
                tokenStarted[pending.Token] = anyStarted || started;
            }
        }
        foreach (var token in tokenOrder) completed?.Invoke(token, tokenStarted[token]);
        return sent;
    }

    private static (string Name, PapyrusValue[] Arguments) Handler(string eventName, PapyrusValue[] a) => eventName switch
    {
        "OnLocationChange" when a.Length >= 3 => ("OnStoryChangeLocation", [a[2], a[1], a[0]]),
        "OnCraftItem" when a.Length >= 6 => ("OnStoryCraftItem", [a[0], a.Length >= 7 ? a[6] : PapyrusValue.None, a[5]]),
        _ => (eventName, a),
    };

    private bool TryStart(Pending pending, Func<string, bool> startNew, Func<string, bool>? isRunning, double nowHours)
    {
        if (isRunning?.Invoke(pending.Quest) == true) return false;
        if (!StoryManagerRadiant.TryParseFormKey(pending.Quest, out var form)) return startNew(pending.Quest);
        if (_tracker.GroupFull(form, pending.MaxConcurrentQuests)) return false;
        if (_tracker.InCooldown(form, pending.HoursUntilReset, nowHours)) return false;
        if (!startNew(pending.Quest)) return false;
        _tracker.NoteStarted(form, nowHours);
        return true;
    }

    public IReadOnlyList<long> Clear()
    {
        var waiting = _pending.Where(pending => pending.Token != 0).Select(pending => pending.Token).Distinct().ToArray();
        _pending.Clear();
        return waiting;
    }
}
