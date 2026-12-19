using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Compression;

public sealed class BoundedByteLruCache<TKey, TValue> where TKey : notnull
{
    private readonly long _capacityBytes;
    private readonly Dictionary<TKey, LinkedListNode<CacheEntry>> _map;
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly object _gate = new();
    private long _currentBytes;
    private long _hits;
    private long _misses;
    private long _evictions;

    public BoundedByteLruCache(long capacityBytes, IEqualityComparer<TKey>? comparer = null)
    {
        if (capacityBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacityBytes), capacityBytes, "Cache capacity must be positive.");
        _capacityBytes = capacityBytes;
        _map = new Dictionary<TKey, LinkedListNode<CacheEntry>>(comparer);
    }

    public long CapacityBytes => _capacityBytes;

    public long CurrentBytes
    {
        get { lock (_gate) return _currentBytes; }
    }

    public int Count
    {
        get { lock (_gate) return _map.Count; }
    }

    public long Hits
    {
        get { lock (_gate) return _hits; }
    }

    public long Misses
    {
        get { lock (_gate) return _misses; }
    }

    public long Evictions
    {
        get { lock (_gate) return _evictions; }
    }

    public bool ContainsKey(TKey key)
    {
        lock (_gate)
            return _map.ContainsKey(key);
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out LinkedListNode<CacheEntry>? node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                _hits++;
                value = node.Value.Value;
                return true;
            }

            _misses++;
            value = default!;
            return false;
        }
    }

    public bool TryAddOrUpdate(TKey key, TValue value, long sizeBytes)
    {
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), sizeBytes, "Entry size must be non-negative.");
        if (sizeBytes > _capacityBytes)
            return false;

        lock (_gate)
        {
            if (_map.TryGetValue(key, out LinkedListNode<CacheEntry>? existing))
            {
                _currentBytes -= existing.Value.SizeBytes;
                _lru.Remove(existing);
                EvictToFitLocked(sizeBytes);
                existing.Value = new CacheEntry(key, value, sizeBytes);
                _lru.AddFirst(existing);
                _currentBytes += sizeBytes;
                return true;
            }

            EvictToFitLocked(sizeBytes);
            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, value, sizeBytes));
            _map[key] = node;
            _lru.AddFirst(node);
            _currentBytes += sizeBytes;
            return true;
        }
    }

    public bool TryAdd(TKey key, TValue value, long sizeBytes)
    {
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), sizeBytes, "Entry size must be non-negative.");
        if (sizeBytes > _capacityBytes)
            return false;

        lock (_gate)
        {
            if (_map.ContainsKey(key))
                return false;

            EvictToFitLocked(sizeBytes);
            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, value, sizeBytes));
            _map[key] = node;
            _lru.AddFirst(node);
            _currentBytes += sizeBytes;
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
            _currentBytes = 0;
        }
    }

    private void EvictToFitLocked(long incomingBytes)
    {
        while (_lru.Last is { } tail && incomingBytes > _capacityBytes - _currentBytes)
        {
            _lru.RemoveLast();
            _map.Remove(tail.Value.Key);
            _currentBytes -= tail.Value.SizeBytes;
            _evictions++;
        }
    }

    private readonly record struct CacheEntry(TKey Key, TValue Value, long SizeBytes);
}

public sealed class StripedLockPool
{
    private readonly object[] _stripes;
    private readonly int _mask;

    public StripedLockPool(int stripeCount = 256)
    {
        if (stripeCount <= 0 || (stripeCount & (stripeCount - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(stripeCount), stripeCount, "Stripe count must be a positive power of two.");
        _stripes = new object[stripeCount];
        for (int i = 0; i < stripeCount; i++)
            _stripes[i] = new object();
        _mask = stripeCount - 1;
    }

    public int StripeCount => _stripes.Length;

    public object GetLock(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(key);
        return _stripes[hash & _mask];
    }
}

public static class ConverterWorkerPolicy
{
    public const long DefaultGiPlainCacheBytes = 256L * 1024L * 1024L;

    public static int ComputePackWorkers(int processorCount, long availableMemoryMb)
    {
        int cores = Math.Max(1, processorCount);
        int cpuTarget = Math.Clamp((cores * 3) / 4, 2, 16);
        if (availableMemoryMb <= 0)
            return cpuTarget;
        int memCap = (int)Math.Clamp(availableMemoryMb / 1024L, 2L, 16L);
        return Math.Min(cpuTarget, memCap);
    }
}
