using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Session;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

internal sealed class SessionRecordCache<TKey, TValue>(string label, IEqualityComparer<TKey>? comparer = null) where TKey : notnull
{
    private readonly SessionStampedLookup<TKey, TValue> _values = new(comparer);

    // Requires: main thread; the lookup is not thread-safe. A busy record lock returns null without caching.
    public TValue? Get(TKey key, Func<RecordSource, TValue?> read)
    {
        int sessionId = _values.EnterSession(GameLoader.SessionId);
        if (_values.TryGet(key, out var known)) return known;
        TValue? value = default;
        bool valid = false;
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
            GD.PushWarning($"[Audio] {label} {key}: {e.Message}");
            valid = e is RadicleException { Status: Radicle.Interop.Native.Status.ParseError };
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
        _values.Store(key, value, sessionId, GameLoader.SessionId, valid);
        return value;
    }
}
