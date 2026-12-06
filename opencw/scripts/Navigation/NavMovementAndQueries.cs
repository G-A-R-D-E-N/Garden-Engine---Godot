using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

public static class NavSteering
{
    public const float Lookahead = 2f;
    public const float HeadOnDot = 0.3f;
    public const float MaxPush = 2f;

    public static Vector3 Right(Vector3 heading) => heading.Cross(Vector3.Up);

    public static Vector3 Push(Vector3 me, Vector3 heading, float radius, Vector3 other, float otherRadius)
    {
        var away = new Vector3(me.X - other.X, 0f, me.Z - other.Z);
        var touch = radius + otherRadius;
        var distance = (float)away.Length();
        if (distance >= touch + Lookahead) return Vector3.Zero;
        var direction = distance < 1e-4f ? Right(heading) : away / distance;
        if (distance < touch) return direction * (1f + (touch - distance) / touch);
        var along = (float)heading.Dot(direction);
        if (along >= 0f) return Vector3.Zero;
        var lateral = direction - heading * along;
        return lateral.Length() < HeadOnDot ? Right(heading) : lateral.Normalized();
    }
}

internal static class NavMapState
{
    internal const float ReachTolerance = 0.5f;
    private const int MaxDirtyHistory = 32;

    private static readonly Dictionary<Rid, int> DoorRevisions = [];
    private static readonly Dictionary<Rid, int> TopologyRevisions = [];
    private static readonly Dictionary<Rid, List<(int Revision, NavAabb Bounds)>> DirtyHistory = [];
    private static readonly DoorMapPublicationTracker<Rid> PendingDoorMaps = new();

    internal static int DoorRevision(Rid map) => DoorRevisions.GetValueOrDefault(map);

    internal static int TopologyRevision(Rid map) => TopologyRevisions.GetValueOrDefault(map);

    internal static void MarkTopologyChanged(Rid map, NavAabb bounds)
    {
        int rev = TopologyRevision(map) + 1;
        TopologyRevisions[map] = rev;
        if (!DirtyHistory.TryGetValue(map, out var history))
            DirtyHistory[map] = history = [];
        history.Add((rev, bounds));
        if (history.Count > MaxDirtyHistory)
            history.RemoveRange(0, history.Count - MaxDirtyHistory);
    }

    internal static bool IntersectsDirtyTopology(Rid map, int sinceRevision, Vector3[] path, int fromIndex)
    {
        int current = TopologyRevision(map);
        if (current <= sinceRevision || path.Length == 0 || fromIndex >= path.Length) return false;
        if (!DirtyHistory.TryGetValue(map, out var history) || history.Count == 0) return true;
        if (current - sinceRevision > history.Count) return true;

        for (int h = history.Count - 1; h >= 0; h--)
        {
            var (rev, bounds) = history[h];
            if (rev <= sinceRevision) break;
            for (int i = Math.Max(0, fromIndex); i < path.Length; i++)
            {
                var p = path[i];
                if (bounds.ContainsXz((float)p.X, (float)p.Z)) return true;
                if (i + 1 < path.Length)
                {
                    var q = path[i + 1];
                    if (bounds.IntersectsSegment(
                        new NavPoint3((float)p.X, (float)p.Y, (float)p.Z),
                        new NavPoint3((float)q.X, (float)q.Y, (float)q.Z)))
                        return true;
                }
            }
        }
        return false;
    }

    internal static bool DoorUpdatePending(Rid map) => PendingDoorMaps.IsPending(map);

    internal static void MarkDoorChanged(Rid map) => PendingDoorMaps.Change(map);

    internal static void PublishDoorMap(Rid map)
    {
        var publication = PendingDoorMaps.Publish(map);
        if (publication == DoorMapPublication.BarrierRequired)
        {
            var margin = NavigationServer3D.MapGetEdgeConnectionMargin(map);
            NavigationServer3D.MapSetEdgeConnectionMargin(map, margin + 1f);
            NavigationServer3D.MapSetEdgeConnectionMargin(map, margin);
        }
        else if (publication == DoorMapPublication.Completed)
        {
            DoorRevisions[map] = DoorRevision(map) + 1;
        }
    }

    internal static Vector3[] FindPath(World3D world, Vector3 from, Vector3 to, NavProfile? profile = null) =>
        NavigationServer3D.MapGetPath(world.NavigationMap, from, to, true, (profile ?? NavProfile.Biped).Layers);

    internal static bool TryFindPath(World3D world, Vector3 from, Vector3 to, out Vector3[] path, float tolerance = ReachTolerance, NavProfile? profile = null)
    {
        path = FindPath(world, from, to, profile);
        return path.Length > 0 && path[^1].DistanceTo(to) <= tolerance;
    }
}

internal static class NavWalkerMotion
{
    internal static Func<Node?, int> TickDivisor = static _ => 1;
    internal static Func<Node3D, bool> Hidden = static _ => false;
    internal static Func<Node3D, float, float> BeginTurn = static (_, _) => 0f;

    internal static void AdvanceAlongPath(Node3D puppet, Vector3[] path, ref int next, float step)
    {
        var remaining = step;
        while (remaining > 0f && next < path.Length)
        {
            var offset = path[next] - puppet.GlobalPosition;
            var distance = offset.Length();
            if (distance <= remaining)
            {
                puppet.GlobalPosition = path[next++];
                remaining -= (float)distance;
            }
            else
            {
                puppet.GlobalPosition += offset / distance * remaining;
                remaining = 0f;
            }
            Face(puppet, offset);
        }
    }

    internal static bool TryBeginTurn(Node3D puppet, Vector3[] path, out float turnLeft, out float turnRate)
    {
        turnLeft = 0f;
        turnRate = 0f;
        foreach (var point in path)
        {
            var leg = point - puppet.GlobalPosition;
            leg.Y = 0f;
            if (leg.LengthSquared() < 1e-4f) continue;
            var heading = -puppet.GlobalBasis.Z with { Y = 0f };
            if (heading.LengthSquared() < 1e-6f) return false;
            float yaw = (float)heading.SignedAngleTo(leg, Vector3.Up);
            float seconds = BeginTurn(puppet, yaw);
            if (seconds <= 0f) return false;
            turnLeft = seconds;
            turnRate = yaw / seconds;
            return true;
        }
        return false;
    }

    internal static void ApplyTurn(Node3D puppet, float delta, ref float turnLeft, float turnRate)
    {
        float step = Math.Min(delta, turnLeft);
        turnLeft -= step;
        puppet.GlobalBasis = new Basis(Vector3.Up, turnRate * step) * puppet.GlobalBasis;
    }

    internal static void Face(Node3D puppet, Vector3 direction)
    {
        direction.Y = 0f;
        if (direction.LengthSquared() < 1e-6f) return;
        puppet.GlobalBasis = Basis.LookingAt(direction.Normalized(), Vector3.Up).Scaled(puppet.GlobalBasis.Scale);
    }
}

internal enum DoorMapPublication { None, BarrierRequired, Completed }

internal sealed class DoorMapPublicationTracker<T> where T : notnull
{
    private readonly Dictionary<T, bool> _pending = [];

    internal bool IsPending(T map) => _pending.ContainsKey(map);

    internal void Change(T map) => _pending[map] = false;

    internal DoorMapPublication Publish(T map)
    {
        if (!_pending.TryGetValue(map, out var barrierStarted)) return DoorMapPublication.None;
        if (!barrierStarted)
        {
            _pending[map] = true;
            return DoorMapPublication.BarrierRequired;
        }
        _pending.Remove(map);
        return DoorMapPublication.Completed;
    }
}
