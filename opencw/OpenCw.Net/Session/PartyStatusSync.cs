using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Session;

public sealed record PartyMemberStatus(
    PlayerId PlayerId,
    string DisplayName,
    AccountPlatform Platform,
    float HealthFraction,
    bool IsDowned,
    string WorldspaceKey,
    string CellDisplayName,
    EngineVector3 Position,
    double DistanceFromHostMeters);

public sealed class PartyStatusTracker
{
    public const int MaxTrackedMembers = 64;

    private readonly object _gate = new();
    private readonly Dictionary<uint, PartyMemberStatus> _members = new();

    public int MemberCount
    {
        get
        {
            lock (_gate)
            {
                return _members.Count;
            }
        }
    }

    public event Action? StatusChanged;

    public bool UpdateMember(PartyMemberStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.PlayerId.IsValid)
        {
            return false;
        }

        var clampedHealth = float.IsFinite(status.HealthFraction)
            ? Math.Clamp(status.HealthFraction, 0.0f, 1.0f)
            : 0.0f;
        var clampedDistance = double.IsFinite(status.DistanceFromHostMeters) && status.DistanceFromHostMeters >= 0.0
            ? status.DistanceFromHostMeters
            : 0.0;
        var sanitized = status with
        {
            DisplayName = string.IsNullOrWhiteSpace(status.DisplayName) ? $"Player {status.PlayerId.Value}" : status.DisplayName.Trim(),
            HealthFraction = clampedHealth,
            WorldspaceKey = string.IsNullOrWhiteSpace(status.WorldspaceKey) ? "Commonwealth" : status.WorldspaceKey.Trim(),
            CellDisplayName = (status.CellDisplayName ?? string.Empty).Trim(),
            DistanceFromHostMeters = clampedDistance,
        };

        lock (_gate)
        {
            if (!_members.ContainsKey(sanitized.PlayerId.Value) && _members.Count >= MaxTrackedMembers)
            {
                return false;
            }

            _members[sanitized.PlayerId.Value] = sanitized;
        }

        StatusChanged?.Invoke();
        return true;
    }

    public bool ApplyBatch(IReadOnlyList<PartyMemberStatus> statuses, bool replaceExisting = true)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        lock (_gate)
        {
            if (replaceExisting)
            {
                _members.Clear();
            }

            var limit = Math.Min(statuses.Count, MaxTrackedMembers);
            for (var i = 0; i < limit; i++)
            {
                var status = statuses[i];
                if (status is null || !status.PlayerId.IsValid)
                {
                    continue;
                }

                var clampedHealth = float.IsFinite(status.HealthFraction)
                    ? Math.Clamp(status.HealthFraction, 0.0f, 1.0f)
                    : 0.0f;
                var clampedDistance = double.IsFinite(status.DistanceFromHostMeters) && status.DistanceFromHostMeters >= 0.0
                    ? status.DistanceFromHostMeters
                    : 0.0;
                _members[status.PlayerId.Value] = status with
                {
                    DisplayName = string.IsNullOrWhiteSpace(status.DisplayName) ? $"Player {status.PlayerId.Value}" : status.DisplayName.Trim(),
                    HealthFraction = clampedHealth,
                    WorldspaceKey = string.IsNullOrWhiteSpace(status.WorldspaceKey) ? "Commonwealth" : status.WorldspaceKey.Trim(),
                    CellDisplayName = (status.CellDisplayName ?? string.Empty).Trim(),
                    DistanceFromHostMeters = clampedDistance,
                };
            }
        }

        StatusChanged?.Invoke();
        return true;
    }

    public bool RemoveMember(PlayerId playerId)
    {
        if (!playerId.IsValid)
        {
            return false;
        }

        bool removed;
        lock (_gate)
        {
            removed = _members.Remove(playerId.Value);
        }

        if (removed)
        {
            StatusChanged?.Invoke();
        }

        return removed;
    }

    public bool TryGetMember(PlayerId playerId, out PartyMemberStatus? status)
    {
        status = null;
        if (!playerId.IsValid)
        {
            return false;
        }

        lock (_gate)
        {
            return _members.TryGetValue(playerId.Value, out status);
        }
    }

    public IReadOnlyList<PartyMemberStatus> GetAllMembers()
    {
        lock (_gate)
        {
            if (_members.Count == 0)
            {
                return Array.Empty<PartyMemberStatus>();
            }

            var list = new List<PartyMemberStatus>(_members.Count);
            foreach (var entry in _members.Values)
            {
                list.Add(entry);
            }

            list.Sort((a, b) => a.PlayerId.Value.CompareTo(b.PlayerId.Value));
            return list;
        }
    }

    public void Clear()
    {
        bool hadItems;
        lock (_gate)
        {
            hadItems = _members.Count > 0;
            _members.Clear();
        }

        if (hadItems)
        {
            StatusChanged?.Invoke();
        }
    }
}

public static class PartyStatusCodec
{
    public const byte CodecVersion = 1;
    public const int MaxMembersPerPayload = 64;

    public static byte[] Encode(IReadOnlyList<PartyMemberStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        var count = Math.Min(statuses.Count, MaxMembersPerPayload);
        var writer = new PacketWriter(64 + (count * 64));
        writer.WriteByte(CodecVersion);
        writer.WriteVarUInt32((uint)count);

        for (var i = 0; i < count; i++)
        {
            var status = statuses[i];
            writer.WriteVarUInt32(status.PlayerId.Value);
            writer.WriteString(status.DisplayName ?? string.Empty);
            writer.WriteByte((byte)status.Platform);
            writer.WriteQuantizedUnitFloat(float.IsFinite(status.HealthFraction) ? Math.Clamp(status.HealthFraction, 0.0f, 1.0f) : 0.0f);
            writer.WriteBool(status.IsDowned);
            writer.WriteString(status.WorldspaceKey ?? "Commonwealth");
            writer.WriteString(status.CellDisplayName ?? string.Empty);
            writer.WriteVector3(status.Position);
            writer.WriteDouble(double.IsFinite(status.DistanceFromHostMeters) && status.DistanceFromHostMeters >= 0.0
                ? status.DistanceFromHostMeters
                : 0.0);
        }

        return writer.ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out IReadOnlyList<PartyMemberStatus> statuses)
    {
        statuses = Array.Empty<PartyMemberStatus>();
        if (data.IsEmpty)
        {
            return false;
        }

        var reader = new PacketReader(data);
        if (!reader.TryReadByte(out var version) || version != CodecVersion)
        {
            return false;
        }

        if (!reader.TryReadVarUInt32(out var rawCount) || rawCount > MaxMembersPerPayload)
        {
            return false;
        }

        var count = (int)rawCount;
        var list = new List<PartyMemberStatus>(count);
        for (var i = 0; i < count; i++)
        {
            if (!reader.TryReadVarUInt32(out var rawPlayerId) ||
                !reader.TryReadString(out var displayName) ||
                !reader.TryReadByte(out var rawPlatform) ||
                !reader.TryReadQuantizedUnitFloat(out var healthFraction) ||
                !reader.TryReadBool(out var isDowned) ||
                !reader.TryReadString(out var worldspaceKey) ||
                !reader.TryReadString(out var cellDisplayName) ||
                !reader.TryReadVector3(out var position) ||
                !reader.TryReadDouble(out var distanceFromHost))
            {
                return false;
            }

            if (rawPlatform > (byte)AccountPlatform.Gog)
            {
                return false;
            }

            if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            {
                return false;
            }

            var safeDistance = double.IsFinite(distanceFromHost) && distanceFromHost >= 0.0 ? distanceFromHost : 0.0;
            list.Add(new PartyMemberStatus(
                new PlayerId(rawPlayerId),
                displayName,
                (AccountPlatform)rawPlatform,
                Math.Clamp(healthFraction, 0.0f, 1.0f),
                isDowned,
                worldspaceKey,
                cellDisplayName,
                position,
                safeDistance));
        }

        statuses = list;
        return true;
    }
}
