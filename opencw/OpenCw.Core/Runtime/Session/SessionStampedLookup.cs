using System.Collections.Generic;

namespace OpenCommonwealth.Session;

public sealed class SessionStampedLookup<TKey, TValue> where TKey : notnull
{
    private int _sessionId = -1;
    private readonly Dictionary<TKey, TValue?> _values;
    private readonly HashSet<TKey> _warned;

    public SessionStampedLookup(IEqualityComparer<TKey>? comparer = null)
    {
        var effectiveComparer = comparer ?? EqualityComparer<TKey>.Default;
        _values = new Dictionary<TKey, TValue?>(effectiveComparer);
        _warned = new HashSet<TKey>(effectiveComparer);
    }

    public int EnterSession(int sessionId)
    {
        if (_sessionId != sessionId)
        {
            _values.Clear();
            _warned.Clear();
            _sessionId = sessionId;
        }
        return sessionId;
    }

    public bool TryGet(TKey key, out TValue? value) => _values.TryGetValue(key, out value);

    public bool TryMarkWarning(TKey key, int sessionNow) =>
        _sessionId == sessionNow && _warned.Add(key);

    public void Store(TKey key, TValue? value, int sessionAtEntry, int sessionNow, bool persist)
    {
        if (persist && sessionAtEntry == sessionNow)
            _values[key] = value;
    }
}