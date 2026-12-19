using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public enum PlayerClipLoadMode
{
    UseResourceCache,
    ReplaceResourceCache,
}

public static class PlayerFallbackRetryPolicy
{
    public static double InitialCooldown(double intervalSeconds) =>
        double.IsFinite(intervalSeconds) && intervalSeconds > 0.0 ? intervalSeconds : 0.0;

    public static bool AdvanceCooldown(ref double remainingSeconds, double deltaSeconds, double intervalSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0.0)
            return false;
        if (!double.IsFinite(remainingSeconds))
            remainingSeconds = InitialCooldown(intervalSeconds);
        remainingSeconds -= deltaSeconds;
        if (remainingSeconds > 0.0)
            return false;
        remainingSeconds = InitialCooldown(intervalSeconds);
        return true;
    }
}

public static class PlayerClipCachePolicy
{
    public const int MaxCachedClips = 256;
    public const int MaxResolvedPaths = 512;

    public static PlayerClipLoadMode ResolveLoadMode(bool forceReload) =>
        forceReload ? PlayerClipLoadMode.ReplaceResourceCache : PlayerClipLoadMode.UseResourceCache;

    public static bool IsMissingDiskFile(string resourcePath, ulong modified, ulong length) =>
        modified == 0UL
        && length == 0UL
        && !string.IsNullOrWhiteSpace(resourcePath)
        && !resourcePath.StartsWith("res://", StringComparison.OrdinalIgnoreCase);

    public static bool IsMissingClipFile(string resourcePath, ulong modified, ulong length, Func<string, bool> existsInVirtualFileSystem)
    {
        if (!IsMissingDiskFile(resourcePath, modified, length))
            return false;
        return !existsInVirtualFileSystem(resourcePath);
    }

    public static string NormalizeCacheKey(string path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Replace('\\', '/');
}

public sealed class PlayerClipSessionCache<TClip> where TClip : class
{
    private readonly object _sync = new();
    private readonly int _maxClips;
    private readonly int _maxResolvedPaths;
    private readonly Dictionary<string, (TClip Clip, ulong Generation)> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Key, ulong Generation)> _clipOrder = new();
    private readonly Dictionary<string, (string ResolvedPath, ulong Generation)> _resolvedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string Key, ulong Generation)> _resolvedOrder = new();
    private ulong _nextGeneration;

    public PlayerClipSessionCache(
        int maxClips = PlayerClipCachePolicy.MaxCachedClips,
        int maxResolvedPaths = PlayerClipCachePolicy.MaxResolvedPaths)
    {
        _maxClips = maxClips > 0 ? maxClips : 1;
        _maxResolvedPaths = maxResolvedPaths > 0 ? maxResolvedPaths : 1;
    }

    public int ClipCount
    {
        get
        {
            lock (_sync) return _clips.Count;
        }
    }

    public int ResolvedPathCount
    {
        get
        {
            lock (_sync) return _resolvedPaths.Count;
        }
    }

    public bool TryGetClip(string path, out TClip? clip)
    {
        string key = PlayerClipCachePolicy.NormalizeCacheKey(path);
        if (key.Length == 0)
        {
            clip = null;
            return false;
        }
        lock (_sync)
        {
            if (_clips.TryGetValue(key, out var entry))
            {
                clip = entry.Clip;
                return true;
            }
            clip = null;
            return false;
        }
    }

    public void StoreClip(string path, TClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        string key = PlayerClipCachePolicy.NormalizeCacheKey(path);
        if (key.Length == 0) return;
        lock (_sync)
        {
            ulong generation = ++_nextGeneration;
            if (_clips.ContainsKey(key))
            {
                _clips[key] = (clip, generation);
                _clipOrder.Enqueue((key, generation));
                TrimClipOrder();
                return;
            }
            while (_clips.Count >= _maxClips && _clipOrder.Count > 0)
            {
                var oldest = _clipOrder.Dequeue();
                if (IsLiveClip(oldest))
                    _clips.Remove(oldest.Key);
            }
            _clips[key] = (clip, generation);
            _clipOrder.Enqueue((key, generation));
            TrimClipOrder();
        }
    }

    internal int ClipOrderCount { get { lock (_sync) return _clipOrder.Count; } }

    internal int ResolvedOrderCount { get { lock (_sync) return _resolvedOrder.Count; } }

    private void TrimClipOrder() => TrimOrder(_clipOrder, IsLiveClip, _maxClips);

    private bool IsLiveClip((string Key, ulong Generation) entry) =>
        _clips.TryGetValue(entry.Key, out var current) && current.Generation == entry.Generation;

    private static void TrimOrder(Queue<(string Key, ulong Generation)> order, Func<(string Key, ulong Generation), bool> isLive, int max)
    {
        while (order.Count > 0 && !isLive(order.Peek()))
            order.Dequeue();
        if (order.Count <= max * 2) return;
        var count = order.Count;
        for (int i = 0; i < count; i++)
        {
            var entry = order.Dequeue();
            if (isLive(entry))
                order.Enqueue(entry);
        }
    }

    public bool TryGetResolvedPath(string rawPath, out string? resolvedPath)
    {
        string key = PlayerClipCachePolicy.NormalizeCacheKey(rawPath);
        if (key.Length == 0)
        {
            resolvedPath = null;
            return false;
        }
        lock (_sync)
        {
            if (_resolvedPaths.TryGetValue(key, out var entry))
            {
                resolvedPath = entry.ResolvedPath;
                return true;
            }
            resolvedPath = null;
            return false;
        }
    }

    public void StoreResolvedPath(string rawPath, string resolvedPath)
    {
        string key = PlayerClipCachePolicy.NormalizeCacheKey(rawPath);
        if (key.Length == 0 || string.IsNullOrWhiteSpace(resolvedPath)) return;
        string normalizedResolved = PlayerClipCachePolicy.NormalizeCacheKey(resolvedPath);
        lock (_sync)
        {
            ulong generation = ++_nextGeneration;
            if (_resolvedPaths.ContainsKey(key))
            {
                _resolvedPaths[key] = (normalizedResolved, generation);
                _resolvedOrder.Enqueue((key, generation));
                TrimResolvedOrder();
                return;
            }
            while (_resolvedPaths.Count >= _maxResolvedPaths && _resolvedOrder.Count > 0)
            {
                var oldest = _resolvedOrder.Dequeue();
                if (IsLiveResolved(oldest))
                    _resolvedPaths.Remove(oldest.Key);
            }
            _resolvedPaths[key] = (normalizedResolved, generation);
            _resolvedOrder.Enqueue((key, generation));
            TrimResolvedOrder();
        }
    }

    private void TrimResolvedOrder() => TrimOrder(_resolvedOrder, IsLiveResolved, _maxResolvedPaths);

    private bool IsLiveResolved((string Key, ulong Generation) entry) =>
        _resolvedPaths.TryGetValue(entry.Key, out var current) && current.Generation == entry.Generation;

    public void InvalidatePath(string rawPath, string? resolvedPath = null)
    {
        string rawKey = PlayerClipCachePolicy.NormalizeCacheKey(rawPath);
        string resolvedKey = resolvedPath is null ? string.Empty : PlayerClipCachePolicy.NormalizeCacheKey(resolvedPath);
        lock (_sync)
        {
            if (rawKey.Length > 0)
            {
                if (_resolvedPaths.Remove(rawKey, out var mapped) && mapped.ResolvedPath.Length > 0)
                    _clips.Remove(mapped.ResolvedPath);
                _clips.Remove(rawKey);
            }
            if (resolvedKey.Length > 0)
                _clips.Remove(resolvedKey);
            TrimClipOrder();
            TrimResolvedOrder();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _clips.Clear();
            _clipOrder.Clear();
            _resolvedPaths.Clear();
            _resolvedOrder.Clear();
        }
    }
}
