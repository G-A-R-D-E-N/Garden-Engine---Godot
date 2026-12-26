using System;
using System.Diagnostics.CodeAnalysis;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Services;

public static class LoadSession
{
    private static readonly object PlayerBaseGate = new();
    private static int _playerBaseSession = -1;
    private static Radicle.Interop.FormKey? _playerBaseKey;

    public static bool IsCurrent(object? env) => env != null && ReferenceEquals(env, GameLoader.Environment);

    public static bool IsCurrent(RecordSource? sources) => sources is not null && IsCurrent(sources.Environment);

    public static bool TryRead<T>(RecordSource sources, Func<T> read, [MaybeNullWhen(false)] out T value)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return TryRead(sources.Environment, read, out value);
    }

    internal static long? NativeEnvironmentPointer(RecordSource sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        try
        {
            var handle = sources.Environment.NativeHandle;
            return handle == IntPtr.Zero ? null : handle.ToInt64();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    internal static T WithEnvironment<T>(RecordSource sources, Func<RadicleEnvironment, T> read)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return read(sources.Environment);
    }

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

    internal static Radicle.Interop.FormKey? PlayerBaseKey(RecordSource sources) => PlayerBaseKey(sources.Environment);

    internal static Radicle.Interop.FormKey? PlayerBaseKey(RadicleEnvironment env)
    {
        lock (PlayerBaseGate)
        {
            if (_playerBaseSession == GameLoader.SessionId) return _playerBaseKey;
            if (env.FindEditorId(Interaction.PlayerIdentity.BaseEditorId, Interaction.PlayerIdentity.BaseSignature) is not { } found) return null;
            _playerBaseKey = env.Info(found).FormKey;
            _playerBaseSession = GameLoader.SessionId;
            return _playerBaseKey;
        }
    }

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

        public bool Changed(RecordSource sources) => Changed((object)sources.Environment);

        public bool Changed(object env)
        {
            if (Is(env)) return false;
            _env = env;
            return true;
        }
    }
}