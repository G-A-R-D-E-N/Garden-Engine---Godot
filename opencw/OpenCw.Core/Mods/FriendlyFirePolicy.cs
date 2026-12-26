using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Native friendly-fire offence suppression policy (replaces Simple Offence Suppression):
/// prevents accidental stray player hits from immediately turning non-hostile allies hostile.
/// </summary>
public sealed class FriendlyFirePolicy
{
    public const string SettingId = "gameplay.simple_offence_suppression";
    public const int DefaultMaxAccidentalHits = 3;

    public static FriendlyFirePolicy Current { get; } = new();

    private readonly Dictionary<string, int> _hitCounts = new(StringComparer.OrdinalIgnoreCase);

    public bool Enabled { get; set; } = true;

    public int MaxAccidentalHits { get; set; } = DefaultMaxAccidentalHits;

    /// <summary>
    /// Evaluates whether a player hit on <paramref name="actorKey"/> should be suppressed
    /// (true = suppress hostility; false = allow normal hostility reaction).
    /// </summary>
    public bool ShouldSuppressHostility(string actorKey, bool isAlreadyHostile, bool isPlayerSneaking)
    {
        if (!Enabled || isAlreadyHostile || string.IsNullOrWhiteSpace(actorKey))
            return false;

        // Deliberate sneak-attacks on allies are never treated as accidental stray hits.
        if (isPlayerSneaking)
            return false;

        var count = _hitCounts.TryGetValue(actorKey, out var existing) ? existing + 1 : 1;
        _hitCounts[actorKey] = count;
        return count < Math.Max(1, MaxAccidentalHits);
    }

    public int HitCountFor(string actorKey) =>
        !string.IsNullOrWhiteSpace(actorKey) && _hitCounts.TryGetValue(actorKey, out var count) ? count : 0;

    public void ResetActor(string actorKey)
    {
        if (!string.IsNullOrWhiteSpace(actorKey))
            _hitCounts.Remove(actorKey);
    }

    public void ResetAll() => _hitCounts.Clear();
}
