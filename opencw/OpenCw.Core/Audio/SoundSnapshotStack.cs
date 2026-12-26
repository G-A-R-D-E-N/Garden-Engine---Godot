using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public sealed class SoundSnapshotStack
{
    private readonly List<string> _active = new();
    private int _session = -1;

    public static SoundSnapshotStack Shared { get; } = new();

    public int Revision { get; private set; }

    public int Restores { get; private set; }

    public IReadOnlyList<string> Active => _active;

    public void SyncSession(int sessionId)
    {
        if (_session == sessionId)
            return;
        if (_session >= 0)
        {
            _active.Clear();
            Revision++;
        }
        _session = sessionId;
    }

    public void SetActive(string snapshotKey, bool active)
    {
        ArgumentNullException.ThrowIfNull(snapshotKey);
        if (active)
            _active.Add(snapshotKey);
        else
        {
            int last = _active.FindLastIndex(key => string.Equals(key, snapshotKey, StringComparison.OrdinalIgnoreCase));
            if (last < 0)
                return;
            _active.RemoveAt(last);
        }
        Revision++;
    }

    public void Restore(IEnumerable<string> snapshotKeys)
    {
        ArgumentNullException.ThrowIfNull(snapshotKeys);
        _active.Clear();
        _active.AddRange(snapshotKeys);
        Revision++;
        Restores++;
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

public sealed class SnapshotTransition
{
    private readonly Dictionary<string, double> _current = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (double From, double To)> _moves = new(StringComparer.OrdinalIgnoreCase);
    private double _seconds;
    private double _elapsed;

    public bool Active { get; private set; }

    public int Version { get; private set; }

    public void Start(IReadOnlyDictionary<string, double> targets, double seconds)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _moves.Clear();
        foreach (var (category, value) in _current)
            _moves[category] = (value, 1.0);
        foreach (var (category, value) in targets)
            _moves[category] = (_current.GetValueOrDefault(category, 1.0), value);
        _seconds = seconds;
        _elapsed = 0;
        Active = true;
    }

    public void Step(double delta, Action<string, double> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        if (!Active)
            return;
        _elapsed += Math.Max(0, delta);
        double at = _seconds > 0 ? Math.Min(1, _elapsed / _seconds) : 1;
        foreach (var (category, move) in _moves)
        {
            double value = at >= 1 ? move.To : move.From + (move.To - move.From) * at;
            _current[category] = value;
            apply(category, value);
        }
        Active = at < 1;
        Version++;
    }

    public void Reset()
    {
        _current.Clear();
        _moves.Clear();
        Active = false;
        Version++;
    }
}
