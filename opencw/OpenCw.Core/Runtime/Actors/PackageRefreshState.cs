using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public sealed record NpcBehaviorSource(string Entry, string AnimationRoot, string Directory, bool Mood, bool Supplement, string[] Roles);

public sealed class PackageRefreshState
{
    private readonly HashSet<string> _failures = new(StringComparer.Ordinal);
    private long _minute = long.MinValue;
    private int _questRevision;
    private int _overrideRevision;
    private long _assignmentRevision;
    private bool _forced;
    private bool _noted;

    public static long ClockMinute(double totalHours)
    {
        return (long)Math.Floor(totalHours * 60.0);
    }

    public long CurrentMinute => _minute;

    public void Force()
    {
        _forced = true;
    }

    public void ResetOnEnter()
    {
        _minute = long.MinValue;
        _questRevision = 0;
        _overrideRevision = 0;
    }

    public void ResetClock()
    {
        _minute = long.MinValue;
    }

    public void ResetNoted()
    {
        _noted = false;
    }

    public bool ShouldRefresh(long minute, int questRevision, int overrideRevision, long assignmentRevision)
    {
        return _forced
            || minute != _minute
            || questRevision != _questRevision
            || overrideRevision != _overrideRevision
            || assignmentRevision != _assignmentRevision;
    }

    public bool IsRoutineMinuteTick(long minute, int questRevision, int overrideRevision, long assignmentRevision)
    {
        return !_forced
            && _minute != long.MinValue
            && minute != _minute
            && questRevision == _questRevision
            && overrideRevision == _overrideRevision
            && assignmentRevision == _assignmentRevision;
    }

    public void MarkRefreshed(long minute, int questRevision, int overrideRevision, long assignmentRevision)
    {
        _forced = false;
        _minute = minute;
        _questRevision = questRevision;
        _overrideRevision = overrideRevision;
        _assignmentRevision = assignmentRevision;
    }

    public bool RecordFailure(long minute, string signature)
    {
        _forced = false;
        _minute = minute;
        return _failures.Add(signature);
    }

    public bool TryConsumeNote()
    {
        if (_noted)
        {
            return false;
        }
        _noted = true;
        return true;
    }
}

public sealed class PackageRefreshFrameBudget
{
    public const int MaxRefreshesPerFrame = 3;
    public const double MaxRefreshMsPerFrame = 1.5;

    private ulong _frame = ulong.MaxValue;
    private int _regularCount;
    private double _elapsedMs;

    public bool TryClaim(ulong frame, bool bypass)
    {
        if (frame != _frame)
        {
            _frame = frame;
            _regularCount = 0;
            _elapsedMs = 0.0;
        }
        if (bypass)
            return true;
        if (_regularCount == 0)
        {
            _regularCount = 1;
            return true;
        }
        if (_regularCount >= MaxRefreshesPerFrame || _elapsedMs >= MaxRefreshMsPerFrame)
            return false;
        _regularCount++;
        return true;
    }

    public void RecordElapsed(ulong frame, double elapsedMs)
    {
        if (frame != _frame)
        {
            _frame = frame;
            _regularCount = 0;
            _elapsedMs = elapsedMs;
            return;
        }
        _elapsedMs += elapsedMs;
    }
}

public static class StationaryPackageCadence
{
    public const double BudgetMsPerFrame = 1.5;

    public static double AdvanceRemainder(double accumulated, double interval)
    {
        if (interval <= 0.0 || accumulated < interval)
            return accumulated;
        double ticks = Math.Floor(accumulated / interval + 1e-9);
        double remainder = accumulated - ticks * interval;
        return remainder < 0.0 || remainder >= interval ? 0.0 : remainder;
    }

    public static bool TryConsumeStationary(ref double elapsedAccum, ref double phaseAccum, double interval, out double step)
    {
        if (phaseAccum < interval)
        {
            step = 0.0;
            return false;
        }
        step = elapsedAccum;
        elapsedAccum = 0.0;
        phaseAccum = AdvanceRemainder(phaseAccum, interval);
        return true;
    }

    public static bool WithinBudget(int tickedThisFrame, double elapsedMs, double budgetMs = BudgetMsPerFrame) =>
        tickedThisFrame == 0 || elapsedMs < budgetMs;
}
