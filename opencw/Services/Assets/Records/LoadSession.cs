using System;
using System.Diagnostics.CodeAnalysis;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services;

public static class LoadSession
{
    public static bool IsCurrent(object? env) => env != null && ReferenceEquals(env, GameLoader.Environment);

    public static bool TryRead<T>(RadicleEnvironment env, Func<T> read, [MaybeNullWhen(false)] out T value)
    {
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
        try
        {
            if (!IsCurrent(env))
            {
                value = default;
                return false;
            }
            value = read();
            return true;
        }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    public static RecordSource Records => GameLoader.Records;

    // Requires: the calling thread does not already hold GameLoader.EnvLifetime; the lock is not reentrant.
    public static ReadHold Hold()
    {
        GameLoader.EnvLifetime.EnterReadLock();
        return default;
    }

    public readonly ref struct ReadHold
    {
        public void Dispose() => GameLoader.EnvLifetime.ExitReadLock();
    }

    public sealed class Stamp
    {
        private int _id = -1;

        public bool Stale => _id != GameLoader.SessionId;

        public void Sync() => _id = GameLoader.SessionId;

        public bool Changed()
        {
            if (!Stale) return false;
            Sync();
            return true;
        }
    }

    public sealed class EnvStamp
    {
        private object? _env;

        public bool Is(object? env) => ReferenceEquals(_env, env);

        public bool Changed(object env)
        {
            if (Is(env)) return false;
            _env = env;
            return true;
        }
    }
}