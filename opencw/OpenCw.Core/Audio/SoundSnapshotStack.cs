using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public sealed class SoundSnapshotStack
{
    private readonly List<string> _active = new();
    private readonly HashSet<string> _applied = new(StringComparer.OrdinalIgnoreCase);
    private int _session = -1;

    public int Version { get; private set; }

    public int ActiveCount => _active.Count;

    public int AppliedCount => _applied.Count;

    public void SyncSession(int sessionId)
    {
        if (_session == sessionId)
            return;
        _session = sessionId;
        _active.Clear();
        _applied.Clear();
    }

    public void SetActive(string snapshotKey, bool active)
    {
        ArgumentNullException.ThrowIfNull(snapshotKey);
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_active[i], snapshotKey, StringComparison.OrdinalIgnoreCase))
                _active.RemoveAt(i);
        }
        if (active)
            _active.Add(snapshotKey);
    }

    public void ResetApplied(Action<string> resetCategory)
    {
        ArgumentNullException.ThrowIfNull(resetCategory);
        foreach (string category in _applied)
            resetCategory(category);
        _applied.Clear();
        Version++;
    }

    public void RecordApplied(string category)
    {
        if (!string.IsNullOrEmpty(category))
            _applied.Add(category);
    }

    public bool TrySelectWinner<T>(
        Func<string, (bool Found, T Value)> resolve,
        Func<T, double> getPriority,
        out T winner)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(getPriority);

        bool hasBest = false;
        double bestPriority = double.NegativeInfinity;
        T best = default!;

        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var resolved = resolve(_active[i]);
            if (!resolved.Found)
                continue;
            double priority = getPriority(resolved.Value);
            if (!double.IsFinite(priority))
                priority = 0.0;
            if (!hasBest || priority > bestPriority)
            {
                hasBest = true;
                bestPriority = priority;
                best = resolved.Value;
            }
        }

        winner = best;
        return hasBest;
    }
}
