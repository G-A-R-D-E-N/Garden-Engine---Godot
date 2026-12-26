using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public sealed class PerPlayerCrimeRegistry
{
    public const double DefaultViolentHostilityDurationSeconds = 180.0;

    private sealed class CrimeEntry
    {
        public int NonViolentBounty;
        public int ViolentBounty;
        public double? HostileUntilSeconds;
    }

    private readonly object _sync = new();
    private readonly Dictionary<PlayerId, Dictionary<string, CrimeEntry>> _playerCrimes = new();
    private readonly Dictionary<string, CrimeEntry> _sharedCrimes = new(StringComparer.OrdinalIgnoreCase);

    public double ViolentHostilityDurationSeconds { get; set; } = DefaultViolentHostilityDurationSeconds;

    public void RecordCrime(
        PlayerId offender,
        string factionKey,
        int bountyDelta,
        bool violent,
        double nowSeconds,
        bool sharedMode)
    {
        if (!offender.IsValid || string.IsNullOrWhiteSpace(factionKey))
        {
            return;
        }

        string faction = factionKey.Trim();
        double hostilityWindow = ViolentHostilityDurationSeconds > 0.0
            ? ViolentHostilityDurationSeconds
            : DefaultViolentHostilityDurationSeconds;

        lock (_sync)
        {
            if (sharedMode)
            {
                var entry = GetOrCreateSharedEntry(faction);
                ApplyCrime(entry, bountyDelta, violent, nowSeconds, hostilityWindow);
                return;
            }

            if (!_playerCrimes.TryGetValue(offender, out var map))
            {
                map = new Dictionary<string, CrimeEntry>(StringComparer.OrdinalIgnoreCase);
                _playerCrimes[offender] = map;
            }

            if (!map.TryGetValue(faction, out var playerEntry))
            {
                playerEntry = new CrimeEntry();
                map[faction] = playerEntry;
            }

            ApplyCrime(playerEntry, bountyDelta, violent, nowSeconds, hostilityWindow);
        }
    }

    public int GetBounty(PlayerId player, string factionKey, bool violent = false)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(factionKey))
        {
            return 0;
        }

        string faction = factionKey.Trim();
        lock (_sync)
        {
            int total = 0;
            if (_sharedCrimes.TryGetValue(faction, out var shared))
            {
                total += violent ? shared.ViolentBounty : shared.NonViolentBounty;
            }

            if (_playerCrimes.TryGetValue(player, out var map) &&
                map.TryGetValue(faction, out var entry))
            {
                total += violent ? entry.ViolentBounty : entry.NonViolentBounty;
            }

            return total;
        }
    }

    public bool IsFactionHostileToPlayer(PlayerId player, string factionKey, double nowSeconds)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(factionKey))
        {
            return false;
        }

        string faction = factionKey.Trim();
        lock (_sync)
        {
            if (_sharedCrimes.TryGetValue(faction, out var shared) && IsEntryHostile(shared, nowSeconds))
            {
                return true;
            }

            if (_playerCrimes.TryGetValue(player, out var map) &&
                map.TryGetValue(faction, out var entry) &&
                IsEntryHostile(entry, nowSeconds))
            {
                return true;
            }

            return false;
        }
    }

    public void ClearBounty(PlayerId player, string factionKey)
    {
        if (!player.IsValid || string.IsNullOrWhiteSpace(factionKey))
        {
            return;
        }

        string faction = factionKey.Trim();
        lock (_sync)
        {
            _sharedCrimes.Remove(faction);
            if (_playerCrimes.TryGetValue(player, out var map))
            {
                map.Remove(faction);
                if (map.Count == 0)
                {
                    _playerCrimes.Remove(player);
                }
            }
        }
    }

    public void ClearPlayer(PlayerId player)
    {
        if (!player.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _playerCrimes.Remove(player);
        }
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            _playerCrimes.Clear();
            _sharedCrimes.Clear();
        }
    }

    private CrimeEntry GetOrCreateSharedEntry(string factionKey)
    {
        if (!_sharedCrimes.TryGetValue(factionKey, out var entry))
        {
            entry = new CrimeEntry();
            _sharedCrimes[factionKey] = entry;
        }

        return entry;
    }

    private static void ApplyCrime(
        CrimeEntry entry,
        int bountyDelta,
        bool violent,
        double nowSeconds,
        double hostilityWindowSeconds)
    {
        if (violent)
        {
            entry.ViolentBounty = Math.Max(0, entry.ViolentBounty + bountyDelta);
            double expiry = nowSeconds + hostilityWindowSeconds;
            if (!entry.HostileUntilSeconds.HasValue || expiry > entry.HostileUntilSeconds.Value)
            {
                entry.HostileUntilSeconds = expiry;
            }
        }
        else
        {
            entry.NonViolentBounty = Math.Max(0, entry.NonViolentBounty + bountyDelta);
        }
    }

    private static bool IsEntryHostile(CrimeEntry entry, double nowSeconds)
    {
        return entry.ViolentBounty > 0 &&
               entry.HostileUntilSeconds is double hostileUntil &&
               nowSeconds < hostileUntil;
    }
}
