namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Diagnostics;

public static class PapyrusFrameBudget
{
    public static readonly TimeSpan DefaultFrameBudget = TimeSpan.FromMilliseconds(6);
    public static readonly TimeSpan DefaultCellAttachBudget = TimeSpan.FromMilliseconds(3);
    public static readonly TimeSpan MinDeferrableStepBudget = TimeSpan.FromMilliseconds(1);

    public static TimeSpan EffectiveFrameBudget(TimeSpan configured) =>
        configured > TimeSpan.Zero ? configured : DefaultFrameBudget;

    public static TimeSpan DeferrableBudget(TimeSpan criticalElapsed, TimeSpan frameBudget, TimeSpan floor)
    {
        if (frameBudget <= TimeSpan.Zero) return frameBudget;
        var remaining = Remaining(criticalElapsed, frameBudget);
        if (floor <= TimeSpan.Zero) return remaining;
        var effectiveFloor = floor < frameBudget ? floor : frameBudget;
        return remaining >= effectiveFloor ? remaining : effectiveFloor;
    }

    public static TimeSpan Remaining(TimeSpan elapsed, TimeSpan budget)
    {
        if (budget <= TimeSpan.Zero) return budget;
        var left = budget - elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    public static bool HasBudget(TimeSpan elapsed, TimeSpan budget) =>
        budget <= TimeSpan.Zero || elapsed < budget;

    public static TimeSpan SubBudget(TimeSpan elapsed, TimeSpan frameBudget, TimeSpan maxStepBudget)
    {
        if (frameBudget <= TimeSpan.Zero) return maxStepBudget;
        var remaining = Remaining(elapsed, frameBudget);
        if (maxStepBudget <= TimeSpan.Zero) return remaining;
        return remaining < maxStepBudget ? remaining : maxStepBudget;
    }

    public static int RunBudgetedSteps(
        TimeSpan frameBudget,
        Func<TimeSpan> elapsed,
        Action<TimeSpan> step1,
        Action<TimeSpan> step2,
        Action<TimeSpan> step3)
    {
        ArgumentNullException.ThrowIfNull(elapsed);
        ArgumentNullException.ThrowIfNull(step1);
        ArgumentNullException.ThrowIfNull(step2);
        ArgumentNullException.ThrowIfNull(step3);
        int executed = 0;
        var used = elapsed();
        if (!HasBudget(used, frameBudget)) return executed;
        step1(Remaining(used, frameBudget));
        executed++;
        used = elapsed();
        if (!HasBudget(used, frameBudget)) return executed;
        step2(Remaining(used, frameBudget));
        executed++;
        used = elapsed();
        if (!HasBudget(used, frameBudget)) return executed;
        step3(Remaining(used, frameBudget));
        return executed + 1;
    }

    public static int RunBudgetedSteps(
        TimeSpan frameBudget,
        Func<TimeSpan> elapsed,
        params Action<TimeSpan>[] steps)
    {
        ArgumentNullException.ThrowIfNull(elapsed);
        ArgumentNullException.ThrowIfNull(steps);
        int executed = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            var used = elapsed();
            if (!HasBudget(used, frameBudget)) break;
            steps[i](Remaining(used, frameBudget));
            executed++;
        }
        return executed;
    }

    public static TimeSpan CapAllowance(TimeSpan remaining, TimeSpan maxStepBudget)
    {
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
        if (maxStepBudget <= TimeSpan.Zero) return remaining;
        return remaining < maxStepBudget ? remaining : maxStepBudget;
    }
}

public struct PapyrusSimulationCadence
{
    public const double DefaultStepIntervalSeconds = 1.0 / 60.0;

    private double _vmStepAccum;
    private double _simAccum;
    private double _eventAccum;

    public bool TryStep(
        double delta,
        double timeScale,
        bool paused,
        bool forceStep,
        out double simDelta,
        out double eventDelta,
        double stepIntervalSeconds = DefaultStepIntervalSeconds)
    {
        if (!paused) _simAccum += delta;
        _eventAccum += delta;
        double realDelta = timeScale > 0.0 ? delta / timeScale : delta;
        _vmStepAccum += double.IsFinite(realDelta) ? realDelta : stepIntervalSeconds;
        if (!forceStep && _vmStepAccum < stepIntervalSeconds)
        {
            simDelta = 0.0;
            eventDelta = 0.0;
            return false;
        }
        _vmStepAccum = forceStep ? 0.0 : _vmStepAccum % stepIntervalSeconds;
        eventDelta = _eventAccum;
        _eventAccum = 0.0;
        if (paused)
        {
            simDelta = 0.0;
        }
        else
        {
            simDelta = _simAccum;
            _simAccum = 0.0;
        }
        return true;
    }
}

public sealed class BudgetedCellAttachQueue<TCellKey, TItem> where TCellKey : notnull
{
    private sealed class PendingCell
    {
        public PendingCell(TCellKey key, string cellId, Queue<TItem> items, Action? onCompleted)
        {
            Key = key;
            CellId = cellId;
            Items = items;
            OnCompleted = onCompleted;
        }

        public TCellKey Key { get; }
        public string CellId { get; }
        public Queue<TItem> Items { get; }
        public Action? OnCompleted { get; }
        public bool Canceled { get; set; }
    }

    private readonly Dictionary<TCellKey, PendingCell> _byCell = new();
    private readonly Queue<PendingCell> _order = new();
    private int _pendingItems;

    public int PendingCellCount => _byCell.Count;
    public int PendingItemCount => _pendingItems;

    public void Enqueue(TCellKey cellKey, string cellId, IEnumerable<TItem> items, Action? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        Cancel(cellKey);
        var queue = new Queue<TItem>(items);
        if (queue.Count == 0)
        {
            onCompleted?.Invoke();
            return;
        }
        var pending = new PendingCell(cellKey, cellId, queue, onCompleted);
        _byCell[cellKey] = pending;
        _order.Enqueue(pending);
        _pendingItems += queue.Count;
    }

    public bool Cancel(TCellKey cellKey)
    {
        if (!_byCell.Remove(cellKey, out var pending)) return false;
        pending.Canceled = true;
        _pendingItems -= pending.Items.Count;
        pending.Items.Clear();
        return true;
    }

    public void Clear()
    {
        foreach (var pending in _byCell.Values)
        {
            pending.Canceled = true;
            pending.Items.Clear();
        }
        _byCell.Clear();
        _order.Clear();
        _pendingItems = 0;
    }

    public int Pump(TimeSpan budget, Action<TCellKey, string, TItem> processItem, Func<TimeSpan>? elapsed = null)
    {
        ArgumentNullException.ThrowIfNull(processItem);
        if (_byCell.Count == 0) return 0;
        var timer = elapsed is null && budget > TimeSpan.Zero ? Stopwatch.StartNew() : null;
        Func<TimeSpan> getElapsed = elapsed ?? (() => timer?.Elapsed ?? TimeSpan.Zero);
        int processed = 0;
        while (_order.Count > 0)
        {
            var current = _order.Peek();
            if (current.Canceled)
            {
                _order.Dequeue();
                continue;
            }
            if (processed > 0 && budget > TimeSpan.Zero && getElapsed() >= budget)
                break;
            if (current.Items.Count > 0)
            {
                var item = current.Items.Dequeue();
                _pendingItems--;
                processItem(current.Key, current.CellId, item);
                processed++;
            }
            if (current.Canceled)
            {
                _order.Dequeue();
                continue;
            }
            if (current.Items.Count == 0)
            {
                if (processed > 0 && budget > TimeSpan.Zero && getElapsed() >= budget)
                    break;
                _order.Dequeue();
                _byCell.Remove(current.Key);
                current.OnCompleted?.Invoke();
            }
        }
        return processed;
    }
}
