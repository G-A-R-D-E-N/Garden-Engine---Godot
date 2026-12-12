using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public enum ThreadedLoadPollStatus
{
    InProgress,
    Loaded,
    FailedOrInvalid,
}

public sealed class ThreadedPreloadDrainQueue
{
    private readonly List<string> _paths = [];
    private readonly HashSet<string> _pathSet = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _paths.Count;

    public bool Contains(string path) =>
        !string.IsNullOrWhiteSpace(path) && _pathSet.Contains(path);

    public bool Abandon(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !_pathSet.Add(path))
            return false;
        _paths.Add(path);
        return true;
    }

    public bool Reclaim(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !_pathSet.Remove(path))
            return false;
        for (int i = _paths.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_paths[i], path, StringComparison.OrdinalIgnoreCase))
            {
                _paths.RemoveAt(i);
                break;
            }
        }
        return true;
    }

    public int Drain(Func<string, ThreadedLoadPollStatus> pollStatus, Action<string> disposeLoaded)
    {
        ArgumentNullException.ThrowIfNull(pollStatus);
        ArgumentNullException.ThrowIfNull(disposeLoaded);
        int drained = 0;
        for (int i = _paths.Count - 1; i >= 0; i--)
        {
            string path = _paths[i];
            var status = pollStatus(path);
            if (status == ThreadedLoadPollStatus.InProgress)
                continue;
            _paths.RemoveAt(i);
            _pathSet.Remove(path);
            if (status == ThreadedLoadPollStatus.Loaded)
                disposeLoaded(path);
            drained++;
        }
        return drained;
    }

    public void Clear()
    {
        _paths.Clear();
        _pathSet.Clear();
    }
}
