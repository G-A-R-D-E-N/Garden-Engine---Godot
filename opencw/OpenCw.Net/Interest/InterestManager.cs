using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Interest;

public enum InterestTier : byte
{
    High = 0,
    Medium = 1,
    Low = 2,
}

public sealed record InterestConfig(
    int ExteriorGridRadius = 2,
    double HighTierDistanceMeters = 50.0,
    double MediumTierDistanceMeters = 150.0,
    ulong HighTierIntervalTicks = 1,
    ulong MediumTierIntervalTicks = 2,
    ulong LowTierIntervalTicks = 6,
    int MtuPayloadBudgetBytes = 1200,
    int SnapshotHeaderReserveBytes = 48,
    int MaxTrackedPeers = 128,
    int MaxTrackedEntities = 4096);

public readonly record struct PlayerInterestState(
    PeerId Peer,
    string WorldspaceKey,
    string? InteriorCellKey,
    int ExteriorGridX,
    int ExteriorGridY,
    EngineVector3 Position);

public readonly record struct TrackedNetEntity(
    uint NetEntityId,
    string RefKey,
    string WorldspaceKey,
    string? InteriorCellKey,
    int ExteriorGridX,
    int ExteriorGridY,
    EngineVector3 Position,
    byte Kind,
    float Priority = 1.0f,
    int EstimatedBytes = 48);

public sealed record PeerAoiDiff(
    PeerId Peer,
    IReadOnlyList<uint> EnteredEntityIds,
    IReadOnlyList<uint> ExitedEntityIds);

public sealed record SnapshotBudgetSelection(
    PeerId Peer,
    IReadOnlyList<uint> SelectedEntityIds,
    int EstimatedBytesUsed,
    int DeferredEntityCount);

public sealed class InterestManager
{
    public const int AbsoluteMaxExteriorGridRadius = 8;
    public const int AbsoluteMaxTrackedPeers = 512;
    public const int AbsoluteMaxTrackedEntities = 16384;

    private readonly Dictionary<PeerId, PlayerInterestState> _players = new();
    private readonly Dictionary<uint, TrackedNetEntity> _entities = new();
    private readonly Dictionary<PeerId, HashSet<uint>> _peerAoi = new();
    private readonly Dictionary<PeerId, Dictionary<uint, ulong>> _peerLastSentTick = new();

    public InterestManager(InterestConfig? config = null)
    {
        var raw = config ?? new InterestConfig();
        Config = raw with
        {
            ExteriorGridRadius = Math.Clamp(raw.ExteriorGridRadius, 0, AbsoluteMaxExteriorGridRadius),
            MtuPayloadBudgetBytes = Math.Clamp(raw.MtuPayloadBudgetBytes, 64, 65536),
            SnapshotHeaderReserveBytes = Math.Clamp(raw.SnapshotHeaderReserveBytes, 0, 1024),
            MaxTrackedPeers = Math.Clamp(raw.MaxTrackedPeers, 1, AbsoluteMaxTrackedPeers),
            MaxTrackedEntities = Math.Clamp(raw.MaxTrackedEntities, 1, AbsoluteMaxTrackedEntities),
        };
    }

    public InterestConfig Config { get; }

    public int TrackedPlayerCount => _players.Count;

    public int TrackedEntityCount => _entities.Count;

    public bool TryUpdatePlayer(PlayerInterestState state)
    {
        if (!_players.ContainsKey(state.Peer) && _players.Count >= Config.MaxTrackedPeers)
        {
            return false;
        }
        _players[state.Peer] = state;
        if (!_peerAoi.ContainsKey(state.Peer))
        {
            _peerAoi[state.Peer] = new HashSet<uint>();
        }
        if (!_peerLastSentTick.ContainsKey(state.Peer))
        {
            _peerLastSentTick[state.Peer] = new Dictionary<uint, ulong>();
        }
        return true;
    }

    public void UpdatePlayer(PlayerInterestState state) => TryUpdatePlayer(state);

    public bool RemovePlayer(PeerId peer)
    {
        _peerAoi.Remove(peer);
        _peerLastSentTick.Remove(peer);
        return _players.Remove(peer);
    }

    public bool TryGetPlayer(PeerId peer, out PlayerInterestState state) => _players.TryGetValue(peer, out state);

    public bool TryUpsertEntity(TrackedNetEntity entity)
    {
        if (!_entities.ContainsKey(entity.NetEntityId) && _entities.Count >= Config.MaxTrackedEntities)
        {
            return false;
        }
        _entities[entity.NetEntityId] = entity;
        return true;
    }

    public void UpsertEntity(TrackedNetEntity entity) => TryUpsertEntity(entity);

    public void Clear()
    {
        _players.Clear();
        _entities.Clear();
        _peerAoi.Clear();
        _peerLastSentTick.Clear();
    }

    public bool RemoveEntity(uint netEntityId)
    {
        foreach (var sent in _peerLastSentTick.Values)
        {
            sent.Remove(netEntityId);
        }
        return _entities.Remove(netEntityId);
    }

    public bool TryGetEntity(uint netEntityId, out TrackedNetEntity entity) => _entities.TryGetValue(netEntityId, out entity);

    public IReadOnlyCollection<uint> GetActiveAoi(PeerId peer)
    {
        return _peerAoi.TryGetValue(peer, out var set) ? set : Array.Empty<uint>();
    }

    public InterestTier ComputeTier(double distanceMeters)
    {
        if (distanceMeters <= Config.HighTierDistanceMeters)
        {
            return InterestTier.High;
        }
        if (distanceMeters <= Config.MediumTierDistanceMeters)
        {
            return InterestTier.Medium;
        }
        return InterestTier.Low;
    }

    public ulong IntervalForTier(InterestTier tier) => tier switch
    {
        InterestTier.High => Math.Max(1UL, Config.HighTierIntervalTicks),
        InterestTier.Medium => Math.Max(1UL, Config.MediumTierIntervalTicks),
        _ => Math.Max(1UL, Config.LowTierIntervalTicks),
    };

    public bool IsEntityRelevantToPlayer(in PlayerInterestState player, in TrackedNetEntity entity)
    {
        var playerInInterior = !string.IsNullOrWhiteSpace(player.InteriorCellKey);
        var entityInInterior = !string.IsNullOrWhiteSpace(entity.InteriorCellKey);

        if (playerInInterior || entityInInterior)
        {
            return playerInInterior &&
                   entityInInterior &&
                   string.Equals(player.InteriorCellKey!.Trim(), entity.InteriorCellKey!.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (!string.Equals(player.WorldspaceKey ?? string.Empty, entity.WorldspaceKey ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var dx = Math.Abs((long)entity.ExteriorGridX - player.ExteriorGridX);
        var dy = Math.Abs((long)entity.ExteriorGridY - player.ExteriorGridY);
        return dx <= Config.ExteriorGridRadius && dy <= Config.ExteriorGridRadius;
    }

    public PeerAoiDiff ComputeAoiDiff(PeerId peer)
    {
        if (!_players.TryGetValue(peer, out var player))
        {
            return new PeerAoiDiff(peer, Array.Empty<uint>(), Array.Empty<uint>());
        }

        var currentAoi = _peerAoi[peer];
        var lastSent = _peerLastSentTick[peer];
        var entered = new List<uint>();
        var exited = new List<uint>();

        foreach (var entityId in currentAoi)
        {
            if (!_entities.TryGetValue(entityId, out var entity) || !IsEntityRelevantToPlayer(player, entity))
            {
                exited.Add(entityId);
            }
        }

        for (var i = 0; i < exited.Count; i++)
        {
            currentAoi.Remove(exited[i]);
            lastSent.Remove(exited[i]);
        }

        foreach (var pair in _entities)
        {
            if (currentAoi.Contains(pair.Key))
            {
                continue;
            }
            if (IsEntityRelevantToPlayer(player, pair.Value))
            {
                currentAoi.Add(pair.Key);
                entered.Add(pair.Key);
            }
        }

        entered.Sort();
        exited.Sort();
        return new PeerAoiDiff(peer, entered, exited);
    }

    public SnapshotBudgetSelection SelectEntitiesForSnapshot(PeerId peer, ulong currentTick, int? maxPayloadBytes = null)
    {
        if (!_players.TryGetValue(peer, out var player) || !_peerAoi.TryGetValue(peer, out var aoi) || aoi.Count == 0)
        {
            return new SnapshotBudgetSelection(peer, Array.Empty<uint>(), 0, 0);
        }

        var lastSent = _peerLastSentTick[peer];
        var requestedBytes = maxPayloadBytes ?? Config.MtuPayloadBudgetBytes;
        var cappedPayload = Math.Min(Math.Max(0, requestedBytes), Config.MtuPayloadBudgetBytes);
        var budget = Math.Max(0, cappedPayload - Config.SnapshotHeaderReserveBytes);
        if (budget == 0)
        {
            return new SnapshotBudgetSelection(peer, Array.Empty<uint>(), 0, aoi.Count);
        }
        var candidates = new List<(uint EntityId, double Score, int Bytes)>(aoi.Count);

        foreach (var entityId in aoi)
        {
            if (!_entities.TryGetValue(entityId, out var entity))
            {
                continue;
            }

            var distance = player.Position.DistanceTo(entity.Position);
            var tier = ComputeTier(distance);
            var interval = IntervalForTier(tier);
            var hasSentBefore = lastSent.TryGetValue(entityId, out var previousTick);
            var elapsed = hasSentBefore && currentTick >= previousTick ? currentTick - previousTick : interval;
            if (hasSentBefore && elapsed < interval)
            {
                continue;
            }

            var priority = Math.Max(0.1f, entity.Priority);
            var staleness = hasSentBefore ? (double)elapsed / interval : 100.0;
            var tierBonus = tier switch
            {
                InterestTier.High => 3.0,
                InterestTier.Medium => 1.5,
                _ => 1.0,
            };
            var score = staleness * priority * tierBonus;
            var estimatedBytes = Math.Max(8, entity.EstimatedBytes);
            candidates.Add((entityId, score, estimatedBytes));
        }

        candidates.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.EntityId.CompareTo(b.EntityId);
        });

        var selected = new List<uint>(candidates.Count);
        var bytesUsed = 0;
        var deferred = 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (bytesUsed + candidate.Bytes > budget)
            {
                deferred++;
                continue;
            }
            selected.Add(candidate.EntityId);
            bytesUsed += candidate.Bytes;
            lastSent[candidate.EntityId] = currentTick;
        }

        return new SnapshotBudgetSelection(peer, selected, bytesUsed, deferred);
    }
}
