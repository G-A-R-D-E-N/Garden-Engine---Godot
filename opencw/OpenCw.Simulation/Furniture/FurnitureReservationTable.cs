using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Furniture;

public readonly record struct MarkerCandidate(
    string MarkerKey,
    string BaseFormKey,
    int Slot,
    double DistanceSquared,
    IReadOnlyList<string> Keywords,
    IdleMarkerRecordInfo? IdleMarker = null,
    FurnitureRecordInfo? Furniture = null)
{
    public bool IsIdleMarker => IdleMarker is not null;

    public bool IsFurniture => Furniture is not null;
}

public sealed record FurnitureReservation(string MarkerKey, int Slot, string? ActorKey, long ExpiresAtTicks)
{
    public bool IsExpired(long nowTicks) => ExpiresAtTicks > 0 && nowTicks >= ExpiresAtTicks;

    public bool IsFreeFor(string? actorKey, long nowTicks) => ActorKey is null || IsExpired(nowTicks)
        || (actorKey is not null && string.Equals(ActorKey, actorKey, StringComparison.OrdinalIgnoreCase));
}

public sealed class FurnitureReservationTable
{
    private readonly Dictionary<(string Marker, int Slot), FurnitureReservation> _held = new(MarkerSlotComparer.Instance);
    private readonly Dictionary<string, HashSet<(string Marker, int Slot)>> _byActor = new(StringComparer.OrdinalIgnoreCase);

    public static FurnitureReservationTable Shared { get; } = new();

    public int Count => _held.Count;

    public bool Reserve(string markerKey, int slot, string actorKey, long nowTicks = 0, long? expiresAtTicks = null)
    {
        if (!Valid(markerKey, slot, actorKey))
            return false;
        var key = (Norm(markerKey), slot);
        if (_held.TryGetValue(key, out var current) && !current.IsFreeFor(actorKey, nowTicks))
            return false;
        ReleaseActorSlot(key, current);
        var reservation = new FurnitureReservation(key.Item1, slot, actorKey, expiresAtTicks ?? 0);
        return Put(key, reservation, actorKey);
    }

    public bool ReserveIdleMarker(IdleMarkerRecordInfo marker, string refKey, string actorKey, long nowTicks = 0, long? expiresAtTicks = null) =>
        marker is not null && SlotValid(0, marker.SlotCount) && Reserve(refKey, 0, actorKey, nowTicks, expiresAtTicks);

    public bool ReserveFurnitureSlot(FurnitureRecordInfo furniture, string refKey, int slot, string actorKey, long nowTicks = 0, long? expiresAtTicks = null) =>
        furniture is not null && furniture.Markers.Any(marker => marker.Index == slot && marker.Enabled)
        && Reserve(refKey, slot, actorKey, nowTicks, expiresAtTicks);

    private static bool SlotValid(int slot, int count) => slot >= 0 && slot < count;

    public bool IsFree(string markerKey, int slot, string? asker = null, long nowTicks = 0)
    {
        if (string.IsNullOrWhiteSpace(markerKey) || slot < 0)
            return false;
        return !_held.TryGetValue((Norm(markerKey), slot), out var current) || current.IsFreeFor(asker, nowTicks);
    }

    public string? OccupantOf(string markerKey, int slot, long nowTicks = 0)
    {
        if (string.IsNullOrWhiteSpace(markerKey) || slot < 0)
            return null;
        return _held.TryGetValue((Norm(markerKey), slot), out var current) && !current.IsExpired(nowTicks) ? current.ActorKey : null;
    }

    public FurnitureReservation? ReservationOf(string markerKey, int slot, long nowTicks = 0)
    {
        if (string.IsNullOrWhiteSpace(markerKey) || slot < 0)
            return null;
        return _held.TryGetValue((Norm(markerKey), slot), out var current) && !current.IsExpired(nowTicks) ? current : null;
    }

    public bool Release(string markerKey, int slot, string? actorKey = null)
    {
        if (string.IsNullOrWhiteSpace(markerKey) || slot < 0)
            return false;
        var key = (Norm(markerKey), slot);
        if (!_held.TryGetValue(key, out var current))
            return false;
        if (actorKey is not null && !string.Equals(current.ActorKey, actorKey, StringComparison.OrdinalIgnoreCase))
            return false;
        return Remove(key, current);
    }

    public int ReleaseActor(string? actorKey)
    {
        if (string.IsNullOrWhiteSpace(actorKey) || !_byActor.TryGetValue(actorKey, out var keys))
            return 0;
        var pending = keys.ToList();
        var released = 0;
        foreach (var key in pending)
            if (_held.TryGetValue(key, out var current) && Remove(key, current))
                released++;
        return released;
    }

    public int Expire(long nowTicks)
    {
        var expired = _held.Where(pair => pair.Value.IsExpired(nowTicks)).Select(pair => pair.Key).ToList();
        var released = 0;
        foreach (var key in expired)
            if (_held.TryGetValue(key, out var current) && Remove(key, current))
                released++;
        return released;
    }

    public MarkerCandidate? NearestFree(
        IReadOnlyList<MarkerCandidate> candidates,
        string actorKey,
        string? requiredKeyword = null,
        Func<MarkerCandidate, bool>? extraFilter = null,
        long nowTicks = 0)
    {
        if (candidates is null || string.IsNullOrWhiteSpace(actorKey))
            return null;
        MarkerCandidate? best = null;
        foreach (var candidate in candidates)
        {
            if (!Matches(candidate, requiredKeyword, extraFilter))
                continue;
            if (!IsFree(candidate.MarkerKey, candidate.Slot, actorKey, nowTicks))
                continue;
            if (best is null || candidate.DistanceSquared < best.Value.DistanceSquared)
                best = candidate;
        }
        return best;
    }

    public MarkerCandidate? ReserveNearest(
        IReadOnlyList<MarkerCandidate> candidates,
        string actorKey,
        string? requiredKeyword = null,
        Func<MarkerCandidate, bool>? extraFilter = null,
        long nowTicks = 0,
        long? expiresAtTicks = null)
    {
        var best = NearestFree(candidates, actorKey, requiredKeyword, extraFilter, nowTicks);
        if (best is not { } candidate)
            return null;
        return Reserve(candidate.MarkerKey, candidate.Slot, actorKey, nowTicks, expiresAtTicks) ? candidate : null;
    }

    private static bool Matches(MarkerCandidate candidate, string? requiredKeyword, Func<MarkerCandidate, bool>? extraFilter)
    {
        if (requiredKeyword is not null && !candidate.Keywords.Contains(requiredKeyword, StringComparer.OrdinalIgnoreCase))
            return false;
        return extraFilter is null || extraFilter(candidate);
    }

    private bool Put((string Marker, int Slot) key, FurnitureReservation reservation, string actorKey)
    {
        _held[key] = reservation;
        if (!_byActor.TryGetValue(actorKey, out var keys))
            _byActor[actorKey] = keys = new HashSet<(string, int)>(MarkerSlotComparer.Instance);
        keys.Add(key);
        return true;
    }

    private bool Remove((string Marker, int Slot) key, FurnitureReservation current)
    {
        if (!_held.Remove(key))
            return false;
        if (current.ActorKey is { } actor && _byActor.TryGetValue(actor, out var keys))
        {
            keys.Remove(key);
            if (keys.Count == 0)
                _byActor.Remove(actor);
        }
        return true;
    }

    private void ReleaseActorSlot((string Marker, int Slot) key, FurnitureReservation? current)
    {
        if (current is null)
            return;
        Remove(key, current);
    }

    private static bool Valid(string markerKey, int slot, string? actorKey) =>
        !string.IsNullOrWhiteSpace(markerKey) && slot >= 0 && !string.IsNullOrWhiteSpace(actorKey);

    private static string Norm(string markerKey) => markerKey.Trim();

    private sealed class MarkerSlotComparer : IEqualityComparer<(string Marker, int Slot)>
    {
        internal static MarkerSlotComparer Instance { get; } = new();

        public bool Equals((string Marker, int Slot) left, (string Marker, int Slot) right) =>
            left.Slot == right.Slot && string.Equals(left.Marker, right.Marker, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Marker, int Slot) key) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Marker), key.Slot);
    }
}
