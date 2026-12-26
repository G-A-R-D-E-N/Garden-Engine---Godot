using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Session;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PapyrusFrameBudgetTests
{
    [Fact]
    public void BudgetedCellAttachQueueDrainsAcrossFramesWithinBudgetAndFiresCompletionOnce()
    {
        var queue = new BudgetedCellAttachQueue<string, int>();
        var processed = new List<int>();
        var completed = 0;
        queue.Enqueue("cellA", "000010:Test.esm", new[] { 1, 2, 3, 4, 5 }, () => completed++);

        var elapsed = TimeSpan.Zero;
        var first = queue.Pump(TimeSpan.FromMilliseconds(3), (_, _, item) =>
        {
            processed.Add(item);
            elapsed += TimeSpan.FromMilliseconds(2);
        }, () => elapsed);

        Assert.Equal(2, first);
        Assert.Equal(new[] { 1, 2 }, processed);
        Assert.Equal(3, queue.PendingItemCount);
        Assert.Equal(1, queue.PendingCellCount);
        Assert.Equal(0, completed);

        elapsed = TimeSpan.Zero;
        var second = queue.Pump(TimeSpan.FromMilliseconds(3), (_, _, item) =>
        {
            processed.Add(item);
            elapsed += TimeSpan.FromMilliseconds(2);
        }, () => elapsed);

        Assert.Equal(2, second);
        Assert.Equal(new[] { 1, 2, 3, 4 }, processed);
        Assert.Equal(1, queue.PendingItemCount);
        Assert.Equal(0, completed);

        elapsed = TimeSpan.Zero;
        var third = queue.Pump(TimeSpan.FromMilliseconds(3), (_, _, item) =>
        {
            processed.Add(item);
            elapsed += TimeSpan.FromMilliseconds(2);
        }, () => elapsed);

        Assert.Equal(1, third);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, processed);
        Assert.Equal(0, queue.PendingItemCount);
        Assert.Equal(0, queue.PendingCellCount);
        Assert.Equal(1, completed);
    }

    [Fact]
    public void BudgetedCellAttachQueueCancelDropsPendingItemsAndSkipsCompletionForDetachedCell()
    {
        var queue = new BudgetedCellAttachQueue<string, string>();
        var processed = new List<string>();
        var completedCells = new List<string>();

        queue.Enqueue("cellA", "000010:Test.esm", new[] { "a1", "a2", "a3" }, () => completedCells.Add("cellA"));
        queue.Enqueue("cellB", "000011:Test.esm", new[] { "b1", "b2" }, () => completedCells.Add("cellB"));

        var elapsed = TimeSpan.Zero;
        var first = queue.Pump(TimeSpan.FromMilliseconds(1), (_, _, item) =>
        {
            processed.Add(item);
            elapsed += TimeSpan.FromMilliseconds(2);
        }, () => elapsed);

        Assert.Equal(1, first);
        Assert.Equal(new[] { "a1" }, processed);
        Assert.True(queue.Cancel("cellA"));
        Assert.False(queue.Cancel("cellA"));
        Assert.Equal(1, queue.PendingCellCount);
        Assert.Equal(2, queue.PendingItemCount);

        var remaining = queue.Pump(TimeSpan.Zero, (_, _, item) => processed.Add(item));
        Assert.Equal(2, remaining);
        Assert.Equal(new[] { "a1", "b1", "b2" }, processed);
        Assert.Equal(new[] { "cellB" }, completedCells);
        Assert.Equal(0, queue.PendingItemCount);
        Assert.Equal(0, queue.PendingCellCount);
    }

    [Fact]
    public void RunBudgetedStepsStopsOnceSharedFrameBudgetIsExhausted()
    {
        var budget = PapyrusFrameBudget.EffectiveFrameBudget(TimeSpan.Zero);
        Assert.Equal(PapyrusFrameBudget.DefaultFrameBudget, budget);

        var elapsed = TimeSpan.Zero;
        var ran = new List<string>();
        var seenRemaining = new List<TimeSpan>();

        var count = PapyrusFrameBudget.RunBudgetedSteps(
            budget,
            () => elapsed,
            rem => { ran.Add("attach"); seenRemaining.Add(rem); elapsed += TimeSpan.FromMilliseconds(3); },
            rem => { ran.Add("scenes"); seenRemaining.Add(rem); elapsed += TimeSpan.FromMilliseconds(4); },
            rem => { ran.Add("timers"); seenRemaining.Add(rem); },
            rem => { ran.Add("vm"); seenRemaining.Add(rem); });

        Assert.Equal(2, count);
        Assert.Equal(new[] { "attach", "scenes" }, ran);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(6), TimeSpan.FromMilliseconds(3) }, seenRemaining);
        Assert.Equal(TimeSpan.FromMilliseconds(3), PapyrusFrameBudget.SubBudget(TimeSpan.FromMilliseconds(1), budget, PapyrusFrameBudget.DefaultCellAttachBudget));
        Assert.Equal(TimeSpan.FromMilliseconds(1), PapyrusFrameBudget.SubBudget(TimeSpan.FromMilliseconds(5), budget, PapyrusFrameBudget.DefaultCellAttachBudget));
        Assert.Equal(TimeSpan.Zero, PapyrusFrameBudget.CapAllowance(TimeSpan.Zero, PapyrusFrameBudget.DefaultCellAttachBudget));
        Assert.Equal(TimeSpan.FromMilliseconds(2), PapyrusFrameBudget.CapAllowance(TimeSpan.FromMilliseconds(2), PapyrusFrameBudget.DefaultCellAttachBudget));
        Assert.Equal(PapyrusFrameBudget.DefaultCellAttachBudget, PapyrusFrameBudget.CapAllowance(TimeSpan.FromMilliseconds(5), PapyrusFrameBudget.DefaultCellAttachBudget));
    }

    [Fact]
    public void DeferrableBudgetPreservesFloorWhenCriticalWorkExhaustsFrameBudget()
    {
        var frameBudget = TimeSpan.FromMilliseconds(6);
        var floor = PapyrusFrameBudget.MinDeferrableStepBudget;

        Assert.Equal(TimeSpan.FromMilliseconds(4), PapyrusFrameBudget.DeferrableBudget(TimeSpan.FromMilliseconds(2), frameBudget, floor));
        Assert.Equal(floor, PapyrusFrameBudget.DeferrableBudget(TimeSpan.FromMilliseconds(8), frameBudget, floor));
        Assert.Equal(TimeSpan.FromMilliseconds(0.5), PapyrusFrameBudget.DeferrableBudget(TimeSpan.FromMilliseconds(2), TimeSpan.FromMilliseconds(0.5), floor));
        Assert.Equal(TimeSpan.Zero, PapyrusFrameBudget.DeferrableBudget(TimeSpan.FromMilliseconds(2), TimeSpan.Zero, floor));
    }

    [Fact]
    public void RunBudgetedStepsThreeStepOverloadStopsOnceBudgetIsExhausted()
    {
        var budget = TimeSpan.FromMilliseconds(6);
        var elapsed = TimeSpan.Zero;
        var ran = new List<string>();
        var seenRemaining = new List<TimeSpan>();

        var count = PapyrusFrameBudget.RunBudgetedSteps(
            budget,
            () => elapsed,
            rem => { ran.Add("attach"); seenRemaining.Add(rem); elapsed += TimeSpan.FromMilliseconds(3); },
            rem => { ran.Add("story"); seenRemaining.Add(rem); elapsed += TimeSpan.FromMilliseconds(4); },
            rem => { ran.Add("fragments"); seenRemaining.Add(rem); });

        Assert.Equal(2, count);
        Assert.Equal(new[] { "attach", "story" }, ran);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(6), TimeSpan.FromMilliseconds(3) }, seenRemaining);
    }

    [Fact]
    public void SimulationCadenceAccumulatesSubFrameDeltasAndDeliversSummedDeltaOnce()
    {
        var cadence = new PapyrusSimulationCadence();
        Assert.False(cadence.TryStep(0.005, 1.0, false, false, out var sim0, out var ev0));
        Assert.Equal(0.0, sim0);
        Assert.Equal(0.0, ev0);
        Assert.False(cadence.TryStep(0.005, 1.0, false, false, out _, out _));
        Assert.False(cadence.TryStep(0.005, 1.0, false, false, out _, out _));
        Assert.True(cadence.TryStep(0.005, 1.0, false, false, out var sim1, out var ev1));
        Assert.Equal(0.020, sim1, 6);
        Assert.Equal(0.020, ev1, 6);

        Assert.False(cadence.TryStep(0.004, 1.0, false, false, out _, out _));
        Assert.True(cadence.TryStep(0.003, 1.0, false, true, out var simForced, out var evForced));
        Assert.Equal(0.007, simForced, 6);
        Assert.Equal(0.007, evForced, 6);
    }

    [Fact]
    public void SimulationCadenceDeliversZeroSimDeltaWhilePausedAndPreservesPriorUnpausedDelta()
    {
        var cadence = new PapyrusSimulationCadence();
        Assert.False(cadence.TryStep(0.004, 1.0, false, false, out _, out _));
        Assert.True(cadence.TryStep(0.020, 1.0, true, false, out var pausedSim, out var pausedEvent));
        Assert.Equal(0.0, pausedSim, 6);
        Assert.Equal(0.024, pausedEvent, 6);

        Assert.True(cadence.TryStep(0.020, 1.0, false, false, out var resumedSim, out var resumedEvent));
        Assert.Equal(0.024, resumedSim, 6);
        Assert.Equal(0.020, resumedEvent, 6);
    }

    [Fact]
    public void SimulationCadenceDoesNotStallAtTinyOrZeroTimeScale()
    {
        var cadence = new PapyrusSimulationCadence();
        Assert.True(cadence.TryStep(1e-8, 1e-7, false, false, out var sim, out var ev));
        Assert.Equal(1e-8, sim, 12);
        Assert.Equal(1e-8, ev, 12);

        var zeroScale = new PapyrusSimulationCadence();
        Assert.False(zeroScale.TryStep(0.0, 0.0, false, false, out var sim0, out var ev0));
        Assert.Equal(0.0, sim0);
        Assert.Equal(0.0, ev0);
        Assert.True(zeroScale.TryStep(0.020, 0.0, false, false, out var sim1, out var ev1));
        Assert.Equal(0.020, sim1, 6);
        Assert.Equal(0.020, ev1, 6);
    }
}
