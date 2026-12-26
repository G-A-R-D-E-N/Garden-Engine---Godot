using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum WorldInteractionLockKind : byte
{
    PowerArmorFrame = 1,
    Workbench = 2,
    Lockpick = 3,
    Terminal = 4,
}

public sealed record WorldInteractionLock(
    string TargetRefKey,
    WorldInteractionLockKind Kind,
    PlayerId Owner,
    double AcquiredAtSeconds,
    double LastTouchedSeconds);

public sealed class WorldInteractionLockManager
{
    public const double DefaultTimeoutSeconds = 120.0;

    private readonly object _sync = new();
    private readonly Dictionary<string, WorldInteractionLock> _locks = new(StringComparer.OrdinalIgnoreCase);

    public bool TryAcquire(
        string targetRefKey,
        WorldInteractionLockKind kind,
        PlayerId owner,
        double nowSeconds,
        out PlayerId currentOwner)
    {
        currentOwner = PlayerId.None;
        if (string.IsNullOrWhiteSpace(targetRefKey) || !owner.IsValid)
        {
            return false;
        }

        string key = targetRefKey.Trim();
        lock (_sync)
        {
            if (_locks.TryGetValue(key, out var existing))
            {
                if (existing.Owner == owner)
                {
                    _locks[key] = existing with { LastTouchedSeconds = nowSeconds, Kind = kind };
                    currentOwner = owner;
                    return true;
                }

                currentOwner = existing.Owner;
                return false;
            }

            _locks[key] = new WorldInteractionLock(key, kind, owner, nowSeconds, nowSeconds);
            currentOwner = owner;
            return true;
        }
    }

    public bool Release(string targetRefKey, PlayerId owner)
    {
        if (string.IsNullOrWhiteSpace(targetRefKey) || !owner.IsValid)
        {
            return false;
        }

        string key = targetRefKey.Trim();
        lock (_sync)
        {
            if (!_locks.TryGetValue(key, out var existing) || existing.Owner != owner)
            {
                return false;
            }

            return _locks.Remove(key);
        }
    }

    public int ReleaseAllForPlayer(PlayerId owner)
    {
        if (!owner.IsValid)
        {
            return 0;
        }

        lock (_sync)
        {
            if (_locks.Count == 0)
            {
                return 0;
            }

            List<string>? keysToRemove = null;
            foreach (var pair in _locks)
            {
                if (pair.Value.Owner == owner)
                {
                    keysToRemove ??= new List<string>();
                    keysToRemove.Add(pair.Key);
                }
            }

            if (keysToRemove is null)
            {
                return 0;
            }

            for (int i = 0; i < keysToRemove.Count; i++)
            {
                _locks.Remove(keysToRemove[i]);
            }

            return keysToRemove.Count;
        }
    }

    public bool TryGetOwner(string targetRefKey, out WorldInteractionLock? activeLock)
    {
        activeLock = null;
        if (string.IsNullOrWhiteSpace(targetRefKey))
        {
            return false;
        }

        lock (_sync)
        {
            return _locks.TryGetValue(targetRefKey.Trim(), out activeLock);
        }
    }

    public int ExpireStaleLocks(double nowSeconds, double timeoutSeconds = DefaultTimeoutSeconds)
    {
        double limit = timeoutSeconds > 0.0 ? timeoutSeconds : DefaultTimeoutSeconds;
        lock (_sync)
        {
            if (_locks.Count == 0)
            {
                return 0;
            }

            List<string>? expired = null;
            foreach (var pair in _locks)
            {
                if (nowSeconds - pair.Value.LastTouchedSeconds >= limit)
                {
                    expired ??= new List<string>();
                    expired.Add(pair.Key);
                }
            }

            if (expired is null)
            {
                return 0;
            }

            for (int i = 0; i < expired.Count; i++)
            {
                _locks.Remove(expired[i]);
            }

            return expired.Count;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _locks.Clear();
        }
    }
}

public enum CompanionOwnershipPolicy : byte
{
    HostOnly = 0,
    OnePerPlayer = 1,
    Disabled = 2,
}

public sealed class CompanionOwnershipRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, PlayerId> _owners = new(StringComparer.OrdinalIgnoreCase);

    public CompanionOwnershipPolicy Policy { get; set; } = CompanionOwnershipPolicy.OnePerPlayer;

    public bool TryClaim(string companionRefKey, PlayerId owner, out PlayerId existingOwner)
    {
        existingOwner = PlayerId.None;
        if (string.IsNullOrWhiteSpace(companionRefKey) || !owner.IsValid)
        {
            return false;
        }

        string key = companionRefKey.Trim();
        lock (_sync)
        {
            if (_owners.TryGetValue(key, out var current))
            {
                existingOwner = current;
                return current == owner;
            }

            _owners[key] = owner;
            existingOwner = owner;
            return true;
        }
    }

    public bool TryClaim(
        string companionRefKey,
        PlayerId owner,
        bool isHost,
        out PlayerId existingOwner,
        out string rejectReason)
    {
        existingOwner = PlayerId.None;
        rejectReason = string.Empty;

        if (string.IsNullOrWhiteSpace(companionRefKey) || !owner.IsValid)
        {
            rejectReason = "Invalid companion or player identifier.";
            return false;
        }

        string key = companionRefKey.Trim();
        lock (_sync)
        {
            if (Policy == CompanionOwnershipPolicy.Disabled)
            {
                rejectReason = "Companions are disabled by session policy.";
                return false;
            }

            if (Policy == CompanionOwnershipPolicy.HostOnly && !isHost)
            {
                rejectReason = "Only the host may claim companions in this session.";
                return false;
            }

            if (_owners.TryGetValue(key, out var current))
            {
                existingOwner = current;
                if (current == owner)
                {
                    return true;
                }

                rejectReason = "Companion is already claimed by another player.";
                return false;
            }

            if (Policy == CompanionOwnershipPolicy.OnePerPlayer)
            {
                foreach (var pair in _owners)
                {
                    if (pair.Value == owner)
                    {
                        existingOwner = owner;
                        rejectReason = "Player already has an active companion.";
                        return false;
                    }
                }
            }

            _owners[key] = owner;
            existingOwner = owner;
            return true;
        }
    }

    public bool Release(string companionRefKey, PlayerId owner)
    {
        if (string.IsNullOrWhiteSpace(companionRefKey) || !owner.IsValid)
        {
            return false;
        }

        string key = companionRefKey.Trim();
        lock (_sync)
        {
            if (!_owners.TryGetValue(key, out var current) || current != owner)
            {
                return false;
            }

            return _owners.Remove(key);
        }
    }

    public int ReleaseAllForPlayer(PlayerId owner)
    {
        if (!owner.IsValid)
        {
            return 0;
        }

        lock (_sync)
        {
            if (_owners.Count == 0)
            {
                return 0;
            }

            List<string>? toRemove = null;
            foreach (var pair in _owners)
            {
                if (pair.Value == owner)
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(pair.Key);
                }
            }

            if (toRemove is null)
            {
                return 0;
            }

            for (int i = 0; i < toRemove.Count; i++)
            {
                _owners.Remove(toRemove[i]);
            }

            return toRemove.Count;
        }
    }

    public bool IsOwnedBy(string companionRefKey, PlayerId player)
    {
        if (string.IsNullOrWhiteSpace(companionRefKey) || !player.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            return _owners.TryGetValue(companionRefKey.Trim(), out var current) && current == player;
        }
    }

    public bool TryGetOwner(string companionRefKey, out PlayerId owner)
    {
        owner = PlayerId.None;
        if (string.IsNullOrWhiteSpace(companionRefKey))
        {
            return false;
        }

        lock (_sync)
        {
            return _owners.TryGetValue(companionRefKey.Trim(), out owner);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _owners.Clear();
        }
    }
}
