using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Combat;

/// <summary>Snapshot of a known hostile actor evaluated for multi-target threat selection.</summary>
public readonly record struct CombatThreatSnapshot(
    string RefKey,
    float DistanceMeters,
    bool Visible,
    bool Reachable,
    float WeaponThreat = 1f,
    int AttackerCount = 0,
    float LastSeenSecondsAgo = 0f);

/// <summary>Accumulated per-target threat entry tracked across a combat encounter.</summary>
public sealed class CombatThreatEntry
{
    public CombatThreatEntry(string refKey)
    {
        RefKey = refKey ?? throw new ArgumentNullException(nameof(refKey));
    }

    public string RefKey { get; }
    public float DamageDealt { get; internal set; }
    public float DistanceMeters { get; internal set; } = float.PositiveInfinity;
    public bool Visible { get; internal set; }
    public bool Reachable { get; internal set; } = true;
    public float WeaponThreat { get; internal set; } = 1f;
    public int AttackerCount { get; internal set; }
    public float LastSeenAt { get; internal set; }
    public float LastHitAt { get; internal set; } = float.NegativeInfinity;
}

/// <summary>
/// Tracks all known hostile combatants and scores them dynamically so NPCs retarget
/// higher-threat, closer, visible, or reachable enemies with switching hysteresis.
/// </summary>
public sealed class CombatThreatScorer
{
    public const float SwitchHysteresisRatio = 1.25f;
    public const float RecentHitWindowSeconds = 4f;
    public const float UnreachablePenalty = 0.25f;
    public const float UnseenPenalty = 0.55f;
    public const float DamageMemoryDecayPerSecond = 2f;

    private readonly Dictionary<string, CombatThreatEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _entries.Count;

    public bool Contains(string refKey) => !string.IsNullOrWhiteSpace(refKey) && _entries.ContainsKey(refKey);

    public IReadOnlyCollection<CombatThreatEntry> Entries => _entries.Values;

    public void Clear() => _entries.Clear();

    public void Remove(string refKey)
    {
        if (!string.IsNullOrWhiteSpace(refKey))
            _entries.Remove(refKey);
    }

    public void RecordDamage(string attackerRefKey, float damage, float clock, float distanceMeters = float.NaN)
    {
        if (string.IsNullOrWhiteSpace(attackerRefKey) || !float.IsFinite(damage) || damage <= 0f) return;
        var entry = GetOrAdd(attackerRefKey, clock);
        float elapsed = float.IsFinite(entry.LastHitAt) ? Math.Max(0f, clock - entry.LastHitAt) : 0f;
        entry.DamageDealt = Math.Max(0f, entry.DamageDealt - elapsed * DamageMemoryDecayPerSecond) + damage;
        entry.LastHitAt = clock;
        entry.LastSeenAt = clock;
        if (float.IsFinite(distanceMeters) && distanceMeters >= 0f)
            entry.DistanceMeters = distanceMeters;
    }

    public void Observe(in CombatThreatSnapshot snapshot, float clock)
    {
        if (string.IsNullOrWhiteSpace(snapshot.RefKey)) return;
        var entry = GetOrAdd(snapshot.RefKey, clock);
        entry.DistanceMeters = float.IsFinite(snapshot.DistanceMeters) && snapshot.DistanceMeters >= 0f
            ? snapshot.DistanceMeters
            : float.PositiveInfinity;
        entry.Visible = snapshot.Visible;
        entry.Reachable = snapshot.Reachable;
        entry.WeaponThreat = float.IsFinite(snapshot.WeaponThreat) && snapshot.WeaponThreat > 0f
            ? snapshot.WeaponThreat
            : 1f;
        entry.AttackerCount = Math.Max(0, snapshot.AttackerCount);
        float age = float.IsFinite(snapshot.LastSeenSecondsAgo) && snapshot.LastSeenSecondsAgo >= 0f
            ? snapshot.LastSeenSecondsAgo
            : 0f;
        entry.LastSeenAt = snapshot.Visible ? clock : Math.Min(entry.LastSeenAt, clock - age);
    }

    public float ScoreOf(CombatThreatEntry entry, float clock)
    {
        if (entry is null) return 0f;
        float dist = float.IsFinite(entry.DistanceMeters) && entry.DistanceMeters >= 0f
            ? entry.DistanceMeters
            : 100f;
        // Proximity weight favors immediate threats (point-blank = ~1.0, 20m = ~0.33, 50m = ~0.17).
        float proximity = 10f / (10f + dist);
        float hitAge = float.IsFinite(entry.LastHitAt) ? Math.Max(0f, clock - entry.LastHitAt) : float.PositiveInfinity;
        float decayedDamage = hitAge < float.PositiveInfinity
            ? Math.Max(0f, entry.DamageDealt - hitAge * DamageMemoryDecayPerSecond * 0.25f)
            : 0f;
        float damageWeight = decayedDamage / 25f;
        float recentHitBonus = hitAge <= RecentHitWindowSeconds ? 0.6f * (1f - hitAge / RecentHitWindowSeconds) : 0f;
        float weaponWeight = Math.Clamp(entry.WeaponThreat, 0.25f, 4f) * 0.35f;
        float crowdingFactor = 1f / (1f + entry.AttackerCount * 0.2f);
        float score = (proximity * 1.4f + damageWeight + recentHitBonus + weaponWeight) * crowdingFactor;
        if (!entry.Visible) score *= UnseenPenalty;
        if (!entry.Reachable) score *= UnreachablePenalty;
        return score;
    }

    public string? PickBest(string? currentTargetKey, float clock, Func<string, bool>? isAliveAndHostile = null, float hysteresisRatio = SwitchHysteresisRatio)
    {
        float ratio = float.IsFinite(hysteresisRatio) && hysteresisRatio >= 1f ? hysteresisRatio : SwitchHysteresisRatio;
        string? bestKey = null;
        float bestScore = float.NegativeInfinity;
        float currentScore = float.NegativeInfinity;
        bool currentValid = false;

        List<string>? stale = null;
        foreach (var kvp in _entries)
        {
            var entry = kvp.Value;
            if (isAliveAndHostile is not null && !isAliveAndHostile(entry.RefKey))
            {
                (stale ??= []).Add(entry.RefKey);
                continue;
            }
            float score = ScoreOf(entry, clock);
            if (currentTargetKey is not null && string.Equals(entry.RefKey, currentTargetKey, StringComparison.OrdinalIgnoreCase))
            {
                currentScore = score;
                currentValid = entry.Reachable || !HasAnyReachable(isAliveAndHostile);
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestKey = entry.RefKey;
            }
        }

        if (stale is not null)
        {
            for (int i = 0; i < stale.Count; i++)
                _entries.Remove(stale[i]);
        }

        if (bestKey is null) return null;
        if (currentValid && currentTargetKey is not null
            && !string.Equals(bestKey, currentTargetKey, StringComparison.OrdinalIgnoreCase)
            && bestScore < currentScore * ratio)
        {
            return currentTargetKey;
        }
        return bestKey;
    }

    private bool HasAnyReachable(Func<string, bool>? isAliveAndHostile)
    {
        foreach (var entry in _entries.Values)
        {
            if (entry.Reachable && (isAliveAndHostile is null || isAliveAndHostile(entry.RefKey)))
                return true;
        }
        return false;
    }

    private CombatThreatEntry GetOrAdd(string refKey, float clock)
    {
        if (_entries.TryGetValue(refKey, out var existing)) return existing;
        var created = new CombatThreatEntry(refKey) { LastSeenAt = clock };
        _entries[refKey] = created;
        return created;
    }
}
