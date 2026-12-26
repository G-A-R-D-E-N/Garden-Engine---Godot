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
        if (distance < touch) return touch > 1e-4f ? direction * (1f + (touch - distance) / touch) : direction;
        var along = (float)heading.Dot(direction);
        if (along >= 0f) return Vector3.Zero;
        var lateral = direction - heading * along;
        return lateral.Length() < HeadOnDot ? Right(heading) : lateral.Normalized();
    }
}

public static class NavMapState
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
        if (!map.IsValid) return;
        int rev = TopologyRevision(map) + 1;
        TopologyRevisions[map] = rev;
        if (!DirtyHistory.TryGetValue(map, out var history))
            DirtyHistory[map] = history = [];
        history.Add((rev, bounds));
        if (history.Count > MaxDirtyHistory)
            history.RemoveRange(0, history.Count - MaxDirtyHistory);
        PruneInactiveMapsIfNeeded(map);
    }

    internal static void ForgetMap(Rid map)
    {
        DoorRevisions.Remove(map);
        TopologyRevisions.Remove(map);
        DirtyHistory.Remove(map);
        PendingDoorMaps.Remove(map);
    }

    private static void PruneInactiveMapsIfNeeded(Rid keepMap)
    {
        if (DoorRevisions.Count <= 16 && TopologyRevisions.Count <= 16 && DirtyHistory.Count <= 16)
            return;
        List<Rid>? stale = null;
        foreach (var map in TopologyRevisions.Keys)
            if (map != keepMap && (!map.IsValid || !NavigationServer3D.MapIsActive(map))) (stale ??= []).Add(map);
        foreach (var map in DoorRevisions.Keys)
            if (map != keepMap && (!map.IsValid || !NavigationServer3D.MapIsActive(map))) (stale ??= []).Add(map);
        foreach (var map in DirtyHistory.Keys)
            if (map != keepMap && (!map.IsValid || !NavigationServer3D.MapIsActive(map))) (stale ??= []).Add(map);
        if (stale is null) return;
        for (int i = 0; i < stale.Count; i++)
            ForgetMap(stale[i]);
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
            if (PathIntersectsBounds(path, fromIndex, bounds)) return true;
        }
        return false;
    }

    public static bool PathIntersectsBounds(Vector3[] path, int fromIndex, NavAabb bounds)
    {
        if (path.Length == 0 || fromIndex >= path.Length) return false;
        int firstVertex = Math.Max(0, fromIndex);
        int firstSegment = Math.Max(0, firstVertex - 1);
        for (int i = firstSegment; i < path.Length; i++)
        {
            var p = path[i];
            if (i >= firstVertex && bounds.Contains((float)p.X, (float)p.Y, (float)p.Z)) return true;
            if (i + 1 < path.Length)
            {
                var q = path[i + 1];
                if (bounds.IntersectsSegment(
                    new NavPoint3((float)p.X, (float)p.Y, (float)p.Z),
                    new NavPoint3((float)q.X, (float)q.Y, (float)q.Z)))
                    return true;
            }
        }
        return false;
    }

    internal static bool DoorUpdatePending(Rid map) => PendingDoorMaps.IsPending(map);

    internal static void MarkDoorChanged(Rid map)
    {
        if (!map.IsValid) return;
        PendingDoorMaps.Change(map);
        PruneInactiveMapsIfNeeded(map);
    }

    internal static void PublishDoorMap(Rid map)
    {
        if (!map.IsValid)
        {
            ForgetMap(map);
            return;
        }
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

    internal static bool IsMapReady(Rid map) =>
        map.IsValid && NavigationServer3D.MapGetIterationId(map) > 0;

    internal static bool TryGetClosestPoint(Rid map, Vector3 point, out Vector3 closest)
    {
        if (!IsMapReady(map))
        {
            closest = point;
            return false;
        }
        closest = NavigationServer3D.MapGetClosestPoint(map, point);
        return true;
    }

    internal static Vector3[] FindPath(World3D world, Vector3 from, Vector3 to, NavProfile? profile = null)
    {
        if (world is null || !IsMapReady(world.NavigationMap)) return [];
        var resolved = profile ?? NavProfile.Biped;
        var path = NavigationServer3D.MapGetPath(world.NavigationMap, from, to, true, resolved.Layers);
        if (path.Length > 1 && resolved.Capabilities is { } caps)
        {
            for (int i = 0; i < path.Length - 1; i++)
            {
                if (!NavLinkRules.CanTraverseLink((float)path[i].Y, (float)path[i + 1].Y, caps))
                    return [];
            }
        }
        return path;
    }

    internal static bool TryFindPath(World3D world, Vector3 from, Vector3 to, out Vector3[] path, float tolerance = ReachTolerance, NavProfile? profile = null)
    {
        path = FindPath(world, from, to, profile);
        return path.Length > 0 && path[^1].DistanceTo(to) <= tolerance;
    }
}

internal struct NavTraversalState
{
    public bool Active;
    public int WaypointIndex;
    public Vector3 Origin;
    public Vector3 Target;
    public NavTraversalMode Mode;
    public float Progress;
}

internal static class NavWalkerMotion
{
    internal static Func<Node?, int> TickDivisor = static _ => 1;
    internal static Func<Node3D, bool> Hidden = static _ => false;
    internal static Func<Node3D, float, float> BeginTurn = static (_, _) => 0f;
    internal static Func<Node3D, float> RootMotionStep = static _ => 0f;

    internal static MovingPlatformRegistry Platforms { get; } = new();

    internal static void AdvanceAlongPath(Node3D puppet, Vector3[] path, ref int next, float step)
    {
        NavTraversalState traversal = default;
        AdvanceAlongPath(puppet, path, ref next, step, ref traversal);
    }

    internal static void AdvanceAlongPath(Node3D puppet, Vector3[] path, ref int next, float step, ref NavTraversalState traversal)
    {
        if (GodotObject.IsInstanceValid(puppet))
        {
            var p = puppet.GlobalPosition;
            float px = (float)p.X, py = (float)p.Y, pz = (float)p.Z;
            if (Platforms.TryApplyRideDelta(ref px, ref py, ref pz, out _))
            {
                var rideDelta = new Vector3(px - (float)p.X, py - (float)p.Y, pz - (float)p.Z);
                puppet.GlobalPosition = new Vector3(px, py, pz);
                if (traversal.Active)
                    traversal.Origin += rideDelta;
            }
        }
        var remaining = step;
        while (remaining > 0f && next < path.Length)
        {
            var from = puppet.GlobalPosition;
            var to = path[next];
            var offset = to - from;
            if (!traversal.Active || traversal.WaypointIndex != next || traversal.Target.DistanceSquaredTo(to) > 1e-6f)
            {
                float? waterY = GameWater.HeightAt((float)from.X, (float)from.Z) is var h && float.IsFinite(h) ? h : null;
                var mode = NavTraversal.ClassifySegment((float)from.Y, (float)to.Y, waterY);
                traversal = new NavTraversalState
                {
                    Active = true,
                    WaypointIndex = next,
                    Origin = from,
                    Target = to,
                    Mode = mode,
                    Progress = 0f,
                };
            }
            if (traversal.Mode is NavTraversalMode.JumpArc or NavTraversalMode.FallDrop)
            {
                var distToEnd = from.DistanceTo(to);
                if (distToEnd <= remaining)
                {
                    puppet.GlobalPosition = to;
                    next++;
                    traversal.Active = false;
                    remaining -= (float)distToEnd;
                }
                else
                {
                    float lo = traversal.Progress;
                    float hi = 1f;
                    for (int iter = 0; iter < 10; iter++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        if (from.DistanceTo(SampleArcPoint(in traversal, mid)) <= remaining) lo = mid;
                        else hi = mid;
                    }
                    if (lo >= 1f - 1e-5f)
                    {
                        puppet.GlobalPosition = to;
                        next++;
                        traversal.Active = false;
                        remaining -= (float)distToEnd;
                    }
                    else
                    {
                        puppet.GlobalPosition = SampleArcPoint(in traversal, lo);
                        traversal.Progress = lo;
                        remaining = 0f;
                    }
                }
            }
            else
            {
                var distance = offset.Length();
                if (distance <= remaining)
                {
                    puppet.GlobalPosition = to;
                    next++;
                    traversal.Active = false;
                    remaining -= (float)distance;
                }
                else
                {
                    float t = distance > 1e-4f ? Math.Clamp(remaining / (float)distance, 0f, 1f) : 1f;
                    puppet.GlobalPosition = from + offset * t;
                    traversal.Progress = Math.Clamp((float)traversal.Origin.DistanceTo(puppet.GlobalPosition) / Math.Max(1e-4f, (float)traversal.Origin.DistanceTo(to)), 0f, 1f);
                    remaining = 0f;
                }
            }
            Face(puppet, offset);
        }
    }

    private static Vector3 SampleArcPoint(in NavTraversalState state, float t) =>
        new(
            (float)(state.Origin.X + (state.Target.X - state.Origin.X) * t),
            NavTraversal.SampleArcY((float)state.Origin.Y, (float)state.Target.Y, t, state.Mode),
            (float)(state.Origin.Z + (state.Target.Z - state.Origin.Z) * t));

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

public enum NavDoorAction { None, Opened, Blocked }

public static class NavDoorTraversal
{
    public const float ApproachRadiusMeters = 1.4f;
    public const float MaxVerticalOffsetMeters = 1.8f;

    public static bool IsNearSegment(Vector3 from, Vector3 to, Vector3 doorPos, float radius = ApproachRadiusMeters)
    {
        var a = new Vector2(from.X, from.Z);
        var b = new Vector2(to.X, to.Z);
        var p = new Vector2(doorPos.X, doorPos.Z);
        var ab = b - a;
        double lenSq = ab.LengthSquared();
        double t = lenSq < 1e-6 ? 0.0 : Math.Clamp((p - a).Dot(ab) / lenSq, 0.0, 1.0);
        double segY = from.Y + (to.Y - from.Y) * t;
        if (MathF.Abs((float)(doorPos.Y - segY)) > MaxVerticalOffsetMeters) return false;
        var closest = a + ab * (float)t;
        return closest.DistanceTo(p) <= radius;
    }

    public static bool IsApproaching(Vector3 from, Vector3 to, Vector3 doorPos) =>
        (to.X - from.X) * (doorPos.X - from.X) + (to.Z - from.Z) * (doorPos.Z - from.Z) > 0;

    public static NavDoorAction EvaluateDoor(bool isOpen, bool isBlocked, Action openDoor)
    {
        if (isOpen) return NavDoorAction.None;
        if (isBlocked) return NavDoorAction.Blocked;
        openDoor();
        return NavDoorAction.Opened;
    }
}

internal enum DoorMapPublication { None, BarrierRequired, Completed }

internal sealed class DoorMapPublicationTracker<T> where T : notnull
{
    private readonly Dictionary<T, bool> _pending = [];

    internal bool IsPending(T map) => _pending.ContainsKey(map);

    internal void Change(T map) => _pending[map] = false;

    internal void Remove(T map) => _pending.Remove(map);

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
