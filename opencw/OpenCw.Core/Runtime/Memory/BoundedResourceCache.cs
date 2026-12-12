using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public static class CellResourceCacheLimits
{
    public const int MaxNifSkinTextures = 256;
    public const int MaxNifSkinTextureStamps = 512;
    public const int MaxGroundTextures = 128;
    public const int MaxRawAppearanceImages = 64;
}

public sealed class BoundedResourceCache<TKey, TValue> where TKey : notnull
{
    private readonly object _sync = new();
    private readonly int _maxEntries;
    private readonly Dictionary<TKey, (TValue Value, ulong Generation)> _entries;
    private readonly Queue<(TKey Key, ulong Generation)> _order = new();
    private ulong _nextGeneration;
    private long _evictionCount;

    public BoundedResourceCache(int maxEntries, IEqualityComparer<TKey>? comparer = null)
    {
        _maxEntries = maxEntries > 0 ? maxEntries : 1;
        _entries = new Dictionary<TKey, (TValue Value, ulong Generation)>(comparer);
    }

    public int MaxEntries => _maxEntries;

    public int Count
    {
        get
        {
            lock (_sync) return _entries.Count;
        }
    }

    public long EvictionCount
    {
        get
        {
            lock (_sync) return _evictionCount;
        }
    }

    public int OrderCount
    {
        get
        {
            lock (_sync) return _order.Count;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                value = entry.Value;
                return true;
            }
            value = default!;
            return false;
        }
    }

    public TValue Set(TKey key, TValue value)
    {
        lock (_sync)
        {
            ulong generation = ++_nextGeneration;
            if (_entries.ContainsKey(key))
            {
                _entries[key] = (value, generation);
                _order.Enqueue((key, generation));
                CompactOrderIfNeededLocked();
                return value;
            }
            while (_entries.Count >= _maxEntries && _order.Count > 0)
            {
                var oldest = _order.Dequeue();
                if (_entries.TryGetValue(oldest.Key, out var current) && current.Generation == oldest.Generation)
                {
                    _entries.Remove(oldest.Key);
                    _evictionCount++;
                }
            }
            _entries[key] = (value, generation);
            _order.Enqueue((key, generation));
            CompactOrderIfNeededLocked();
            return value;
        }
    }

    public bool Remove(TKey key)
    {
        lock (_sync)
        {
            bool removed = _entries.Remove(key);
            if (removed) CompactOrderIfNeededLocked();
            return removed;
        }
    }

    private void CompactOrderIfNeededLocked()
    {
        if (_order.Count <= _maxEntries * 2) return;
        var live = new List<(TKey Key, ulong Generation)>(_entries.Count);
        foreach (var (k, entry) in _entries)
            live.Add((k, entry.Generation));
        live.Sort(static (a, b) => a.Generation.CompareTo(b.Generation));
        _order.Clear();
        for (int i = 0; i < live.Count; i++)
            _order.Enqueue(live[i]);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _order.Clear();
        }
    }

    public List<TValue> DrainAndClear()
    {
        lock (_sync)
        {
            var drained = new List<TValue>(_entries.Count);
            foreach (var entry in _entries.Values)
                drained.Add(entry.Value);
            _entries.Clear();
            _order.Clear();
            return drained;
        }
    }
}
