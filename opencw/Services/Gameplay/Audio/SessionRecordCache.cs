using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Session;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

internal sealed class SessionRecordCache<TKey, TValue>(string label, IEqualityComparer<TKey>? comparer = null) where TKey : notnull
{
    private const long FailureCooldownMs = 10_000;
    private readonly object _gate = new();
    private readonly SessionStampedLookup<TKey, TValue> _values = new(comparer);
    private readonly Dictionary<TKey, long> _failedUntilMs = new(comparer);
    private int _failedSessionId = -1;

    public bool HasCached(TKey key)
    {
        lock (_gate)
        {
            _values.EnterSession(GameLoader.SessionId);
            return _values.TryGet(key, out _);
        }
    }

    public TValue? Get(TKey key, Func<RecordSource, TValue?> read)
    {
        int sessionId;
        long now = System.Environment.TickCount64;
        lock (_gate)
        {
            sessionId = _values.EnterSession(GameLoader.SessionId);
            if (_failedSessionId != sessionId)
            {
                _failedUntilMs.Clear();
                _failedSessionId = sessionId;
            }
            if (_values.TryGet(key, out var known)) return known;
            if (_failedUntilMs.TryGetValue(key, out var retryAt) && now < retryAt) return default;
        }
        TValue? value = default;
        bool valid = false;
        bool failed = false;
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere && !GameLoader.EnvLifetime.TryEnterReadLock(0)) return default;
        try
        {
            if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment))
            {
                value = read(records);
                valid = true;
            }
        }
        catch (InvalidOperationException e)
        {
            bool shouldWarn;
            lock (_gate) shouldWarn = _values.TryMarkWarning(key, GameLoader.SessionId);
            if (shouldWarn) GD.PushWarning($"[Audio] {label} {key}: {e.Message}");
            failed = true;
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        lock (_gate)
        {
            if (valid)
            {
                _values.Store(key, value, sessionId, GameLoader.SessionId, true);
                _failedUntilMs.Remove(key);
            }
            else if (failed && _failedSessionId == GameLoader.SessionId)
            {
                _failedUntilMs[key] = System.Environment.TickCount64 + FailureCooldownMs;
            }
        }
        return value;
    }
}
