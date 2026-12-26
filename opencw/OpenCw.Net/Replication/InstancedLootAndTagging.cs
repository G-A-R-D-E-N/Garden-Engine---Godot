using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

/// <summary>
/// Tracks which players have damaged an NPC so all contributing teammates receive
/// XP and loot eligibility when the NPC dies.
/// </summary>
public sealed class EnemyTaggingTracker
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<PlayerId, TagEntry>> _tagsByNpc =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct TagEntry(float TotalDamage, double LastHitSeconds);

    public void RecordDamageTag(string npcRefKey, PlayerId attacker, float damageAmount, double nowSeconds)
    {
        if (string.IsNullOrWhiteSpace(npcRefKey) ||
            !attacker.IsValid ||
            float.IsNaN(damageAmount) ||
            float.IsInfinity(damageAmount) ||
            damageAmount <= 0f)
        {
            return;
        }

        var normalizedKey = npcRefKey.Trim();
        lock (_gate)
        {
            if (!_tagsByNpc.TryGetValue(normalizedKey, out var perPlayer))
            {
                perPlayer = new Dictionary<PlayerId, TagEntry>();
                _tagsByNpc[normalizedKey] = perPlayer;
            }

            if (perPlayer.TryGetValue(attacker, out var existing))
            {
                perPlayer[attacker] = new TagEntry(existing.TotalDamage + damageAmount, nowSeconds);
            }
            else
            {
                perPlayer[attacker] = new TagEntry(damageAmount, nowSeconds);
            }
        }
    }

    public IReadOnlyList<PlayerId> GetEligiblePlayers(string npcRefKey, float minDamageThreshold = 0.01f)
    {
        if (string.IsNullOrWhiteSpace(npcRefKey))
        {
            return Array.Empty<PlayerId>();
        }

        var threshold = float.IsNaN(minDamageThreshold) || minDamageThreshold < 0f ? 0f : minDamageThreshold;
        var normalizedKey = npcRefKey.Trim();

        lock (_gate)
        {
            if (!_tagsByNpc.TryGetValue(normalizedKey, out var perPlayer) || perPlayer.Count == 0)
            {
                return Array.Empty<PlayerId>();
            }

            return CollectEligibleLocked(perPlayer, threshold);
        }
    }

    public IReadOnlyList<PlayerId> ConsumeTagsOnDeath(string npcRefKey)
    {
        if (string.IsNullOrWhiteSpace(npcRefKey))
        {
            return Array.Empty<PlayerId>();
        }

        var normalizedKey = npcRefKey.Trim();
        lock (_gate)
        {
            if (!_tagsByNpc.Remove(normalizedKey, out var perPlayer) || perPlayer.Count == 0)
            {
                return Array.Empty<PlayerId>();
            }

            return CollectEligibleLocked(perPlayer, 0.01f);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _tagsByNpc.Clear();
        }
    }

    private static IReadOnlyList<PlayerId> CollectEligibleLocked(
        Dictionary<PlayerId, TagEntry> perPlayer,
        float minDamageThreshold)
    {
        var eligible = new List<PlayerId>(perPlayer.Count);
        foreach (var (player, entry) in perPlayer)
        {
            if (entry.TotalDamage >= minDamageThreshold)
            {
                eligible.Add(player);
            }
        }

        if (eligible.Count == 0)
        {
            return Array.Empty<PlayerId>();
        }

        eligible.Sort(static (left, right) => left.Value.CompareTo(right.Value));
        return eligible;
    }
}

/// <summary>
/// Server-authoritative registry for per-player instanced (or shared) container and corpse loot.
/// Each player loots their own independent copy when instanced mode is enabled, and looted flags
/// prevent re-rolling the same container until its cell resets.
/// </summary>
public sealed class InstancedLootRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<LootBucketKey, Dictionary<string, int>> _lootBags = new();
    private readonly HashSet<LootBucketKey> _lootedBuckets = new();
    private readonly Dictionary<string, string> _containerCells = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _cellContainers = new(StringComparer.OrdinalIgnoreCase);

    private readonly record struct LootBucketKey(string ContainerRefKey, PlayerId Player);

    private sealed class LootBucketKeyComparer : IEqualityComparer<LootBucketKey>
    {
        public static readonly LootBucketKeyComparer Instance = new();

        public bool Equals(LootBucketKey x, LootBucketKey y) =>
            x.Player == y.Player &&
            string.Equals(x.ContainerRefKey, y.ContainerRefKey, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(LootBucketKey obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ContainerRefKey), obj.Player);
    }

    public InstancedLootRegistry(bool instancedMode = true)
    {
        InstancedMode = instancedMode;
        _lootBags = new Dictionary<LootBucketKey, Dictionary<string, int>>(LootBucketKeyComparer.Instance);
        _lootedBuckets = new HashSet<LootBucketKey>(LootBucketKeyComparer.Instance);
    }

    public bool InstancedMode { get; set; }

    public void RegisterContainerCell(string containerRefKey, string cellKey)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey) || string.IsNullOrWhiteSpace(cellKey))
        {
            return;
        }

        var normalizedContainer = containerRefKey.Trim();
        var normalizedCell = cellKey.Trim();

        lock (_gate)
        {
            if (_containerCells.TryGetValue(normalizedContainer, out var previousCell) &&
                !string.Equals(previousCell, normalizedCell, StringComparison.OrdinalIgnoreCase) &&
                _cellContainers.TryGetValue(previousCell, out var previousSet))
            {
                previousSet.Remove(normalizedContainer);
                if (previousSet.Count == 0)
                {
                    _cellContainers.Remove(previousCell);
                }
            }

            _containerCells[normalizedContainer] = normalizedCell;
            if (!_cellContainers.TryGetValue(normalizedCell, out var containers))
            {
                containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _cellContainers[normalizedCell] = containers;
            }

            containers.Add(normalizedContainer);
        }
    }

    public void SeedContainerLootForPlayer(
        string containerRefKey,
        PlayerId player,
        IReadOnlyList<(string FormKey, int Quantity)> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (string.IsNullOrWhiteSpace(containerRefKey))
        {
            return;
        }

        var normalizedContainer = containerRefKey.Trim();
        lock (_gate)
        {
            if (InstancedMode && !player.IsValid)
            {
                return;
            }

            var bucket = GetBucketKeyLocked(normalizedContainer, player);
            if (_lootedBuckets.Contains(bucket))
            {
                return;
            }

            var bag = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < items.Count; i++)
            {
                var (formKey, quantity) = items[i];
                if (string.IsNullOrWhiteSpace(formKey) || quantity <= 0)
                {
                    continue;
                }

                var normalizedFormKey = formKey.Trim();
                bag[normalizedFormKey] = bag.TryGetValue(normalizedFormKey, out var existing)
                    ? existing + quantity
                    : quantity;
            }

            _lootBags[bucket] = bag;
        }
    }

    public bool HasLooted(string containerRefKey, PlayerId player)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey))
        {
            return false;
        }

        var normalizedContainer = containerRefKey.Trim();
        lock (_gate)
        {
            if (InstancedMode && !player.IsValid)
            {
                return false;
            }

            var bucket = GetBucketKeyLocked(normalizedContainer, player);
            return _lootedBuckets.Contains(bucket);
        }
    }

    public bool TryTakeInstancedItem(
        string containerRefKey,
        PlayerId player,
        string formKey,
        int quantity,
        out int taken)
    {
        taken = 0;
        if (string.IsNullOrWhiteSpace(containerRefKey) ||
            string.IsNullOrWhiteSpace(formKey) ||
            quantity <= 0)
        {
            return false;
        }

        var normalizedContainer = containerRefKey.Trim();
        var normalizedFormKey = formKey.Trim();

        lock (_gate)
        {
            if (InstancedMode && !player.IsValid)
            {
                return false;
            }

            var bucket = GetBucketKeyLocked(normalizedContainer, player);
            if (!_lootBags.TryGetValue(bucket, out var bag) ||
                !bag.TryGetValue(normalizedFormKey, out var available) ||
                available <= 0)
            {
                return false;
            }

            taken = Math.Min(available, quantity);
            var remaining = available - taken;
            if (remaining <= 0)
            {
                bag.Remove(normalizedFormKey);
            }
            else
            {
                bag[normalizedFormKey] = remaining;
            }

            _lootedBuckets.Add(bucket);
            return true;
        }
    }

    public void ResetCellContainers(string cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey))
        {
            return;
        }

        var normalizedCell = cellKey.Trim();
        lock (_gate)
        {
            if (!_cellContainers.TryGetValue(normalizedCell, out var containers) || containers.Count == 0)
            {
                return;
            }

            var bagsToRemove = new List<LootBucketKey>();
            foreach (var key in _lootBags.Keys)
            {
                if (containers.Contains(key.ContainerRefKey))
                {
                    bagsToRemove.Add(key);
                }
            }

            for (var i = 0; i < bagsToRemove.Count; i++)
            {
                _lootBags.Remove(bagsToRemove[i]);
            }

            var lootedToRemove = new List<LootBucketKey>();
            foreach (var key in _lootedBuckets)
            {
                if (containers.Contains(key.ContainerRefKey))
                {
                    lootedToRemove.Add(key);
                }
            }

            for (var i = 0; i < lootedToRemove.Count; i++)
            {
                _lootedBuckets.Remove(lootedToRemove[i]);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lootBags.Clear();
            _lootedBuckets.Clear();
            _containerCells.Clear();
            _cellContainers.Clear();
        }
    }

    private LootBucketKey GetBucketKeyLocked(string normalizedContainer, PlayerId player) =>
        new(normalizedContainer, InstancedMode ? player : PlayerId.None);
}
