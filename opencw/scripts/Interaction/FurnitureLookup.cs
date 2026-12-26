using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class FurnitureLookup
{
    // Requires: main thread only, and the caller holds no GameLoader.EnvLifetime lock; the cache is dropped when GameLoader starts a new load session.
    private static readonly Dictionary<string, FurnitureInfo?> FurnitureInfoCache = new();
    private static Radicle.Interop.FormKey? _playerKeyword;
    private static int _session = -1;

    public static FurnitureInfo? Of(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || !reference.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            FurnitureInfoCache.Clear();
            _playerKeyword = null;
            _session = GameLoader.SessionId;
        }
        using var keyMeta = reference.GetMeta("fo4_base_form_key");
        var text = keyMeta.AsString();
        if (FurnitureInfoCache.TryGetValue(text, out var cached)) return cached;
        FurnitureInfo? info = null;
        using (LoadSession.Hold())
        {
            try
            {
                if (!GameLoader.HasLoadOrder) return null;
                if (GameLoader.TryParseKey(text, out var key)) info = FurnitureInfo.Of(LoadSession.Records, key);
            }
            catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
            {
            }
        }
        return FurnitureInfoCache[text] = info;
    }

    // Invariant: the player and the package runner key one furniture reference by the node that carries its form key, so both see the same slots.
    public static ulong OccupancyKey(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference)) return 0;
        for (Node? node = reference; node != null && GodotObject.IsInstanceValid(node); node = node.GetParent())
            if (node.HasMeta(CellTscnWriter.FormKeyMeta)) return node.GetInstanceId();
        return reference.GetInstanceId();
    }

    public static (Vector3 Position, double Yaw, int Slot)? SeatFor(Node3D reference, Vector3 from, Func<int, bool>? free = null, bool isPlayer = false,
        IReadOnlyCollection<Radicle.Interop.FormKey>? actorKeywords = null)
    {
        if (!GodotObject.IsInstanceValid(reference) || !reference.IsInsideTree() || reference.ProcessMode == Node.ProcessModeEnum.Disabled || Of(reference)?.Slots is not { Count: > 0 } slots) return null;
        var places = new Transform3D[slots.Count];
        var distances = new double[slots.Count];
        for (var i = 0; i < places.Length; i++)
        {
            var pose = FurnitureSlots.Local(slots[i]);
            places[i] = reference.GlobalTransform * new Transform3D(new Basis(Vector3.Up, (float)pose.Yaw), new Vector3((float)pose.X, (float)pose.Y, (float)pose.Z));
            distances[i] = places[i].Origin.DistanceSquaredTo(from);
        }
        var playerKeyword = ResolvePlayerKeyword();
        // Consistent raw FO4 marker index (slots[i].Index) across occupancy, reservation, and clip lookup.
        bool Allowed(int i) => free == null || free(slots[i].Index);
        bool Carries(Radicle.Interop.FormKey keyword) =>
            (isPlayer && playerKeyword is { } pk && keyword == pk) || actorKeywords?.Contains(keyword) == true;
        var best = FurnitureSlots.Pick(slots, distances, Allowed, Carries, isPlayer ? double.PositiveInfinity : FurnitureSlots.MaxSeatDistance);
        if (best < 0) return null;
        var basis = places[best].Basis.Orthonormalized();
        var forward = -basis.Z;
        forward.Y = 0f;
        double yaw = forward.LengthSquared() > 1e-6f ? Math.Atan2(-forward.X, -forward.Z) : basis.GetEuler().Y;
        return (places[best].Origin, yaw, slots[best].Index);
    }

    private static Radicle.Interop.FormKey? ResolvePlayerKeyword()
    {
        if (!GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            FurnitureInfoCache.Clear();
            _playerKeyword = null;
            _session = GameLoader.SessionId;
        }
        if (_playerKeyword is { } cached) return cached;
        using (LoadSession.Hold())
        {
            if (!GameLoader.HasLoadOrder) return null;
            var records = LoadSession.Records;
            _playerKeyword = records?.FindEditorId(FurnitureSlots.PlayerKeywordEditorId, "KYWD") is { } record ? records.Info(record).FormKey : null;
        }
        return _playerKeyword;
    }
}
