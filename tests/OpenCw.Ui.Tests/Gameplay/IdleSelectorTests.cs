using System.Text;
using OpenCommonwealth.Services.Idles;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RaceSubgraphRow = Radicle.Interop.RaceSubgraphRow;
using Subrecord = Radicle.Interop.Subrecord;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class IdleSelectorTests
{
    private const string Action = "action";
    private const string Graph = "actors\\test\\behaviors\\root.hkx";

    private static IdleNode Idle(string key, string parent = Action, string? previous = null, string? graph = Graph,
        string? animationEvent = "event", bool sequence = false, bool blocking = false) =>
        new(key, parent, previous, graph, animationEvent, sequence, blocking);

    private static IdleQuery Query(HashSet<string>? failing = null, HashSet<string>? delayed = null) =>
        new([Graph], idle => failing?.Contains(idle.Key) != true, idle => delayed?.Contains(idle.Key) == true);

    private static string? Chosen(IdleSelector selector, IdleQuery query) => selector.FromAction(Action, query)?.Key;

    [Fact]
    public void TheNextSiblingIsTakenWhenTheFirstChildFails()
    {
        var selector = new IdleSelector([Idle("root"), Idle("second", "root", "first"), Idle("first", "root")]);

        Assert.Equal("first", Chosen(selector, Query()));
        Assert.Equal("second", Chosen(selector, Query(failing: ["first"])));
    }

    [Fact]
    public void TheDeepestPassingDescendantReplacesItsAncestors()
    {
        var selector = new IdleSelector([Idle("root"), Idle("child", "root"), Idle("grandchild", "child")]);

        Assert.Equal("grandchild", Chosen(selector, Query()));
    }

    [Fact]
    public void AFailingParentHidesItsChildren()
    {
        var selector = new IdleSelector([Idle("root"), Idle("child", "root"), Idle("other", previous: "root")]);

        Assert.Equal("other", Chosen(selector, Query(failing: ["root"])));
        Assert.Null(Chosen(selector, Query(failing: ["root", "other"])));
    }

    [Fact]
    public void AnEventlessResultPassesToTheNextRootButASequenceResultEndsTheSearch()
    {
        var blocked = new IdleSelector([Idle("silent", animationEvent: null, blocking: true), Idle("other", previous: "silent")]);
        var empty = new IdleSelector([Idle("list", sequence: true), Idle("other", previous: "list")]);

        Assert.Equal("other", Chosen(blocked, Query()));
        Assert.Equal("list", Chosen(empty, Query()));
        Assert.Empty(empty.Steps(empty.FromAction(Action, Query())!));
    }

    [Fact]
    public void ASequenceStepPlaysUntestedUnlessOneOfItsChildrenPasses()
    {
        var selector = new IdleSelector([Idle("list", sequence: true), Idle("step", "list"), Idle("deeper", "step", sequence: true), Idle("leaf", "deeper")]);
        var step = Assert.Single(selector.Steps(selector.FromAction(Action, Query())!));

        Assert.Equal("deeper", selector.StepResult(step, Query(failing: ["step"], delayed: ["step"]))?.Key);
        Assert.Equal("step", selector.StepResult(step, Query(failing: ["step", "deeper"], delayed: ["step"]))?.Key);
    }

    private static bool Start(IdleChains chains, IdleSelector selector, List<string> played, List<Action> finishes, string? refused = null) =>
        chains.Run("actor", selector.Steps(selector.FromAction(Action, Query())!), step => selector.StepResult(step, Query()), (idle, finished) =>
        {
            if (idle.Key == refused) return false;
            played.Add(idle.Key);
            if (finished is not null) finishes.Add(finished);
            return true;
        });

    [Fact]
    public void ASequencePlaysEachNextChildWhenTheStepBeforeItFinishes()
    {
        var selector = new IdleSelector(
        [
            Idle("list", sequence: true), Idle("three", "list", "two"), Idle("one", "list"), Idle("two", "list", "one"),
        ]);
        var (chains, played, finishes) = (new IdleChains(), new List<string>(), new List<Action>());

        Assert.True(Start(chains, selector, played, finishes));
        Assert.Equal(["one"], played);
        finishes[0]();
        finishes[0]();
        Assert.Equal(["one", "two"], played);
        finishes[1]();
        Start(chains, selector, played, finishes);

        Assert.Equal(["one", "two", "three", "one"], played);
        Assert.Equal(3, finishes.Count);
    }

    [Fact]
    public void AnInterruptedOrRestartedChainIgnoresTheOldFinish()
    {
        var selector = new IdleSelector([Idle("list", sequence: true), Idle("one", "list"), Idle("two", "list", "one")]);
        var (chains, played, finishes) = (new IdleChains(), new List<string>(), new List<Action>());

        Start(chains, selector, played, finishes);
        chains.Interrupt("ACTOR");
        finishes[0]();
        Start(chains, selector, played, finishes);
        Start(chains, selector, played, finishes);
        finishes[1]();

        Assert.Equal(["one", "one", "one"], played);
        finishes[2]();
        Assert.Equal("two", played[^1]);
    }

    [Fact]
    public void StepsWithAnNaEventDoNotWaitForAFinish()
    {
        var selector = new IdleSelector(
        [
            Idle("list", sequence: true), Idle("a", "list", animationEvent: "NA_a"), Idle("b", "list", "a", animationEvent: "na_b"),
            Idle("c", "list", "b"), Idle("d", "list", "c"),
        ]);
        var (played, finishes) = (new List<string>(), new List<Action>());

        Start(new IdleChains(), selector, played, finishes);

        Assert.Equal(["a", "b", "c"], played);
        Assert.Single(finishes);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("event", "two")]
    public void AStepThatPlaysNothingEndsTheChain(string? secondEvent, string? refused)
    {
        var selector = new IdleSelector(
        [
            Idle("list", sequence: true), Idle("one", "list"), Idle("two", "list", "one", animationEvent: secondEvent), Idle("three", "list", "two"),
        ]);
        var (played, finishes) = (new List<string>(), new List<Action>());

        Start(new IdleChains(), selector, played, finishes, refused);
        finishes[0]();

        Assert.Equal(["one"], played);
        Assert.Single(finishes);
    }

    [Fact]
    public void ARecordInItsReplayDelayIsPassedOverUntilTheDelayEnds()
    {
        var selector = new IdleSelector([Idle("first"), Idle("second", previous: "first")]);

        Assert.Equal("second", Chosen(selector, Query(delayed: ["first"])));
        Assert.Equal("first", Chosen(selector, Query()));
    }

    [Fact]
    public void AnIdleForAGraphTheActorDoesNotHaveIsNeitherChosenNorPlayedByName()
    {
        var foreign = Idle("foreign", graph: "actors\\other\\behaviors\\root.hkx");
        var selector = new IdleSelector([foreign]);

        Assert.Null(Chosen(selector, Query()));
        Assert.Equal(IdleRefusal.UnusableGraph, IdleSelector.Named(foreign, false, false, [Graph], _ => true));
    }

    [Fact]
    public void ADescendantOrSequenceStepOnAnotherGraphIsNotPlayed()
    {
        const string other = "actors\\other\\behaviors\\root.hkx";
        var selector = new IdleSelector([Idle("root"), Idle("foreign", "root", graph: other), Idle("own", "root", "foreign", graph: null)]);
        var list = new IdleSelector([Idle("list", sequence: true), Idle("step", "list", graph: other)]);

        Assert.Equal("own", Chosen(selector, Query()));
        Assert.Null(list.StepResult(list.Steps(list.FromAction(Action, Query())!)[0], Query()));
    }

    [Fact]
    public void AnActorOrTargetWithNoStoredFactsGetsItsCell()
    {
        var store = new LiveStateStore();
        var cell = new FormKey("Test.esm", 3);
        store.PutActor("known", new ActorFacts(null, null, null, null, 5, null));

        foreach (var key in new[] { "actor", "target", "known" }) IdleSelector.Place(store, key, cell);

        Assert.Equal(cell, store.Actor("actor")?.Cell);
        Assert.Equal(cell, store.Actor("target")?.Cell);
        Assert.Equal(cell, store.Actor("known")?.Cell);
        Assert.Equal(5d, store.Actor("known")?.Level);
    }

    [Theory]
    [InlineData(1ul, 0)]
    [InlineData(2ul, 1)]
    public void AStopAfterTheEndEventCancelsTheQueuedStepOfThatModelOnly(ulong stopped, int expected)
    {
        var turns = new IdleTurns();
        var queued = new List<Action>();
        var (raised, finished) = (0, 0);
        var ended = IdleTurns.WhenEnded("event", turns.Capture(1), () => raised++, queued.Add, () => finished++);

        ended("other_End");
        ended("EVENT_end");
        turns.Advance(stopped);
        Assert.Single(queued)();

        Assert.Equal((1, expected), (raised, finished));
    }

    [Fact]
    public void AClipIsOwnedOnlyUntilTheNextStartOrStop()
    {
        var turns = new IdleTurns();
        turns.Advance(1);
        var owned = turns.Capture(1);

        Assert.True(owned());
        turns.Advance(1);
        Assert.False(owned());
    }

    [Fact]
    public void GraphNamesMatchAcrossSeparatorsCaseAndTheMeshesFolder() =>
        Assert.True(IdleSelector.Usable("Meshes\\Actors\\Test\\Behaviors\\Root.hkx", ["actors/test/behaviors/root.hkx"]));

    [Fact]
    public void ANamedIdleTestsOnlyItsOwnConditions()
    {
        var child = Idle("child", "parent");

        Assert.Equal(IdleRefusal.ConditionsFailed, IdleSelector.Named(child, false, false, [Graph], idle => idle.Key != "child"));
        Assert.Equal(IdleRefusal.None, IdleSelector.Named(child, false, false, [Graph], idle => idle.Key != "parent"));
    }

    [Fact]
    public void ANamedIdleIsRefusedDuringFurnitureTransitionsAndPairedAnimations()
    {
        Assert.Equal(IdleRefusal.FurnitureTransition, IdleSelector.Named(Idle("a"), false, true, [Graph], _ => true));
        Assert.Equal(IdleRefusal.PairedAnimation, IdleSelector.Named(Idle("a"), true, false, [Graph], _ => true));
    }

    [Fact]
    public void NothingIsReportedOrSentWhenNothingCanPlay()
    {
        var sent = new List<string>();

        Assert.False(IdleSelector.Send("event", null, _ => false, sent.Add));
        Assert.False(IdleSelector.Send(null, null, _ => true, sent.Add));
        Assert.Empty(sent);
    }

    [Fact]
    public void AnActorWithNoRunningGraphStillRaisesTheEvent()
    {
        var sent = new List<string>();

        Assert.True(IdleSelector.Send("event", null, null, sent.Add));
        Assert.Equal(["event"], sent);
    }

    [Fact]
    public void UnknownGraphsDoNotRefuseANamedIdle()
    {
        var idle = Idle("named", graph: "actors\\other\\behaviors\\root.hkx");

        Assert.Equal(IdleRefusal.None, IdleSelector.Named(idle, false, false, IdleGraphs.Known(null, [Graph]), _ => true));
        Assert.Equal(IdleRefusal.None, IdleSelector.Named(idle, false, false, [], _ => true));
        Assert.Equal(IdleRefusal.None, IdleSelector.Named(Idle("bare", graph: null), false, false, [Graph], _ => true));
        Assert.Equal(IdleRefusal.UnusableGraph, IdleSelector.Named(idle, false, false, IdleGraphs.Known(Graph, []), _ => true));
    }

    [Fact]
    public void ANamedIdleIsRefusedByFalseConditionsButNotByUnevaluableOnes()
    {
        Assert.Equal(IdleRefusal.None, IdleSelector.Named(Idle("a"), false, false, [Graph], _ => null));
        Assert.Equal(IdleRefusal.ConditionsFailed, IdleSelector.Named(Idle("a"), false, false, [Graph], _ => false));
    }

    [Fact]
    public void AnAcceptedEventOrAPlayedClipIsReportedOnce()
    {
        var sent = new List<string>();
        var clips = 0;

        Assert.True(IdleSelector.Send("graph", null, _ => true, sent.Add));
        Assert.True(IdleSelector.Send("clip", () => clips++, _ => false, sent.Add));

        Assert.Equal(["graph", "clip"], sent);
        Assert.Equal(1, clips);
    }

    [Theory]
    [InlineData(false, "actors\\test\\male.hkx")]
    [InlineData(true, "actors\\test\\female.hkx")]
    public void TheRaceProjectIsTheModelOfTheActorsSex(bool female, string expected)
    {
        static Subrecord Field(string signature, string text = "") => new(signature, Encoding.Latin1.GetBytes(text + "\0"), false);
        Subrecord[] race =
        [
            Field("MNAM"), Field("MODL", "skeleton.nif"), Field("NAM3"),
            Field("MNAM"), Field("MODL", "actors\\test\\male.hkx"), Field("MODT"),
            Field("FNAM"), Field("MODL", "actors\\test\\female.hkx"), Field("NAM4"),
        ];

        Assert.Equal(expected, IdleGraphs.RaceProject(race, female));
    }

    [Fact]
    public void SubgraphsNeedTheActorsKeywordsAndTheStateTheyServe()
    {
        var held = new FormKey("Test.esm", 1);
        var missing = new FormKey("Test.esm", 2);
        static RaceSubgraphRow Row(string graph, FormKey? actor = null, FormKey? target = null, ushort role = 0, ushort perspective = 0) =>
            new([actor], [target], graph, [], role, perspective);
        RaceSubgraphRow[] rows =
        [
            Row("base"), Row("keyword", held), Row("other", missing), Row("seat", role: 2),
            Row("gun", target: held, role: 1), Row("blade", target: missing, role: 1), Row("first", perspective: 1),
        ];

        Assert.Equal(["base", "keyword", "gun"], IdleGraphs.Subgraphs(rows, [held], [held], false, false));
        Assert.Equal(["base", "keyword", "seat", "gun", "first"], IdleGraphs.Subgraphs(rows, [held], [held], true, true));
    }
}
