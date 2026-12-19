namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

public sealed class StoryManagerRadiantTests
{
    private static readonly FormKey QuestA = new("Fallout4.esm", 0x800u);
    private static readonly FormKey QuestB = new("Fallout4.esm", 0x801u);
    private static readonly FormKey QuestC = new("Fallout4.esm", 0x802u);

    private static StoryDispatchContext Context(Func<int>? chooser = null, Func<FormKey, bool>? running = null,
        Func<StoryTreeNode, IReadOnlyList<QuestStoredCondition>, RuleVerdict>? verdict = null) => new(
        verdict ?? ((_, _) => RuleVerdict.True),
        running ?? (_ => false),
        chooser ?? (() => 0));

    private static StoryTreeNode Conditioned() => StoryTreeNode.Branch(new[] { 2 },
        new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), true));

    [Fact]
    public void EventTraversesBranchToQuestNode()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        var runs = StoryManagerRadiant.Dispatch(tree, 7, Context());

        Assert.Single(runs);
        Assert.Equal(QuestA, runs[0].Quest);
        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 8, Context()));
    }

    [Fact]
    public void EventWithNoMatchingRootDispatchesNothing()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void BranchConditionFalseBlocksQuest()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            Conditioned(),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7,
            Context(verdict: (_, _) => RuleVerdict.False)));
        Assert.Single(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void UnsupportedConditionBlocksQuest()
    {
        var node = StoryTreeNode.Branch(new[] { 2 },
            new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), false));
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            node,
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void UnevaluableConditionBlocksQuest()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            Conditioned(),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7,
            Context(verdict: (_, _) => RuleVerdict.Unevaluable)));
    }

    [Fact]
    public void QuestNodeConditionFalseBlocksQuest()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) },
                new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), true)),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7,
            Context(verdict: (_, _) => RuleVerdict.False)));
    }

    [Fact]
    public void NumQuestsToRunLimitsRandomSelection()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[]
            {
                new StoryQuestEntry(QuestA, null),
                new StoryQuestEntry(QuestB, null),
                new StoryQuestEntry(QuestC, null),
            }, numToRun: 1),
        }, new[] { 0 });

        var runs = StoryManagerRadiant.Dispatch(tree, 7, Context(chooser: () => 1));

        Assert.Single(runs);
        Assert.Equal(QuestB, runs[0].Quest);
    }

    [Fact]
    public void DefaultSelectsEveryEligibleQuest()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[]
            {
                new StoryQuestEntry(QuestA, null),
                new StoryQuestEntry(QuestB, null),
            }),
        }, new[] { 0 });

        Assert.Equal(2, StoryManagerRadiant.Dispatch(tree, 7, Context()).Count);
    }

    [Fact]
    public void MaxConcurrentQuestsCapsSelection()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[]
            {
                new StoryQuestEntry(QuestA, null),
                new StoryQuestEntry(QuestB, null),
            }, maxConcurrent: 1),
        }, new[] { 0 });

        Assert.Single(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void RunningQuestIsExcluded()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[]
            {
                new StoryQuestEntry(QuestA, null),
                new StoryQuestEntry(QuestB, null),
            }),
        }, new[] { 0 });

        var runs = StoryManagerRadiant.Dispatch(tree, 7, Context(running: quest => quest == QuestA));

        Assert.Single(runs);
        Assert.Equal(QuestB, runs[0].Quest);
    }

    [Fact]
    public void UnresolvedLinkBlocksSubtree()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2 }, unresolved: 1),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void CycleDoesNotLoop()
    {
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 1 }),
        }, new[] { 0 });

        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 7, Context()));
    }

    [Fact]
    public void CooldownBlocksRestartWithinHours()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NoteStarted(QuestA, 10);

        Assert.True(tracker.InCooldown(QuestA, 24, 20));
        Assert.False(tracker.InCooldown(QuestA, 24, 35));
        Assert.False(tracker.InCooldown(QuestA, null, 20));
    }

    [Fact]
    public void GroupConcurrencyBlocksExtraStarts()
    {
        var tracker = new StoryRadiantTracker();
        tracker.RegisterGroup(QuestA, "group");
        tracker.RegisterGroup(QuestB, "group");
        tracker.NoteStarted(QuestA, 0);

        Assert.True(tracker.GroupFull(QuestB, 1));
        tracker.NoteFinished(QuestA);
        Assert.False(tracker.GroupFull(QuestB, 1));
    }

    [Fact]
    public void QueueUpgradesToRadiantTree()
    {
        var queue = new StoryEventQueue();
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, 48) }),
        }, new[] { 0 });

        Assert.True(queue.Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(), Context()));

        var started = new List<string>();
        queue.Drain(quest => { started.Add(quest); return true; }, (_, _, _) => { });

        Assert.Equal(new[] { QuestA.ToString() }, started);
    }

    [Fact]
    public void DrainSendsTheQuestScriptHandlerNameAndArguments()
    {
        var queue = new StoryEventQueue();
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });
        var made = PapyrusValue.FromInt(5);
        var bench = PapyrusValue.FromInt(1);
        var location = PapyrusValue.FromInt(9);
        queue.Enqueue(tree, 7, "OnCraftItem",
            new[] { bench, PapyrusValue.None, PapyrusValue.None, PapyrusValue.None, PapyrusValue.None, made, location }, Context());

        var sent = new List<(string Name, IReadOnlyList<PapyrusValue> Arguments)>();
        queue.Drain(_ => true, (_, name, arguments) => sent.Add((name, arguments)));

        var craft = Assert.Single(sent);
        Assert.Equal("OnStoryCraftItem", craft.Name);
        Assert.Equal(new[] { bench, location, made }, craft.Arguments);
    }

    [Fact]
    public void QueueRejectsWhenNoQuestEligible()
    {
        var queue = new StoryEventQueue();
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
        }, new[] { 0 });

        Assert.False(queue.Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(),
            Context(running: _ => true)));
    }

    [Fact]
    public void RadiantAliasFillResolvesSpecificReference()
    {
        var resolver = new QuestAliasResolver(
            _ => new[] { new AliasFillDef(QuestA.ToString(), 3, true, "000999:Fallout4.esm") },
            fill => fill.Target);

        Assert.Equal("000999:Fallout4.esm", resolver.Resolve(QuestA.ToString(), 3));
    }

    [Fact]
    public void CooldownFailsClosedWhenClockIsNaN()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NoteStarted(QuestA, 10);

        Assert.True(tracker.InCooldown(QuestA, 24, double.NaN));
    }

    [Fact]
    public void QueueEnforcesGroupConcurrencyAcrossSharedTracker()
    {
        var tracker = new StoryRadiantTracker();
        var queue = new StoryEventQueue(tracker);
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, maxConcurrent: 1),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, null) }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestB, null) }),
        }, new[] { 0 });
        StoryManagerRadiant.RegisterGroups(tree, tracker);

        Assert.True(queue.Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(), Context()));

        var started = new List<string>();
        queue.Drain(quest => { started.Add(quest); return true; }, (_, _, _) => { }, null, null, 1.0);

        Assert.Single(started);
        Assert.Equal(QuestA.ToString(), started[0]);

        queue.Clear();
        Assert.True(tracker.GroupFull(QuestB, 1));

        tracker.NoteFinished(QuestA);
        Assert.True(queue.Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(),
            Context(running: q => q == QuestA)));
        queue.Drain(quest => { started.Add(quest); return true; }, (_, _, _) => { }, null, null, 2.0);
        Assert.Equal(new[] { QuestA.ToString(), QuestB.ToString() }, started);
    }

    [Fact]
    public void CooldownsAndRunningQuestsSurviveSaveAndLoad()
    {
        var saved = new StoryRadiantTracker();
        saved.NoteStarted(QuestA, 10);
        saved.NoteStarted(QuestB, double.NaN);

        var loaded = new StoryRadiantTracker();
        loaded.RegisterGroup(QuestA, "group");
        loaded.RegisterGroup(QuestB, "group");
        loaded.Apply(saved.Sections());

        Assert.True(loaded.InCooldown(QuestA, 24, 20));
        Assert.False(loaded.InCooldown(QuestA, 24, 35));
        Assert.True(loaded.InCooldown(QuestB, 24, 1000));
        Assert.True(loaded.GroupFull(QuestA, 2));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.False(loaded.InCooldown(QuestA, 24, 20));
        Assert.False(loaded.GroupFull(QuestA, 1));
        Assert.Empty(loaded.Sections());
    }

    [Fact]
    public void RadiantAliasFillForcedEventReferenceWins()
    {
        var resolver = new QuestAliasResolver(
            _ => new[] { new AliasFillDef(QuestA.ToString(), 3, false, "000001:Fallout4.esm") },
            _ => null);
        resolver.ForceRefTo(QuestA.ToString(), 3, "000777:Fallout4.esm");

        Assert.Equal("000777:Fallout4.esm", resolver.Resolve(QuestA.ToString(), 3));
    }
}
}
