namespace OpenCommonwealth.Services.Papyrus.LiveState;

// Invariant: a lease is live only while unretired, stamped with a load-order session id, and that id is still current; Retire succeeds once.
public sealed class SessionLease
{
    public int Id { get; set; } = -1;
    public bool Retired { get; private set; }

    public bool IsCurrent(Func<int, bool> isCurrent) => Id >= 0 && isCurrent(Id);

    public bool IsLive(Func<int, bool> isCurrent) => !Retired && IsCurrent(isCurrent);

    public bool Retire()
    {
        if (Retired) return false;
        Retired = true;
        return true;
    }
}

public interface ISessionRetirementTarget
{
    void StopProcessing();
    void DetachStreams();
    void ClearQuestState();
    void DetachUi();
    void DisposeSession();
    void DisposePendingLoad();
    void ReleaseNode();
}

// Invariant: only the first retirement runs the teardown, streams detach before the session is disposed, and the node is released last.
public static class SessionRetirement
{
    public static bool Run(SessionLease lease, ISessionRetirementTarget target, bool releaseNode)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(target);
        if (!lease.Retire()) return false;
        target.StopProcessing();
        target.DetachStreams();
        target.ClearQuestState();
        target.DetachUi();
        target.DisposeSession();
        target.DisposePendingLoad();
        if (releaseNode) target.ReleaseNode();
        return true;
    }
}

// Invariant: an abandoned load disposes its session once the task arrives; a failed load disposes nothing and its exception is observed.
public static class PendingSessionLoad
{
    public static void Abandon<T>(Task<T> loading, Action<T> dispose)
    {
        ArgumentNullException.ThrowIfNull(loading);
        ArgumentNullException.ThrowIfNull(dispose);
        loading.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully) dispose(task.Result);
            else _ = task.Exception;
        }, TaskContinuationOptions.ExecuteSynchronously);
    }
}

public static class ReentrantRead
{
    public static T Run<T>(ReaderWriterLockSlim gate, Func<T> read)
    {
        if (gate.IsReadLockHeld || gate.IsUpgradeableReadLockHeld || gate.IsWriteLockHeld) return read();
        gate.EnterReadLock();
        try { return read(); }
        finally { gate.ExitReadLock(); }
    }
}
