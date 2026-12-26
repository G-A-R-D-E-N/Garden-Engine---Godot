using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat;

public sealed class FriendHits
{
    private readonly Dictionary<string, List<double>> _hits = new(StringComparer.OrdinalIgnoreCase);

    public void Clear() => _hits.Clear();

    public bool Tolerates(string victim, int allowed, double forgetAfter, double now)
    {
        if (!_hits.TryGetValue(victim, out var hits)) _hits[victim] = hits = [];
        hits.RemoveAll(at => now - at > forgetAfter);
        hits.Add(now);
        return hits.Count <= allowed;
    }
}
