using System.Threading;
using System.Threading.Tasks;
using OpenCommonwealth.Services.Ui.TextTags;

namespace OpenCommonwealth.Services.Ui.Records;

public sealed class AliasBindingCache
{
    private sealed record CacheEntry(int Session, ReferenceTagResolvers Resolvers, AliasBinder Binder);

    private readonly object _gate = new();
    private readonly object _warmGate = new();
    private int _session = -1;
    private int _failedSession = -1;
    private int _warmingSession = -1;
    private Task? _warmingTask;
    private volatile CacheEntry? _entry;

    public AliasBinder? Binder => _entry?.Binder;

    public int SessionForTests => Volatile.Read(ref _session);

    public ReferenceTagResolvers? CachedIfCurrentSession(bool hasLoadOrder, int sessionId)
    {
        if (!hasLoadOrder)
            return null;
        return _entry is { } entry && UiRecordSession.IsCurrentSession(entry.Session, sessionId) ? entry.Resolvers : null;
    }

    public Task WarmAsync(bool hasLoadOrder, int sessionId, Action prime)
    {
        ArgumentNullException.ThrowIfNull(prime);
        if (!hasLoadOrder)
            return Task.CompletedTask;
        if (CachedIfCurrentSession(true, sessionId) is not null || UiRecordSession.IsCurrentSession(Volatile.Read(ref _failedSession), sessionId))
            return Task.CompletedTask;
        lock (_warmGate)
        {
            if (CachedIfCurrentSession(true, sessionId) is not null || UiRecordSession.IsCurrentSession(Volatile.Read(ref _failedSession), sessionId))
                return Task.CompletedTask;
            if (UiRecordSession.IsCurrentSession(_warmingSession, sessionId) && _warmingTask is { } running)
                return running;
            _warmingSession = sessionId;
            return _warmingTask = Task.Run(() => RunWarm(sessionId, prime));
        }
    }

    private void RunWarm(int sessionId, Action prime)
    {
        try
        {
            prime();
        }
        finally
        {
            lock (_warmGate)
            {
                if (UiRecordSession.IsCurrentSession(_warmingSession, sessionId))
                    _warmingTask = null;
            }
        }
    }

    public ReferenceTagResolvers? Resolve(
        bool hasLoadOrder,
        int sessionId,
        object? activeRecords,
        object? recordEnvironment,
        object? liveEnvironment,
        Func<object, (ReferenceTagResolvers Resolvers, AliasBinder Binder)> build)
    {
        if (!hasLoadOrder)
            return null;
        if (CachedIfCurrentSession(true, sessionId) is { } cached)
            return cached;
        return RebuildWhenStale(sessionId, activeRecords, recordEnvironment, liveEnvironment, build);
    }

    public ReferenceTagResolvers? RebuildWhenStale(
        int sessionId,
        object? activeRecords,
        object? recordEnvironment,
        object? liveEnvironment,
        Func<object, (ReferenceTagResolvers Resolvers, AliasBinder Binder)> build)
    {
        lock (_gate)
        {
            if (TryGetCached(sessionId, out var cached))
                return cached;
            if (UiRecordSession.IsCurrentSession(Volatile.Read(ref _failedSession), sessionId))
                return null;
            if (activeRecords is null || !UiRecordSession.IsLiveEnvironment(recordEnvironment, liveEnvironment))
                return null;
            Volatile.Write(ref _session, sessionId);
            Volatile.Write(ref _failedSession, -1);
            _entry = null;
            (ReferenceTagResolvers Resolvers, AliasBinder Binder) built;
            try
            {
                built = build(activeRecords);
            }
            catch
            {
                Volatile.Write(ref _failedSession, sessionId);
                throw;
            }
            _entry = new CacheEntry(sessionId, built.Resolvers, built.Binder);
            return built.Resolvers;
        }
    }

    public static T ReadLocked<T>(ReaderWriterLockSlim gate, Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(read);
        bool owned = !gate.IsReadLockHeld && !gate.IsWriteLockHeld;
        if (owned) gate.EnterReadLock();
        try
        {
            return read();
        }
        finally { if (owned) gate.ExitReadLock(); }
    }

    public static string? NameFor(object heldRecords, object? activeRecords, Func<string?> lookup) =>
        UiRecordSession.IsSameRecords(heldRecords, activeRecords) ? lookup() : null;

    private bool TryGetCached(int sessionId, out ReferenceTagResolvers? resolvers)
    {
        if (_entry is { } entry && UiRecordSession.IsCurrentSession(entry.Session, sessionId))
        {
            resolvers = entry.Resolvers;
            return true;
        }
        resolvers = null;
        return false;
    }
}