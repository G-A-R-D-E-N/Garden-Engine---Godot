using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public readonly record struct VatsShotValidationResult(
    bool Allowed,
    string RejectReason,
    bool CriticalAuthorized);

public readonly record struct PlayerAfflictionEntry(
    string SourceKey,
    string EffectKey,
    double RemainingSeconds);

/// <summary>
/// Server-authoritative VATS coordinator for multiplayer sessions.
/// Enforces real-time VATS (no global time slow), Consensus Slow-Mo voting,
/// live moving-target/LOS auto-unlock, and server-side AP/critical validation.
/// </summary>
public sealed class MultiplayerVatsAuthority
{
    private readonly object _gate = new();
    private readonly Dictionary<PlayerId, string?> _playersInVats = new();

    public void EnterVats(PlayerId player, string? cellKey)
    {
        if (!player.IsValid) return;
        lock (_gate)
        {
            _playersInVats[player] = NormalizeCell(cellKey);
        }
    }

    public void ExitVats(PlayerId player)
    {
        if (!player.IsValid) return;
        lock (_gate)
        {
            _playersInVats.Remove(player);
        }
    }

    public bool IsPlayerInVats(PlayerId player)
    {
        if (!player.IsValid) return false;
        lock (_gate)
        {
            return _playersInVats.ContainsKey(player);
        }
    }

    public bool IsConsensusSlowMoActive(
        IReadOnlyList<(PlayerId Player, string? CellKey)> combatCluster,
        VatsMode mode)
    {
        if (mode != VatsMode.ConsensusSlowMotion || combatCluster is null || combatCluster.Count == 0)
        {
            return false;
        }

        lock (_gate)
        {
            var validMembers = 0;
            for (var i = 0; i < combatCluster.Count; i++)
            {
                var member = combatCluster[i];
                if (!member.Player.IsValid) continue;
                validMembers++;
                if (!_playersInVats.TryGetValue(member.Player, out var activeCell))
                {
                    return false;
                }
                if (!string.Equals(activeCell, NormalizeCell(member.CellKey), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return validMembers > 0;
        }
    }

    public static bool ShouldAutoUnlockTarget(
        bool targetAlive,
        bool hasLineOfSight,
        double distanceMeters,
        double maxRangeMeters)
    {
        if (!targetAlive || !hasLineOfSight)
        {
            return true;
        }
        if (!double.IsFinite(distanceMeters) || distanceMeters < 0.0)
        {
            return true;
        }
        var effectiveMax = double.IsFinite(maxRangeMeters) && maxRangeMeters > 0.0 ? maxRangeMeters : 120.0;
        return distanceMeters > effectiveMax;
    }

    public static VatsShotValidationResult ValidateVatsShot(
        PlayerId shooter,
        float currentAp,
        float apCost,
        bool useCritical,
        float critCharge,
        bool targetAlive,
        bool hasLineOfSight,
        double distanceMeters,
        double maxRangeMeters)
    {
        if (!shooter.IsValid)
        {
            return new VatsShotValidationResult(false, "Invalid shooter.", false);
        }
        if (ShouldAutoUnlockTarget(targetAlive, hasLineOfSight, distanceMeters, maxRangeMeters))
        {
            return new VatsShotValidationResult(false, "VATS target lost (dead, behind cover, or out of range).", false);
        }
        if (!float.IsFinite(currentAp) || !float.IsFinite(apCost) || apCost < 0f || currentAp + 0.01f < apCost)
        {
            return new VatsShotValidationResult(false, "Insufficient AP for VATS shot.", false);
        }
        var critAuthorized = false;
        if (useCritical)
        {
            if (!float.IsFinite(critCharge) || critCharge < 0.999f)
            {
                return new VatsShotValidationResult(false, "Critical meter is not charged.", false);
            }
            critAuthorized = true;
        }
        return new VatsShotValidationResult(true, string.Empty, critAuthorized);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _playersInVats.Clear();
        }
    }

    private static string? NormalizeCell(string? cellKey) =>
        string.IsNullOrWhiteSpace(cellKey) ? null : cellKey.Trim();
}

/// <summary>
/// Strictly per-player disease and affliction tracker for multiplayer sessions.
/// Prevents companion bites or teammate hits (such as Vault 81 Mole Rat Disease)
/// from infecting other players or the host.
/// </summary>
public sealed class PerPlayerAfflictionRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<PlayerId, Dictionary<string, PlayerAfflictionEntry>> _byPlayer = new();

    public bool RecordDirectHitAffliction(
        PlayerId victim,
        PlayerId? actualHitPlayer,
        bool hitWasCompanion,
        string sourceKey,
        string effectKey,
        double durationSeconds = double.PositiveInfinity)
    {
        if (!victim.IsValid || hitWasCompanion || !actualHitPlayer.HasValue || actualHitPlayer.Value != victim)
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(sourceKey))
        {
            return false;
        }

        var normalizedSource = sourceKey.Trim();
        var normalizedEffect = string.IsNullOrWhiteSpace(effectKey) ? normalizedSource : effectKey.Trim();
        var safeDuration = double.IsPositiveInfinity(durationSeconds)
            ? double.PositiveInfinity
            : (double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : double.PositiveInfinity);

        lock (_gate)
        {
            if (!_byPlayer.TryGetValue(victim, out var map))
            {
                map = new Dictionary<string, PlayerAfflictionEntry>(StringComparer.OrdinalIgnoreCase);
                _byPlayer[victim] = map;
            }
            map[normalizedSource] = new PlayerAfflictionEntry(normalizedSource, normalizedEffect, safeDuration);
            return true;
        }
    }

    public bool HasAffliction(PlayerId player, string sourceKey)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(sourceKey)) return false;
        lock (_gate)
        {
            return _byPlayer.TryGetValue(player, out var map) && map.ContainsKey(sourceKey.Trim());
        }
    }

    public IReadOnlyList<PlayerAfflictionEntry> GetActiveAfflictions(PlayerId player)
    {
        if (!player.IsValid) return Array.Empty<PlayerAfflictionEntry>();
        lock (_gate)
        {
            if (!_byPlayer.TryGetValue(player, out var map) || map.Count == 0)
            {
                return Array.Empty<PlayerAfflictionEntry>();
            }
            var list = new List<PlayerAfflictionEntry>(map.Count);
            foreach (var entry in map.Values)
            {
                list.Add(entry);
            }
            return list;
        }
    }

    public bool CureAffliction(PlayerId player, string sourceKey)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(sourceKey)) return false;
        lock (_gate)
        {
            return _byPlayer.TryGetValue(player, out var map) && map.Remove(sourceKey.Trim());
        }
    }

    public void ClearPlayer(PlayerId player)
    {
        if (!player.IsValid) return;
        lock (_gate)
        {
            _byPlayer.Remove(player);
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _byPlayer.Clear();
        }
    }
}

/// <summary>
/// Centralized policy preventing single-player pause, popup freeze, and global time-scale
/// mutations from stalling or desyncing networked multiplayer sessions.
/// </summary>
public static class MultiplayerPausePolicy
{
    public static bool ShouldAllowWorldPause(bool isNetworked) => !isNetworked;

    public static bool ShouldAllowGlobalTimeScaleChange(
        bool isNetworked,
        VatsMode vatsMode,
        bool consensusSlowMoActive)
    {
        if (!isNetworked)
        {
            return true;
        }
        return vatsMode == VatsMode.ConsensusSlowMotion && consensusSlowMoActive;
    }

    public static bool ShouldAllowGuestQuickSaveLoad(bool isNetworked, bool isHost) =>
        !isNetworked || isHost;
}
