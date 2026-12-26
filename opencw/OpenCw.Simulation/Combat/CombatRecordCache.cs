using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat;

public sealed class SessionValueCache<T>
{
    private int _session = -1;
    private bool _hasValue;
    private T _value = default!;

    public bool TryGetOrLoad(int sessionId, Func<(bool Ok, T Value)> load, out T value)
    {
        if (_hasValue && _session == sessionId)
        {
            value = _value;
            return true;
        }
        var (ok, loaded) = load();
        if (!ok)
        {
            value = default!;
            return false;
        }
        _session = sessionId;
        _value = loaded;
        _hasValue = true;
        value = loaded;
        return true;
    }

    public void Clear()
    {
        _session = -1;
        _hasValue = false;
        _value = default!;
    }
}

public sealed class SessionKeyedCache<TValue>(int maxEntries = 512)
{
    private readonly Dictionary<string, TValue> _entries = new(StringComparer.OrdinalIgnoreCase);
    private int _session = -1;

    public int Count => _entries.Count;

    public bool TryGetOrLoad(int sessionId, string key, Func<(bool Ok, TValue Value)> load, out TValue value)
    {
        if (_session != sessionId)
        {
            _entries.Clear();
            _session = sessionId;
        }
        if (_entries.TryGetValue(key, out var cached))
        {
            value = cached;
            return true;
        }
        var (ok, loaded) = load();
        if (!ok)
        {
            value = default!;
            return false;
        }
        if (_entries.Count >= maxEntries)
            _entries.Clear();
        _entries[key] = loaded;
        value = loaded;
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        _session = -1;
    }
}

public readonly record struct ContainerPromptKey(
    int SessionId,
    string RefKey,
    string BaseKey,
    bool Unlocked,
    bool Locked,
    ushort PlayerLevel)
{
    public bool Equals(ContainerPromptKey other) =>
        SessionId == other.SessionId
        && string.Equals(RefKey, other.RefKey, StringComparison.OrdinalIgnoreCase)
        && string.Equals(BaseKey, other.BaseKey, StringComparison.OrdinalIgnoreCase)
        && Unlocked == other.Unlocked
        && Locked == other.Locked
        && PlayerLevel == other.PlayerLevel;

    public override int GetHashCode() =>
        HashCode.Combine(SessionId, StringComparer.OrdinalIgnoreCase.GetHashCode(RefKey), StringComparer.OrdinalIgnoreCase.GetHashCode(BaseKey), Unlocked, Locked, PlayerLevel);
}

public sealed class ContainerPromptCache(int maxEntries = 256)
{
    private readonly Dictionary<ContainerPromptKey, bool> _entries = new();
    private int _session = -1;

    public int Count => _entries.Count;

    public bool TryGetOrLoad(ContainerPromptKey key, Func<(bool Ok, bool Empty)> load, out bool empty)
    {
        if (_session != key.SessionId)
        {
            _entries.Clear();
            _session = key.SessionId;
        }
        if (_entries.TryGetValue(key, out empty))
            return true;
        var (ok, loaded) = load();
        if (!ok)
        {
            empty = false;
            return false;
        }
        if (_entries.Count >= maxEntries)
            _entries.Clear();
        empty = loaded;
        _entries[key] = loaded;
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        _session = -1;
    }
}
