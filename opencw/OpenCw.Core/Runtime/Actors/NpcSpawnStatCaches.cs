using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core;

public sealed class NpcSpawnStatCaches
{
    private readonly Dictionary<string, float> _health = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _resistance = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _resistanceFailures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _displayNames = new(StringComparer.OrdinalIgnoreCase);
    private int _displayNameSession = -1;

    public void Reset()
    {
        _health.Clear();
        _resistance.Clear();
        _resistanceFailures.Clear();
        _displayNames.Clear();
    }

    public string? ResolveDisplayName(string npcKey, int sessionId, Func<string?> read)
    {
        if (_displayNameSession != sessionId)
        {
            _displayNames.Clear();
            _displayNameSession = sessionId;
        }
        if (_displayNames.TryGetValue(npcKey, out var cached))
        {
            return cached;
        }
        var resolved = read();
        if (resolved != null)
        {
            _displayNames[npcKey] = resolved;
        }
        return resolved;
    }

    public float? ResolveHealth(string npcKey, Func<float?> readProvenHealth)
    {
        if (_health.TryGetValue(npcKey, out var cached))
        {
            return cached;
        }
        if (readProvenHealth() is not { } health)
        {
            return null;
        }
        _health[npcKey] = health;
        return health;
    }

    public float? ResolveResistance(string npcKey, Func<float?> read, Action<string> logFailure)
    {
        if (_resistance.TryGetValue(npcKey, out var cached))
        {
            return cached;
        }
        float? readValue;
        try
        {
            readValue = read();
        }
        catch (Exception ex)
        {
            if (_resistanceFailures.Add(npcKey))
            {
                logFailure($"[NpcSpawn] resistance unread for {npcKey}, armor stays zero: {ex.Message}");
            }
            return null;
        }
        if (readValue is not { } value)
        {
            if (_resistanceFailures.Add(npcKey))
            {
                logFailure($"[NpcSpawn] resistance unproven for {npcKey}, armor stays zero");
            }
            return null;
        }
        if (!float.IsFinite(value) || value < 0f)
        {
            if (_resistanceFailures.Add(npcKey))
            {
                logFailure($"[NpcSpawn] resistance invalid for {npcKey}, armor stays zero");
            }
            _resistance[npcKey] = 0f;
            return 0f;
        }
        float resistance = Math.Max(0f, value);
        _resistance[npcKey] = resistance;
        return resistance;
    }
}
