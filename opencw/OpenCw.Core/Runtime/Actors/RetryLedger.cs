namespace OpenCommonwealth;

public sealed class RetryLedger
{
    public const int MaxAttempts = 3;
    public const double CooldownSeconds = 30;

    public sealed record RetryBatch(string InstallRoot, IReadOnlyList<string> Entries);

    private readonly Dictionary<string, (int Count, double Next)> _attempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<double> _now;

    public RetryLedger(Func<double>? clock = null) =>
        _now = clock ?? (() => Environment.TickCount64 / 1000.0);

    private bool Due(string key, double now) =>
        !_attempts.TryGetValue(key, out var a) || (a.Count < MaxAttempts && now >= a.Next);

    private bool ClaimDue(string key, double now)
    {
        if (!Due(key, now)) return false;
        _attempts[key] = (_attempts.GetValueOrDefault(key).Count + 1, now + CooldownSeconds);
        return true;
    }

    public bool HasUnclaimed(string skeletonEntry, IEnumerable<string> entries)
    {
        double now = _now();
        lock (_attempts)
        {
            foreach (var e in entries)
                if (Due(skeletonEntry + "|" + e, now)) return true;
            return false;
        }
    }

    public List<string> Claim(string skeletonEntry, IEnumerable<string> entries)
    {
        double now = _now();
        lock (_attempts)
        {
            var claimed = new List<string>();
            foreach (var e in entries)
                if (ClaimDue(skeletonEntry + "|" + e, now)) claimed.Add(e);
            return claimed;
        }
    }

    public double? NextRetryDelaySeconds(string skeletonEntry, IEnumerable<string> entries)
    {
        double now = _now();
        double? earliest = null;
        lock (_attempts)
        {
            foreach (var e in entries)
            {
                if (_attempts.TryGetValue(skeletonEntry + "|" + e, out var a) && a.Count < MaxAttempts && a.Next > now)
                {
                    double delay = a.Next - now;
                    if (earliest is null || delay < earliest.Value) earliest = delay;
                }
            }
        }
        return earliest;
    }

    public RetryBatch? TryClaim(string skeletonEntry, IEnumerable<string> pending, Func<string?> installRoot)
    {
        double now = _now();
        lock (_attempts)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var due = new List<string>();
            foreach (var e in pending)
                if (seen.Add(e) && Due(skeletonEntry + "|" + e, now)) due.Add(e);
            if (due.Count == 0 || installRoot() is not { } root) return null;
            var claimed = new List<string>(due.Count);
            for (int i = 0; i < due.Count; i++)
                if (ClaimDue(skeletonEntry + "|" + due[i], now)) claimed.Add(due[i]);
            return claimed.Count == 0 ? null : new RetryBatch(root, claimed);
        }
    }
}
