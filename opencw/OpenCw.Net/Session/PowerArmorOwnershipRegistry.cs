using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public readonly record struct PowerArmorRecallEntry(
    string FrameRefKey,
    PlayerId Owner,
    string OwnerAccountId);

public sealed class PowerArmorOwnershipRegistry
{
    public const double DefaultRecallDelaySeconds = 60.0;

    private sealed class FrameRecord
    {
        public FrameRecord(string frameRefKey, PlayerId owner, string ownerAccountId, double nowSeconds)
        {
            FrameRefKey = frameRefKey;
            Owner = owner;
            OwnerAccountId = ownerAccountId;
            Occupied = true;
            ExitedAtSeconds = null;
            LastUpdatedSeconds = nowSeconds;
        }

        public string FrameRefKey { get; }
        public PlayerId Owner { get; set; }
        public string OwnerAccountId { get; set; }
        public bool Occupied { get; set; }
        public double? ExitedAtSeconds { get; set; }
        public double LastUpdatedSeconds { get; set; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, FrameRecord> _frames = new(StringComparer.OrdinalIgnoreCase);

    public bool BindFrameOwner(string frameRefKey, PlayerId owner, string ownerAccountId, double nowSeconds)
    {
        if (string.IsNullOrWhiteSpace(frameRefKey) || !owner.IsValid)
        {
            return false;
        }

        string key = frameRefKey.Trim();
        string account = ownerAccountId?.Trim() ?? string.Empty;
        lock (_sync)
        {
            if (_frames.TryGetValue(key, out var existing))
            {
                if (existing.Owner != owner)
                {
                    return false;
                }

                existing.OwnerAccountId = account;
                existing.Occupied = true;
                existing.ExitedAtSeconds = null;
                existing.LastUpdatedSeconds = nowSeconds;
                return true;
            }

            _frames[key] = new FrameRecord(key, owner, account, nowSeconds);
            return true;
        }
    }

    public bool CanEnterFrame(string frameRefKey, PlayerId actor, out PlayerId owner)
    {
        owner = PlayerId.None;
        if (string.IsNullOrWhiteSpace(frameRefKey) || !actor.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_frames.TryGetValue(frameRefKey.Trim(), out var record))
            {
                return true;
            }

            owner = record.Owner;
            return record.Owner == actor;
        }
    }

    public bool CanRemoveFusionCore(string frameRefKey, PlayerId actor)
    {
        if (string.IsNullOrWhiteSpace(frameRefKey) || !actor.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_frames.TryGetValue(frameRefKey.Trim(), out var record))
            {
                return true;
            }

            return record.Owner == actor;
        }
    }

    public bool MarkExited(string frameRefKey, PlayerId owner, double nowSeconds)
    {
        if (string.IsNullOrWhiteSpace(frameRefKey) || !owner.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_frames.TryGetValue(frameRefKey.Trim(), out var record) || record.Owner != owner)
            {
                return false;
            }

            record.Occupied = false;
            record.ExitedAtSeconds = nowSeconds;
            record.LastUpdatedSeconds = nowSeconds;
            return true;
        }
    }

    public bool MarkEntered(string frameRefKey, PlayerId owner)
    {
        if (string.IsNullOrWhiteSpace(frameRefKey) || !owner.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_frames.TryGetValue(frameRefKey.Trim(), out var record) || record.Owner != owner)
            {
                return false;
            }

            record.Occupied = true;
            record.ExitedAtSeconds = null;
            return true;
        }
    }

    public List<(string FrameRefKey, PlayerId Owner, string OwnerAccountId)> TickAutoRecall(
        double nowSeconds,
        double recallDelaySeconds = DefaultRecallDelaySeconds)
    {
        double delay = recallDelaySeconds >= 0.0 ? recallDelaySeconds : DefaultRecallDelaySeconds;
        var recalled = new List<(string FrameRefKey, PlayerId Owner, string OwnerAccountId)>();

        lock (_sync)
        {
            if (_frames.Count == 0)
            {
                return recalled;
            }

            List<string>? toRemove = null;
            foreach (var pair in _frames)
            {
                var record = pair.Value;
                if (!record.Occupied &&
                    record.ExitedAtSeconds is double exitedAt &&
                    nowSeconds - exitedAt >= delay)
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(pair.Key);
                    recalled.Add((record.FrameRefKey, record.Owner, record.OwnerAccountId));
                }
            }

            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _frames.Remove(toRemove[i]);
                }
            }
        }

        return recalled;
    }

    public List<(string FrameRefKey, PlayerId Owner, string OwnerAccountId)> RecallAllForPlayer(PlayerId owner)
    {
        var recalled = new List<(string FrameRefKey, PlayerId Owner, string OwnerAccountId)>();
        if (!owner.IsValid)
        {
            return recalled;
        }

        lock (_sync)
        {
            if (_frames.Count == 0)
            {
                return recalled;
            }

            List<string>? toRemove = null;
            foreach (var pair in _frames)
            {
                var record = pair.Value;
                if (record.Owner == owner)
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(pair.Key);
                    recalled.Add((record.FrameRefKey, record.Owner, record.OwnerAccountId));
                }
            }

            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _frames.Remove(toRemove[i]);
                }
            }
        }

        return recalled;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _frames.Clear();
        }
    }
}
