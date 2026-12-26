using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public readonly record struct ExpiredDialogueLock(
    string NpcRefKey,
    PlayerId Driver);

public sealed class DialogueLockManager
{
    public const double DefaultTimeoutSeconds = 120.0;

    private readonly object _gate = new();
    private readonly Dictionary<string, LockEntry> _locks = new(StringComparer.OrdinalIgnoreCase);

    public int ActiveLockCount
    {
        get
        {
            lock (_gate)
            {
                return _locks.Count;
            }
        }
    }

    public bool TryAcquire(
        string npcRefKey,
        PlayerId driver,
        double nowSeconds,
        out PlayerId currentDriver)
    {
        currentDriver = PlayerId.None;
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0 || !driver.IsValid)
        {
            return false;
        }

        lock (_gate)
        {
            if (_locks.TryGetValue(key, out var existing))
            {
                currentDriver = existing.Driver;
                if (existing.Driver == driver)
                {
                    existing.LastActivitySeconds = nowSeconds;
                    return true;
                }

                return false;
            }

            _locks[key] = new LockEntry(key, driver, nowSeconds);
            currentDriver = driver;
            return true;
        }
    }

    public bool Touch(string npcRefKey, PlayerId driver, double nowSeconds)
    {
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0 || !driver.IsValid)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out var existing) || existing.Driver != driver)
            {
                return false;
            }

            existing.LastActivitySeconds = nowSeconds;
            return true;
        }
    }

    public bool TryGetDriver(string npcRefKey, out PlayerId driver)
    {
        driver = PlayerId.None;
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out var existing))
            {
                return false;
            }

            driver = existing.Driver;
            return true;
        }
    }

    public bool IsLocked(string npcRefKey) => TryGetDriver(npcRefKey, out _);

    public bool Release(string npcRefKey, PlayerId driver)
    {
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0 || !driver.IsValid)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out var existing) || existing.Driver != driver)
            {
                return false;
            }

            _locks.Remove(key);
            return true;
        }
    }

    public IReadOnlyList<string> ReleaseAllForPlayer(PlayerId player)
    {
        if (!player.IsValid)
        {
            return Array.Empty<string>();
        }

        lock (_gate)
        {
            var released = new List<string>();
            foreach (var entry in _locks.Values)
            {
                if (entry.Driver == player)
                {
                    released.Add(entry.NpcRefKey);
                }
                else
                {
                    entry.Spectators.Remove(player);
                }
            }

            for (var i = 0; i < released.Count; i++)
            {
                _locks.Remove(released[i]);
            }

            return released;
        }
    }

    public void UpdateSpectators(string npcRefKey, IReadOnlyList<PlayerId> nearbyPlayers)
    {
        ArgumentNullException.ThrowIfNull(nearbyPlayers);
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out var existing))
            {
                return;
            }

            existing.Spectators.Clear();
            for (var i = 0; i < nearbyPlayers.Count; i++)
            {
                var candidate = nearbyPlayers[i];
                if (!candidate.IsValid || candidate == existing.Driver)
                {
                    continue;
                }

                if (!existing.Spectators.Contains(candidate))
                {
                    existing.Spectators.Add(candidate);
                }
            }
        }
    }

    public IReadOnlyList<PlayerId> GetSpectators(string npcRefKey)
    {
        var key = NormalizeKey(npcRefKey);
        if (key.Length == 0)
        {
            return Array.Empty<PlayerId>();
        }

        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out var existing) || existing.Spectators.Count == 0)
            {
                return Array.Empty<PlayerId>();
            }

            return existing.Spectators.ToArray();
        }
    }

    public IReadOnlyList<ExpiredDialogueLock> ExpireStaleLocks(
        double nowSeconds,
        double timeoutSeconds = DefaultTimeoutSeconds)
    {
        var clampedTimeout = timeoutSeconds < 0.0 ? 0.0 : timeoutSeconds;
        lock (_gate)
        {
            if (_locks.Count == 0)
            {
                return Array.Empty<ExpiredDialogueLock>();
            }

            List<ExpiredDialogueLock>? expired = null;
            foreach (var entry in _locks.Values)
            {
                if (nowSeconds - entry.LastActivitySeconds >= clampedTimeout)
                {
                    expired ??= new List<ExpiredDialogueLock>();
                    expired.Add(new ExpiredDialogueLock(entry.NpcRefKey, entry.Driver));
                }
            }

            if (expired == null)
            {
                return Array.Empty<ExpiredDialogueLock>();
            }

            for (var i = 0; i < expired.Count; i++)
            {
                _locks.Remove(expired[i].NpcRefKey);
            }

            return expired;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _locks.Clear();
        }
    }

    private static string NormalizeKey(string? npcRefKey) =>
        string.IsNullOrWhiteSpace(npcRefKey) ? string.Empty : npcRefKey.Trim();

    private sealed class LockEntry(string npcRefKey, PlayerId driver, double acquiredSeconds)
    {
        public string NpcRefKey { get; } = npcRefKey;
        public PlayerId Driver { get; } = driver;
        public double LastActivitySeconds { get; set; } = acquiredSeconds;
        public List<PlayerId> Spectators { get; } = new();
    }
}
