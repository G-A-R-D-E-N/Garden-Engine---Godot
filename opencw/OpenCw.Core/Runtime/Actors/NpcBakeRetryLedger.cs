using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public sealed class SpawnRetryBudget(int max)
{
    private readonly Dictionary<string, int> _used = new(StringComparer.OrdinalIgnoreCase);

    public int RetryLimit { get; } = max;

    public bool TryTake(string key)
    {
        _used.TryGetValue(key, out int used);
        if (used >= RetryLimit)
        {
            return false;
        }
        _used[key] = used + 1;
        return true;
    }

    public int Used(string key)
    {
        return _used.GetValueOrDefault(key);
    }

    public void Reset(string key)
    {
        _used.Remove(key);
    }

    public void Clear()
    {
        _used.Clear();
    }
}

public sealed class NpcBakeFailureLedger
{
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);

    public string? LastFailedKey { get; private set; }

    public void ResetLastFailure()
    {
        LastFailedKey = null;
    }

    public void Clear()
    {
        _failed.Clear();
        LastFailedKey = null;
    }

    public bool HasFailed(string npcKey)
    {
        return _failed.Contains(npcKey);
    }

    public string? Wearable(string npcKey, string? outfit)
    {
        if (outfit == null)
        {
            return null;
        }
        return _failed.Contains(FormatOutfitKey(npcKey, outfit)) ? null : outfit;
    }

    public void RecordOutfitFailure(string npcKey, string outfit)
    {
        _failed.Add(FormatOutfitKey(npcKey, outfit));
    }

    public void RecordNpcFailure(string npcKey)
    {
        _failed.Add(npcKey);
        LastFailedKey = npcKey;
    }

    public bool ClearFailure(string? failedKey)
    {
        if (failedKey == null || !_failed.Remove(failedKey))
        {
            return false;
        }
        if (LastFailedKey != null && string.Equals(LastFailedKey, failedKey, StringComparison.OrdinalIgnoreCase))
        {
            LastFailedKey = null;
        }
        return true;
    }

    private static string FormatOutfitKey(string npcKey, string outfit)
    {
        return npcKey + "|" + outfit;
    }
}
