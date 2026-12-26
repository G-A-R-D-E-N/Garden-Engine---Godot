namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;
using Radicle.Interop;
using Xunit;

public sealed class StoryManagerRadiantTests
{
    private const StoryManagerNodeFlags Random = StoryManagerNodeFlags.Random;
    private const StoryManagerNodeFlags DoAll = StoryManagerNodeFlags.DoAllBeforeRepeating;
    private const StoryManagerNodeFlags Shares = StoryManagerNodeFlags.SharesEvent;
    private const StoryManagerNodeFlags Several = StoryManagerNodeFlags.NumQuestsToRun;

    private static readonly FormKey QuestA = new("Fallout4.esm", 0x800u);
    private static readonly FormKey QuestB = new("Fallout4.esm", 0x801u);
    private static readonly FormKey QuestC = new("Fallout4.esm", 0x802u);
    private static readonly FormKey QuestD = new("Fallout4.esm", 0x803u);

    private static StoryDispatchContext Context(Func<int>? chooser = null, Func<FormKey, bool>? running = null,
        Func<StoryTreeNode, IReadOnlyList<QuestStoredCondition>, RuleVerdict>? verdict = null,
        Func<FormKey, bool>? canStart = null, Func<FormKey, bool>? runOnce = null) => new(
        verdict ?? ((_, _) => RuleVerdict.True),
        running ?? (_ => false),
        chooser ?? (() => 0),
        canStart,
        runOnce);

    private static StoryTreeNode Conditioned() => StoryTreeNode.Branch(new[] { 2 },
        new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), true));

    private static StoryQuestEntry[] Listed(params FormKey[] quests) =>
        quests.Select(quest => new StoryQuestEntry(quest, null)).ToArray();

    private static StoryManagerTree Tree(params StoryTreeNode[] nodes) => new(nodes, new[] { 0 });

    private static StoryManagerTree OneNode(StoryTreeNode quests) => Tree(StoryTreeNode.Event(7, new[] { 1 }), quests);

    private static StoryManagerTree TwoNodes(StoryTreeNode first, StoryTreeNode second) =>
        Tree(StoryTreeNode.Event(7, new[] { 1, 2 }), first, second);

    private static FormKey[] Picks(StoryManagerTree tree, StoryDispatchContext? context = null,
        StoryRadiantTracker? tracker = null, double now = double.NaN) =>
        StoryManagerRadiant.Dispatch(tree, 7, context ?? Context(), tracker, now).Select(run => run.Quest).ToArray();

    private static void Send(StoryEventQueue queue, StoryManagerTree tree, StoryDispatchContext context, long token = 0) =>
        Assert.True(queue.Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(), context, token));

    [Fact]
    public void EventTraversesBranchToQuestNode()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2 }),
            StoryTreeNode.Quest(Listed(QuestA)));

        var run = Assert.Single(StoryManagerRadiant.Dispatch(tree, 7, Context()));

        Assert.Equal(QuestA, run.Quest);
        Assert.Empty(StoryManagerRadiant.Dispatch(tree, 8, Context()));
    }

    [Fact]
    public void EventWithNoMatchingRootDispatchesNothing()
    {
        var tree = Tree(StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Empty(Picks(tree));
        Assert.False(new StoryEventQueue().Enqueue(tree, 7, "OnStoryScript", Array.Empty<PapyrusValue>(), Context()));
    }

    [Fact]
    public void BranchConditionFalseBlocksQuest()
    {
        var tree = Tree(StoryTreeNode.Event(7, new[] { 1 }), Conditioned(), StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Empty(Picks(tree, Context(verdict: (_, _) => RuleVerdict.False)));
        Assert.Single(Picks(tree));
    }

    [Fact]
    public void UnsupportedConditionBlocksQuest()
    {
        var node = StoryTreeNode.Branch(new[] { 2 },
            new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), false));
        var tree = Tree(StoryTreeNode.Event(7, new[] { 1 }), node, StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Empty(Picks(tree));
    }

    [Fact]
    public void UnevaluableConditionBlocksQuest()
    {
        var tree = Tree(StoryTreeNode.Event(7, new[] { 1 }), Conditioned(), StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Empty(Picks(tree, Context(verdict: (_, _) => RuleVerdict.Unevaluable)));
    }

    [Fact]
    public void ZeroLimitMeansUnlimited()
    {
        var root = StoryTreeNode.Event(7, new[] { 1 }) with { Limits = new StoryNodeLimits(0) };
        var tree = Tree(root, StoryTreeNode.Quest(Listed(QuestB, QuestA), maxConcurrent: 0));

        Assert.Equal(new[] { QuestA }, Picks(tree, Context(running: quest => quest == QuestB)));
    }

    [Fact]
    public void FullQuestNodeIsSkippedAndTheSiblingIsTried()
    {
        var tree = TwoNodes(
            StoryTreeNode.Quest(Listed(QuestA, QuestC), maxConcurrent: 1),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(running: quest => quest == QuestC)));
    }

    [Fact]
    public void BranchLimitAddsUpTheRunningEntriesOfItsChildren()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, maxConcurrent: 2),
            StoryTreeNode.Quest(Listed(QuestA, QuestC)),
            StoryTreeNode.Quest(Listed(QuestB, QuestD)));
        var running = new HashSet<FormKey> { QuestC, QuestD };
        var context = Context(running: running.Contains);

        Assert.Empty(Picks(tree, context));
        running.Remove(QuestC);
        Assert.Equal(new[] { QuestA }, Picks(tree, context));
    }

    [Fact]
    public void ABranchCountsAQuestOncePerChildThatListsIt()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, maxConcurrent: 2),
            StoryTreeNode.Quest(Listed(QuestA, QuestC)),
            StoryTreeNode.Quest(Listed(QuestB, QuestC)));

        Assert.Empty(Picks(tree, Context(running: quest => quest == QuestC)));
    }

    [Fact]
    public void PicksOfTheSameWalkDoNotCountAgainstALimit()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), maxConcurrent: 1, numToRun: 2, flags: Several));

        Assert.Equal(new[] { QuestA, QuestB }, Picks(tree));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(null)]
    public void AStoredQuestNumberOfZeroOrNoneStartsOneQuest(uint? stored)
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), numToRun: stored, flags: Several));

        Assert.Equal(new[] { QuestA }, Picks(tree));
    }

    [Fact]
    public void AnUnclockedStartIsStampedEvenWhenDoAllSkipsTheQuest()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NotePicked("#1", QuestA, double.NaN);
        var tree = OneNode(StoryTreeNode.Quest(
            new[] { new StoryQuestEntry(QuestA, 24), new StoryQuestEntry(QuestB, null) }, flags: DoAll));

        Assert.Equal(new[] { QuestB }, Picks(tree, tracker: tracker, now: 100));
        Assert.False(tracker.InCooldown("#1", QuestA, 24, 130));
    }

    [Fact]
    public void FirstSuccessfulSiblingTakesTheEvent()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }),
            StoryTreeNode.Quest(Listed(QuestA)),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestA }, Picks(tree));
    }

    [Fact]
    public void QuestNodeStartsOneQuestByDefault()
    {
        Assert.Equal(new[] { QuestA }, Picks(OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)))));
    }

    [Fact]
    public void QuestThatCannotStartFallsThroughToTheNext()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)));

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(canStart: quest => quest != QuestA)));
    }

    [Fact]
    public void FailedNodeFallsThroughToTheSibling()
    {
        var tree = TwoNodes(StoryTreeNode.Quest(Listed(QuestA)), StoryTreeNode.Quest(Listed(QuestB)));
        var blocked = TwoNodes(
            StoryTreeNode.Quest(Listed(QuestA), new StoryNodeCondition(Array.Empty<QuestStoredCondition>(), true)),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(canStart: quest => quest != QuestA)));
        Assert.Equal(new[] { QuestB }, Picks(blocked,
            Context(verdict: (node, _) => node.IsQuest ? RuleVerdict.False : RuleVerdict.True)));
    }

    [Fact]
    public void AQuestListedTwiceInOneNodeIsTriedOnce()
    {
        var tried = new List<FormKey>();

        var picks = Picks(OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestA, QuestC))),
            Context(canStart: quest => { tried.Add(quest); return quest != QuestA; }));

        Assert.Equal(new[] { QuestC }, picks);
        Assert.Equal(new[] { QuestA, QuestC }, tried);
    }

    [Fact]
    public void ASecondEventNodeOfTheSameTypeIsReachedOnlyWhileTheEventIsStillFree()
    {
        static StoryManagerTree Roots(StoryManagerNodeFlags first) => new(new[]
        {
            StoryTreeNode.Event(7, new[] { 1 }), StoryTreeNode.Quest(Listed(QuestA), flags: first),
            StoryTreeNode.Event(7, new[] { 3 }), StoryTreeNode.Quest(Listed(QuestB)),
        }, new[] { 0, 2 });

        Assert.Equal(new[] { QuestA }, Picks(Roots(default)));
        Assert.Equal(new[] { QuestA, QuestB }, Picks(Roots(Shares)));
        Assert.Equal(new[] { QuestB }, Picks(Roots(default), Context(canStart: quest => quest != QuestA)));
    }

    [Fact]
    public void RunningQuestIsExcluded()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)));

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(running: quest => quest == QuestA)));
    }

    [Fact]
    public void QuestIsTriedOnlyOncePerWalk()
    {
        var tree = TwoNodes(StoryTreeNode.Quest(Listed(QuestA)), StoryTreeNode.Quest(Listed(QuestA, QuestC)));
        var tried = new List<FormKey>();

        var picks = Picks(tree, Context(canStart: quest => { tried.Add(quest); return quest != QuestA; }));

        Assert.Equal(new[] { QuestC }, picks);
        Assert.Equal(new[] { QuestA, QuestC }, tried);
    }

    [Fact]
    public void SharedEventReachesTheSibling()
    {
        var tree = TwoNodes(StoryTreeNode.Quest(Listed(QuestA), flags: Shares), StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestA, QuestB }, Picks(tree));
        Assert.Equal(new[] { QuestB }, Picks(tree, Context(canStart: quest => quest != QuestA)));
    }

    [Fact]
    public void SharedEventReachesTheSiblingOfAParentBranch()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1, 3 }),
            StoryTreeNode.Branch(new[] { 2 }),
            StoryTreeNode.Quest(Listed(QuestA), flags: Shares),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestA, QuestB }, Picks(tree));
    }

    [Fact]
    public void NumberToRunAppliesWithItsFlag()
    {
        var tree = TwoNodes(
            StoryTreeNode.Quest(Listed(QuestA, QuestB, QuestC), numToRun: 2, flags: Several),
            StoryTreeNode.Quest(Listed(QuestD)));

        Assert.Equal(new[] { QuestA, QuestB }, Picks(tree));
        Assert.Equal(new[] { QuestC }, Picks(tree, Context(canStart: quest => quest == QuestC || quest == QuestD)));
    }

    [Fact]
    public void NumberToRunIsIgnoredWithoutItsFlag()
    {
        Assert.Equal(new[] { QuestA }, Picks(OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), numToRun: 2))));
    }

    [Fact]
    public void QuestNodeFlagsDoNothingOnABranch()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, numToRun: 2, flags: DoAll | Shares | Several),
            StoryTreeNode.Quest(Listed(QuestA)),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestA }, Picks(tree));
    }

    [Fact]
    public void RandomQuestNodeDrawsAgainAfterAFailure()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB, QuestC), flags: Random));
        var tried = new List<FormKey>();

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(chooser: () => 1)));
        var picks = Picks(tree, Context(chooser: () => 1, canStart: quest => { tried.Add(quest); return quest != QuestB; }));

        Assert.Equal(new[] { QuestC }, picks);
        Assert.Equal(new[] { QuestB, QuestC }, tried);
    }

    [Fact]
    public void RandomBranchStartsTheDrawnChildOnly()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, flags: Random),
            StoryTreeNode.Quest(Listed(QuestA)),
            StoryTreeNode.Quest(Listed(QuestB)));

        Assert.Equal(new[] { QuestB }, Picks(tree, Context(chooser: () => 1)));
    }

    [Fact]
    public void ResetTimeBlocksUntilTheHoursHavePassed()
    {
        var tree = OneNode(StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, 24), new StoryQuestEntry(QuestB, null) }));
        var tracker = new StoryRadiantTracker();

        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker, now: 10));
        Assert.Equal(new[] { QuestB }, Picks(tree, tracker: tracker, now: 33));
        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker, now: 34));
    }

    [Fact]
    public void QuestResetTimeBeatsTheNodeAndZeroFallsBackToIt()
    {
        var tree = OneNode(StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, 0), new StoryQuestEntry(QuestB, 12) },
            numToRun: 2, hoursUntilReset: 48, flags: Several));
        var tracker = new StoryRadiantTracker();

        Assert.Equal(new[] { QuestA, QuestB }, Picks(tree, tracker: tracker, now: 0));
        Assert.Equal(new[] { QuestB }, Picks(tree, tracker: tracker, now: 20));
    }

    [Fact]
    public void DoAllRunsEveryQuestBeforeRepeating()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), flags: DoAll));
        var tracker = new StoryRadiantTracker();

        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker));
        Assert.Equal(new[] { QuestB }, Picks(tree, tracker: tracker));
        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker));
    }

    [Fact]
    public void DoAllReleasesAQuestOnlyAfterItsResetTime()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), hoursUntilReset: 24, flags: DoAll));
        var tracker = new StoryRadiantTracker();

        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker, now: 0));
        Assert.Equal(new[] { QuestB }, Picks(tree, tracker: tracker, now: 1));
        Assert.Empty(Picks(tree, tracker: tracker, now: 10));
        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker, now: 24));
    }

    [Fact]
    public void DoAllRetriesOnceThenCarriesOn()
    {
        var tree = TwoNodes(
            StoryTreeNode.Quest(Listed(QuestA, QuestB), flags: DoAll),
            StoryTreeNode.Quest(Listed(QuestC)));
        var tracker = new StoryRadiantTracker();
        Picks(tree, tracker: tracker);
        Picks(tree, tracker: tracker);
        var tried = new List<FormKey>();

        var picks = Picks(tree, Context(canStart: quest => { tried.Add(quest); return quest == QuestC; }), tracker);

        Assert.Equal(new[] { QuestC }, picks);
        Assert.Equal(new[] { QuestA, QuestB, QuestC }, tried);
    }

    [Fact]
    public void DoAllDoesNotReleaseARunOnceQuest()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB), flags: DoAll));
        var tracker = new StoryRadiantTracker();
        var context = Context(runOnce: quest => quest == QuestA);

        Assert.Equal(new[] { QuestA }, Picks(tree, context, tracker));
        Assert.Equal(new[] { QuestB }, Picks(tree, context, tracker));
        Assert.Equal(new[] { QuestB }, Picks(tree, context, tracker));
    }

    [Fact]
    public void FinishedQuestStartsAgain()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA)));
        var tracker = new StoryRadiantTracker();

        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker));
        Assert.Equal(new[] { QuestA }, Picks(tree, tracker: tracker));
    }

    [Fact]
    public void RunOnceQuestIsNotStartedTwiceByTheNode()
    {
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)));
        var tracker = new StoryRadiantTracker();
        var context = Context(runOnce: quest => quest == QuestA);

        Assert.Equal(new[] { QuestA }, Picks(tree, context, tracker));
        Assert.Equal(new[] { QuestB }, Picks(tree, context, tracker));
    }

    [Fact]
    public void PicksKeepWalkOrder()
    {
        var tree = TwoNodes(StoryTreeNode.Quest(Listed(QuestC), flags: Shares), StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Equal(new[] { QuestC, QuestA }, Picks(tree));
    }

    [Fact]
    public void UnresolvedLinkBlocksSubtree()
    {
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2 }, unresolved: 1),
            StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Empty(Picks(tree));
    }

    [Fact]
    public void CycleDoesNotLoop()
    {
        Assert.Empty(Picks(Tree(StoryTreeNode.Event(7, new[] { 1 }), StoryTreeNode.Branch(new[] { 1 }))));
    }

    [Fact]
    public void CooldownIsKeptPerNodeAndFailsClosedWithoutAClock()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NotePicked("#1", QuestA, 10);

        Assert.True(tracker.InCooldown("#1", QuestA, 24, 20));
        Assert.False(tracker.InCooldown("#1", QuestA, 24, 34));
        Assert.False(tracker.InCooldown("#1", QuestA, 0, 20));
        Assert.False(tracker.InCooldown("#2", QuestA, 24, 20));
        Assert.True(tracker.InCooldown("#1", QuestA, 24, double.NaN));
    }

    [Fact]
    public void AStartTakenWithoutAClockCoolsDownFromTheFirstKnownHour()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NotePicked("#1", QuestA, double.NaN);

        Assert.True(tracker.InCooldown("#1", QuestA, 24, 1000));
        Assert.True(tracker.InCooldown("#1", QuestA, 24, 1023));
        Assert.False(tracker.InCooldown("#1", QuestA, 24, 1024));
    }

    [Fact]
    public void AnUnclockedStartGetsItsHourEvenWhenTheNodeIsNotReached()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NotePicked("#1", QuestA, double.NaN);

        Assert.Empty(Picks(Tree(StoryTreeNode.Event(7, Array.Empty<int>())), tracker: tracker, now: 100));

        Assert.False(tracker.InCooldown("#1", QuestA, 24, 130));
    }

    [Fact]
    public void AnEmptyQueueDrainStampsAnUnclockedStart()
    {
        var tracker = new StoryRadiantTracker();
        tracker.NotePicked("#1", QuestA, double.NaN);

        new StoryEventQueue(tracker).Drain(_ => true, (_, _, _) => { }, null, null, 100);

        Assert.False(tracker.InCooldown("#1", QuestA, 24, 130));
    }

    [Fact]
    public void ASecondNodeCanStartARunOnceQuestAnotherNodeStarted()
    {
        var tracker = new StoryRadiantTracker();
        var context = Context(runOnce: _ => true);
        var first = OneNode(StoryTreeNode.Quest(Listed(QuestA)));
        var second = TwoNodes(StoryTreeNode.Quest(Listed(QuestA)), StoryTreeNode.Quest(Listed(QuestA)));

        Assert.Equal(new[] { QuestA }, Picks(first, context, tracker));
        Assert.Empty(Picks(first, context, tracker));
        Assert.Equal(new[] { QuestA }, Picks(second, context, tracker));
    }

    [Fact]
    public void QueueStartsTheQuestOfTheTree()
    {
        var queue = new StoryEventQueue();
        Send(queue, OneNode(StoryTreeNode.Quest(new[] { new StoryQuestEntry(QuestA, 48) })), Context());

        var started = new List<string>();
        queue.Drain(quest => { started.Add(quest); return true; }, (_, _, _) => { });

        Assert.Equal(new[] { QuestA.ToString() }, started);
    }

    [Fact]
    public void SecondQueuedEventSeesTheQuestTheFirstStarted()
    {
        var started = new List<string>();
        var context = Context(running: quest => started.Contains(quest.ToString()));
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)));
        var queue = new StoryEventQueue();
        Send(queue, tree, context);
        Send(queue, tree, context);

        queue.Drain(quest => { started.Add(quest); return true; }, (_, _, _) => { });

        Assert.Equal(new[] { QuestA.ToString(), QuestB.ToString() }, started);
    }

    [Fact]
    public void WaiterIsToldWhetherAnyQuestStarted()
    {
        var queue = new StoryEventQueue();
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA, QuestB)));
        Send(queue, tree, Context(), 1);
        Send(queue, tree, Context(running: _ => true), 2);
        Send(queue, tree, Context(), 3);
        var tried = new List<string>();
        var answers = new List<(long, bool)>();

        queue.Drain(quest => { tried.Add(quest); return tried.Count == 1; }, (_, _, _) => { },
            (token, started) => answers.Add((token, started)));

        Assert.Equal(new[] { (1L, true), (2L, false), (3L, false) }, answers);
        Assert.Equal(new[] { QuestA.ToString(), QuestA.ToString() }, tried);
    }

    [Fact]
    public void DrainSendsTheQuestScriptHandlerNameAndArguments()
    {
        var queue = new StoryEventQueue();
        var tree = OneNode(StoryTreeNode.Quest(Listed(QuestA)));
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
    public void BranchLimitHoldsAcrossQueuedEvents()
    {
        var queue = new StoryEventQueue();
        var tree = Tree(
            StoryTreeNode.Event(7, new[] { 1 }),
            StoryTreeNode.Branch(new[] { 2, 3 }, maxConcurrent: 1),
            StoryTreeNode.Quest(Listed(QuestA)),
            StoryTreeNode.Quest(Listed(QuestB)));
        var started = new List<string>();
        var running = new HashSet<FormKey>();
        var context = Context(running: running.Contains, runOnce: quest => quest == QuestA);
        bool Start(string quest)
        {
            started.Add(quest);
            running.Add(quest == QuestA.ToString() ? QuestA : QuestB);
            return true;
        }
        Send(queue, tree, context);
        Send(queue, tree, context);

        queue.Drain(Start, (_, _, _) => { }, null, null, 1.0);

        Assert.Equal(new[] { QuestA.ToString() }, started);

        running.Clear();
        Send(queue, tree, context);
        queue.Drain(Start, (_, _, _) => { }, null, null, 2.0);

        Assert.Equal(new[] { QuestA.ToString(), QuestB.ToString() }, started);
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
    public void CooldownsSurviveSaveAndLoad()
    {
        var saved = new StoryRadiantTracker();
        saved.NotePicked("#1", QuestA, 10);
        saved.NotePicked("#1", QuestB, double.NaN);

        var loaded = new StoryRadiantTracker();
        loaded.Apply(saved.Sections());

        Assert.Contains("\"running\":[]", Encoding.UTF8.GetString(saved.Sections()[StoryRadiantTracker.SectionName]));
        Assert.True(loaded.InCooldown("#1", QuestA, 24, 20));
        Assert.False(loaded.InCooldown("#1", QuestA, 24, 35));
        Assert.True(loaded.InCooldown("#1", QuestB, 24, 1000));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.False(loaded.HasStarted("#1", QuestA));
        Assert.Empty(loaded.Sections());
    }

    [Fact]
    public void SaveWithoutNodeKeysStillBlocks()
    {
        var payload = $"{{\"lastStart\":{{\"{QuestA}\":10}},\"running\":[\"{QuestB}\"]}}";
        var tracker = new StoryRadiantTracker();

        tracker.Apply(new Dictionary<string, byte[]> { [StoryRadiantTracker.SectionName] = Encoding.UTF8.GetBytes(payload) });

        Assert.True(tracker.InCooldown("#1", QuestA, 24, 20));
    }

    [Fact]
    public void ReleasingOneNodeKeepsTheSharedStartTimeForOtherNodes()
    {
        var payload = $"{{\"lastStart\":{{\"{QuestA}\":0}},\"running\":[]}}";
        var tracker = new StoryRadiantTracker();
        tracker.Apply(new Dictionary<string, byte[]> { [StoryRadiantTracker.SectionName] = Encoding.UTF8.GetBytes(payload) });

        tracker.Forget("#1", QuestA);

        Assert.False(tracker.HasStarted("#1", QuestA));
        Assert.True(tracker.InCooldown("#2", QuestA, 48, 10));

        var loaded = new StoryRadiantTracker();
        loaded.Apply(tracker.Sections());

        Assert.False(loaded.HasStarted("#1", QuestA));
        Assert.True(loaded.InCooldown("#2", QuestA, 48, 10));

        loaded.NotePicked("#1", QuestA, 10);
        Assert.True(loaded.InCooldown("#1", QuestA, 48, 20));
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
