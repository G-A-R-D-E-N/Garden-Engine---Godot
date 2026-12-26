using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Streaming;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PriorityLoadLedgerTests
{
    sealed class Owner;

    const string PathA = "res://cells/cell_0_0.tscn";
    const string PathB = "res://cells/cell_1_0.tscn";

    static readonly Func<object, bool> NoneFinished = _ => false;

    [Theory]
    [InlineData(4, 8, 4)]
    [InlineData(16, 8, 4)]
    [InlineData(4, 32, 4)]
    [InlineData(1, 8, 1)]
    [InlineData(16, 1, 1)]
    [InlineData(16, 3, 1)]
    public void CapIsMaxInflightBoundedByHalfThePoolAndNeverZero(int maxInflight, int poolThreads, int expected) =>
        Assert.Equal(expected, FallbackBudget.PriorityCap(maxInflight, poolThreads));

    [Fact]
    public void RouteSendsReplaceOverriddenAndRefusedLoadsToTheThreadedPath()
    {
        var ledger = new PriorityLoadLedger<Owner>();
        Assert.Equal(PriorityRoute.Priority, ledger.Route(PathA, reuse: true, overridden: false, refused: false, 4, NoneFinished));
        Assert.Equal(PriorityRoute.Threaded, ledger.Route(PathA, reuse: false, overridden: false, refused: false, 4, NoneFinished));
        Assert.Equal(PriorityRoute.Threaded, ledger.Route(PathA, reuse: true, overridden: true, refused: false, 4, NoneFinished));
        Assert.Equal(PriorityRoute.Threaded, ledger.Route(PathA, reuse: true, overridden: false, refused: true, 4, NoneFinished));
    }

    [Fact]
    public void RouteHoldsAtTheCapAndNeverStartsASecondLoadForARunningPath()
    {
        var ledger = FullLedger(out _);
        Assert.Equal(PriorityRoute.Hold, ledger.Route(PathA, reuse: true, overridden: false, refused: false, 4, NoneFinished));
        Assert.Equal(PriorityRoute.Threaded, ledger.Route("res://cells/cell_0_9.tscn", reuse: true, overridden: false, refused: false, 4, NoneFinished));
        ledger.Remove("res://cells/cell_3_9.tscn");
        Assert.Equal(PriorityRoute.Priority, ledger.Route(PathA, reuse: true, overridden: false, refused: false, 4, NoneFinished));
    }

    [Fact]
    public void FinishedLoadsWaitingForAPausedOwnerDoNotTakeACapSlot()
    {
        var ledger = FullLedger(out var loads);
        var finished = new HashSet<object> { loads[1] };
        Assert.Equal(3, ledger.Active(finished.Contains));
        Assert.Equal(PriorityRoute.Priority, ledger.Route(PathA, reuse: true, overridden: false, refused: false, 4, finished.Contains));
        Assert.True(ledger.Running("res://cells/cell_1_9.tscn"));
        Assert.Equal(PriorityRoute.Threaded, ledger.Route("res://cells/cell_1_9.tscn", reuse: true, overridden: false, refused: false, 4, finished.Contains));
    }

    static PriorityLoadLedger<Owner> FullLedger(out List<object> loads)
    {
        var ledger = new PriorityLoadLedger<Owner>();
        var inflight = new List<Owner>();
        loads = new List<object>();
        for (int i = 0; i < 4; i++)
        {
            var owner = new Owner();
            var load = new object();
            inflight.Add(owner);
            loads.Add(load);
            ledger.Add($"res://cells/cell_{i}_9.tscn", owner, inflight, load);
        }
        return ledger;
    }

    [Fact]
    public void OnlyTheStartingSlotOwnsItsLoad()
    {
        var ledger = new PriorityLoadLedger<Owner>();
        var owner = new Owner();
        var load = new object();
        ledger.Add(PathA, owner, new List<Owner> { owner }, load);
        Assert.True(ledger.Running(PathA));
        Assert.True(ledger.Owns(PathA, owner));
        Assert.False(ledger.Owns(PathA, new Owner()));
        Assert.False(ledger.Owns(PathB, owner));
        Assert.Same(load, ledger.Find(PathA));
        Assert.Same(load, ledger.Remove(PathA));
        Assert.False(ledger.Running(PathA));
        Assert.Null(ledger.Remove(PathA));
    }

    [Fact]
    public void OrphanMarksOnlyLoadsWhoseOwnerLeftItsInflightList()
    {
        var ledger = new PriorityLoadLedger<Owner>();
        var dropped = new Owner();
        var kept = new Owner();
        var abandonedList = new List<Owner> { dropped };
        var liveList = new List<Owner> { kept };
        ledger.Add(PathA, dropped, abandonedList, new object());
        ledger.Add(PathB, kept, liveList, new object());
        abandonedList.Clear();
        ledger.Orphan();
        Assert.True(ledger.Orphaned(PathA));
        Assert.False(ledger.Orphaned(PathB));
        Assert.True(ledger.Owns(PathB, kept));
        Assert.Equal(new[] { PathA, PathB }, ledger.Paths());
    }
}
