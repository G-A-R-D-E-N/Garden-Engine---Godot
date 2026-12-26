using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Streaming;

public enum FallbackDecision { Discard, Defer, Retry }

public static class FallbackBudget
{
    public const int PerPump = 1;

    public static bool AttemptFailedThreadedSync(bool synchronousFallback) => synchronousFallback;

    public static int PriorityCap(int maxInflight, int poolThreads) => Math.Max(1, Math.Min(maxInflight, poolThreads / 2));

    public static FallbackDecision Decide(bool current, bool sameEpoch, bool wanted, int used) =>
        !current || !sameEpoch || !wanted ? FallbackDecision.Discard :
        used >= PerPump ? FallbackDecision.Defer : FallbackDecision.Retry;
}

public enum PriorityRoute { Threaded, Hold, Priority }

public sealed class PriorityLoadLedger<TOwner> where TOwner : class
{
    private sealed class Entry
    {
        public required TOwner Owner { get; init; }
        public required ICollection<TOwner> OwnerInflight { get; init; }
        public required object Load { get; init; }
        public bool Orphaned;
    }

    private readonly Dictionary<string, Entry> _entries = new();

    public bool Running(string path) => _entries.ContainsKey(path);

    public bool Owns(string path, TOwner owner) => _entries.TryGetValue(path, out var entry) && ReferenceEquals(entry.Owner, owner);

    public bool Orphaned(string path) => _entries.TryGetValue(path, out var entry) && entry.Orphaned;

    public object? Find(string path) => _entries.TryGetValue(path, out var entry) ? entry.Load : null;

    public int Active(Func<object, bool> finished) => _entries.Values.Count(entry => !finished(entry.Load));

    public PriorityRoute Route(string path, bool reuse, bool overridden, bool refused, int cap, Func<object, bool> finished)
    {
        if (!reuse || overridden || refused || Running(path)) return PriorityRoute.Threaded;
        return Active(finished) >= cap ? PriorityRoute.Hold : PriorityRoute.Priority;
    }

    public void Add(string path, TOwner owner, ICollection<TOwner> ownerInflight, object load) =>
        _entries[path] = new Entry { Owner = owner, OwnerInflight = ownerInflight, Load = load };

    public object? Remove(string path) => _entries.Remove(path, out var entry) ? entry.Load : null;

    public void Orphan()
    {
        foreach (var entry in _entries.Values)
            if (!entry.OwnerInflight.Contains(entry.Owner)) entry.Orphaned = true;
    }

    public List<string> Paths() => _entries.Keys.ToList();
}
