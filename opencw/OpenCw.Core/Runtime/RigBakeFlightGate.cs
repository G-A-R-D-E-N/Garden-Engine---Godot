using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace OpenCommonwealth.Core;

public sealed class RigBakeFlightGate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Action<bool, bool>>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private int _pending;

    public int PendingCount => Volatile.Read(ref _pending);

    public bool IsInFlight(string rigKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rigKey);
        lock (_gate)
        {
            return _inFlight.ContainsKey(rigKey);
        }
    }

    public bool TryJoinOrStart(string rigKey, Action<bool, bool> onComplete)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rigKey);
        ArgumentNullException.ThrowIfNull(onComplete);
        lock (_gate)
        {
            if (_inFlight.TryGetValue(rigKey, out var waiters))
            {
                waiters.Add(onComplete);
                return false;
            }
            _inFlight[rigKey] = [onComplete];
            Interlocked.Increment(ref _pending);
            return true;
        }
    }

    public IReadOnlyList<Action<bool, bool>> Complete(string rigKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rigKey);
        lock (_gate)
        {
            if (!_inFlight.Remove(rigKey, out var waiters))
                return Array.Empty<Action<bool, bool>>();
            Interlocked.Decrement(ref _pending);
            return waiters;
        }
    }

    public void CompleteAndNotify(string rigKey, bool ok, bool baked)
    {
        var waiters = Complete(rigKey);
        List<Exception>? errors = null;
        foreach (var waiter in waiters)
        {
            try { waiter(ok, baked); }
            catch (Exception ex) { (errors ??= new List<Exception>()).Add(ex); }
        }
        if (errors is null) return;
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        throw new AggregateException(errors);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _inFlight.Clear();
            Interlocked.Exchange(ref _pending, 0);
        }
    }
}
