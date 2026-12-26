using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

public readonly record struct DroppedWorldItem(
    uint DropId,
    PlayerId DroppedBy,
    string WorldspaceKey,
    string? InteriorCellKey,
    EngineVector3 Position,
    string FormKey,
    int Quantity,
    double DroppedAtSeconds);

/// <summary>
/// Server-authoritative registry for world item drops.
/// Caps active drops (evicting oldest first) and provides atomic single-winner pickup claims
/// validated against cell match and distance to prevent duplication exploits.
/// </summary>
public sealed class DroppedItemRegistry
{
    public const int DefaultMaxActiveDrops = 512;

    private readonly object _gate = new();
    private readonly Dictionary<uint, DroppedWorldItem> _drops = new();
    private readonly LinkedList<uint> _insertionOrder = new();
    private readonly Dictionary<uint, LinkedListNode<uint>> _orderNodes = new();
    private uint _nextDropId = 1u;

    public DroppedItemRegistry(int maxActiveDrops = DefaultMaxActiveDrops)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxActiveDrops, 0);
        MaxActiveDrops = maxActiveDrops;
    }

    public int MaxActiveDrops { get; }

    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _drops.Count;
            }
        }
    }

    public DroppedWorldItem SpawnDrop(
        PlayerId droppedBy,
        string worldspaceKey,
        string? interiorCellKey,
        EngineVector3 position,
        string formKey,
        int quantity,
        double droppedAtSeconds)
    {
        if (string.IsNullOrWhiteSpace(worldspaceKey))
        {
            throw new ArgumentException("Worldspace key must be non-empty.", nameof(worldspaceKey));
        }

        if (string.IsNullOrWhiteSpace(formKey))
        {
            throw new ArgumentException("Form key must be non-empty.", nameof(formKey));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(quantity, 0);

        var normalizedWorldspace = worldspaceKey.Trim();
        var normalizedInterior = NormalizeInteriorCell(interiorCellKey);
        var normalizedFormKey = formKey.Trim();

        lock (_gate)
        {
            while (_drops.Count >= MaxActiveDrops && _insertionOrder.First is { } oldestNode)
            {
                var oldestId = oldestNode.Value;
                _insertionOrder.RemoveFirst();
                _orderNodes.Remove(oldestId);
                _drops.Remove(oldestId);
            }

            var dropId = _nextDropId++;
            if (_nextDropId == 0u)
            {
                _nextDropId = 1u;
            }

            var item = new DroppedWorldItem(
                dropId,
                droppedBy,
                normalizedWorldspace,
                normalizedInterior,
                position,
                normalizedFormKey,
                quantity,
                droppedAtSeconds);

            _drops[dropId] = item;
            _orderNodes[dropId] = _insertionOrder.AddLast(dropId);
            return item;
        }
    }

    public bool TryClaimPickup(
        uint dropId,
        PlayerId claimer,
        string worldspaceKey,
        string? interiorCellKey,
        EngineVector3 claimerPos,
        float maxPickupDistanceMeters,
        out DroppedWorldItem? claimed)
    {
        claimed = null;
        if (dropId == 0u ||
            !claimer.IsValid ||
            string.IsNullOrWhiteSpace(worldspaceKey) ||
            float.IsNaN(maxPickupDistanceMeters) ||
            float.IsInfinity(maxPickupDistanceMeters) ||
            maxPickupDistanceMeters < 0f)
        {
            return false;
        }

        var normalizedWorldspace = worldspaceKey.Trim();
        var normalizedInterior = NormalizeInteriorCell(interiorCellKey);

        lock (_gate)
        {
            if (!_drops.TryGetValue(dropId, out var drop))
            {
                return false;
            }

            if (!SameCell(drop.WorldspaceKey, drop.InteriorCellKey, normalizedWorldspace, normalizedInterior))
            {
                return false;
            }

            if (drop.Position.DistanceTo(claimerPos) > maxPickupDistanceMeters)
            {
                return false;
            }

            RemoveLocked(dropId);
            claimed = drop;
            return true;
        }
    }

    public IReadOnlyList<DroppedWorldItem> GetDropsInCell(string worldspaceKey, string? interiorCellKey)
    {
        if (string.IsNullOrWhiteSpace(worldspaceKey))
        {
            return Array.Empty<DroppedWorldItem>();
        }

        var normalizedWorldspace = worldspaceKey.Trim();
        var normalizedInterior = NormalizeInteriorCell(interiorCellKey);

        lock (_gate)
        {
            if (_drops.Count == 0)
            {
                return Array.Empty<DroppedWorldItem>();
            }

            var result = new List<DroppedWorldItem>();
            foreach (var drop in _drops.Values)
            {
                if (SameCell(drop.WorldspaceKey, drop.InteriorCellKey, normalizedWorldspace, normalizedInterior))
                {
                    result.Add(drop);
                }
            }

            if (result.Count == 0)
            {
                return Array.Empty<DroppedWorldItem>();
            }

            result.Sort(static (left, right) => left.DropId.CompareTo(right.DropId));
            return result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _drops.Clear();
            _insertionOrder.Clear();
            _orderNodes.Clear();
        }
    }

    private void RemoveLocked(uint dropId)
    {
        _drops.Remove(dropId);
        if (_orderNodes.Remove(dropId, out var node))
        {
            _insertionOrder.Remove(node);
        }
    }

    private static string? NormalizeInteriorCell(string? interiorCellKey) =>
        string.IsNullOrWhiteSpace(interiorCellKey) ? null : interiorCellKey.Trim();

    private static bool SameCell(
        string worldspaceA,
        string? interiorA,
        string worldspaceB,
        string? interiorB) =>
        string.Equals(worldspaceA, worldspaceB, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(interiorA, interiorB, StringComparison.OrdinalIgnoreCase);
}
