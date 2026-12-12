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
    private const byte FlagsNeedingMoreContext = 0x02 | 0x08 | 0x10;
    private static readonly ushort? GetGlobalValue = Radicle.Interop.ConditionFunctions.Id("GetGlobalValue");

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
            var value = row.Function == GetGlobalValue && (row.FlagsByte & FlagsNeedingMoreContext) == 0 ? global((uint)row.Param1) : null;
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
    private sealed record Pending(string Quest, string EventName, PapyrusValue[] Arguments, long Token);
    private readonly Queue<Pending> _pending = new();

    public bool Enqueue(StoryManagerStoredTree tree, uint eventType, string eventName, IReadOnlyList<PapyrusValue> arguments, long token = 0)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        if (StoryEventRouting.FindSingleQuest(tree, eventType) is not { } quest) return false;
        _pending.Enqueue(new Pending(quest.ToString(), eventName, arguments.ToArray(), token));
        return true;
    }

    public int Drain(Func<string, bool> startNew, Action<string, string, IReadOnlyList<PapyrusValue>> send, Action<long, bool>? completed = null)
    {
        ArgumentNullException.ThrowIfNull(startNew);
        ArgumentNullException.ThrowIfNull(send);
        int sent = 0;
        int count = _pending.Count;
        for (int i = 0; i < count; i++)
        {
            var pending = _pending.Dequeue();
            var started = startNew(pending.Quest);
            if (started)
            {
                send(pending.Quest, pending.EventName, pending.Arguments);
                sent++;
            }
            if (pending.Token != 0) completed?.Invoke(pending.Token, started);
        }
        return sent;
    }

    public IReadOnlyList<long> Clear()
    {
        var waiting = _pending.Where(pending => pending.Token != 0).Select(pending => pending.Token).ToArray();
        _pending.Clear();
        return waiting;
    }
}
