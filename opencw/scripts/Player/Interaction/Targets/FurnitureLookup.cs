using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class FurnitureLookup
{
    // Requires: main thread only, and the caller holds no GameLoader.EnvLifetime lock; the cache is dropped when GameLoader starts a new load session.
    private static readonly Dictionary<string, FurnitureInfo?> Cache = new();
    private static int _session = -1;

    public static FurnitureInfo? Of(Node3D reference)
    {
        if (!reference.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            Cache.Clear();
            _session = GameLoader.SessionId;
        }
        var text = reference.GetMeta("fo4_base_form_key").AsString();
        if (Cache.TryGetValue(text, out var cached)) return cached;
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
        return Cache[text] = info;
    }

    // Invariant: the player and the package runner key one furniture reference by the node that carries its form key, so both see the same slots.
    public static ulong OccupancyKey(Node3D reference)
    {
        for (Node? node = reference; node != null; node = node.GetParent())
            if (node.HasMeta(CellTscnWriter.FormKeyMeta)) return node.GetInstanceId();
        return reference.GetInstanceId();
    }

    public static (Vector3 Position, double Yaw, int Slot)? SeatFor(Node3D reference, Vector3 from, Func<int, bool>? free = null)
    {
        if (reference.ProcessMode == Node.ProcessModeEnum.Disabled || Of(reference)?.Slots is not { Count: > 0 } slots) return null;
        var places = new Transform3D[slots.Count];
        var distances = new double[slots.Count];
        for (var i = 0; i < places.Length; i++)
        {
            var pose = FurnitureSlots.Local(slots[i]);
            places[i] = reference.GlobalTransform * new Transform3D(new Basis(Vector3.Up, (float)pose.Yaw), new Vector3((float)pose.X, (float)pose.Y, (float)pose.Z));
            distances[i] = places[i].Origin.DistanceSquaredTo(from);
        }
        var best = FurnitureSlots.Nearest(distances, free);
        return best < 0 ? null : (places[best].Origin, places[best].Basis.Orthonormalized().GetEuler().Y, best);
    }
}
