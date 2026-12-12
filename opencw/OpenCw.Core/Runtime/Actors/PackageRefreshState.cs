using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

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
