using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Replication;

public enum ReplicationDeltaKind : byte
{
    WorldEnabled = 1,
    WorldTransform = 2,
    WorldPlaced = 3,
    WorldDeleted = 4,
    DoorLock = 5,
    DoorLockLevel = 6,
    DoorOpenState = 7,
    WorldGlobal = 8,
    WorldActivate = 9,
    ActorValue = 10,
    ActorKilled = 11,
    ActorResurrected = 12,
    ActorStateFlag = 13,
    ActorPerk = 14,
    ActorPresentation = 15,
    FactionMembership = 16,
    FactionRelation = 17,
    CrimeGold = 18,
    InventoryAdd = 19,
    InventoryRemove = 20,
    InventoryEquip = 21,
    QuestStage = 22,
    QuestState = 23,
    QuestObjective = 24,
    QuestAlias = 25,
    SceneState = 26,
    AudioPlay = 27,
    AudioStop = 28,
    AudioEnvironment = 29,
    UiNotification = 30,
}

public sealed record ReplicationDeltaEntry(
    ulong Sequence,
    ulong Tick,
    ReplicationDeltaKind Kind,
    string TargetKey,
    string SecondaryKey,
    double NumericValue,
    bool BoolValue,
    string? StringValue,
    EngineTransform? TransformValue);

public sealed record ReplicationBatch(
    ulong Tick,
    IReadOnlyList<ReplicationDeltaEntry> Entries);

public sealed class ReplicationJournal
{
    private readonly object _gate = new();
    private readonly List<ReplicationDeltaEntry> _pending = new();
    private ulong _nextSequence = 1UL;
    private ulong _currentTick;

    public ulong CurrentTick
    {
        get
        {
            lock (_gate)
            {
                return _currentTick;
            }
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    public void AdvanceTick(ulong tick)
    {
        lock (_gate)
        {
            _currentTick = tick;
        }
    }

    public ReplicationDeltaEntry Record(
        ReplicationDeltaKind kind,
        string targetKey,
        string secondaryKey = "",
        double numericValue = 0.0,
        bool boolValue = false,
        string? stringValue = null,
        EngineTransform? transformValue = null)
    {
        lock (_gate)
        {
            var entry = new ReplicationDeltaEntry(
                _nextSequence++,
                _currentTick,
                kind,
                targetKey ?? string.Empty,
                secondaryKey ?? string.Empty,
                numericValue,
                boolValue,
                stringValue,
                transformValue);
            _pending.Add(entry);
            return entry;
        }
    }

    public IReadOnlyList<ReplicationDeltaEntry> PeekPending()
    {
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return Array.Empty<ReplicationDeltaEntry>();
            }
            return _pending.ToArray();
        }
    }

    public ReplicationBatch FlushBatch()
    {
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return new ReplicationBatch(_currentTick, Array.Empty<ReplicationDeltaEntry>());
            }
            var snapshot = _pending.ToArray();
            _pending.Clear();
            return new ReplicationBatch(_currentTick, snapshot);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _pending.Clear();
        }
    }
}
