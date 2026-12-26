using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Navigation;

public readonly record struct NavSpot(string Navmesh, int Triangle);

public sealed record NavTripNode(string Navmesh, float X, float Y, float Z, IReadOnlyList<string> Neighbours, IReadOnlyList<string> Doors);

public sealed record NavTripHop(string From, string To, string? Door);

public sealed record NavTripSegment(string FromNavmesh, string ToNavmesh, string? ExitDoor);

public sealed record NavTripLeg(NavSpot From, NavSpot To, IReadOnlyList<NavSpot> Path, float Cost, string? ExitDoor, bool NeedsOpening,
    string? DestinationDoor = null, string? DestinationCell = null);

public sealed record NavTrip(IReadOnlyList<NavTripLeg> Legs)
{
    public float Cost => Legs.Sum(l => l.Cost);

    public int DoorCrossings => Legs.Count(l => l.ExitDoor != null);

    public IReadOnlyList<string> Navmeshes => Legs.SelectMany(l => l.Path.Select(p => p.Navmesh)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

public sealed class NavTripGraph
{
    public const float DoorCost = 256f;

    private readonly Dictionary<string, NavTripNode> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _hinted = new(StringComparer.OrdinalIgnoreCase);

    public NavTripGraph(IEnumerable<NavTripNode> nodes, IEnumerable<IReadOnlyList<string>> hintedPaths)
    {
        foreach (var node in nodes) _nodes[node.Navmesh] = node;
        foreach (var path in hintedPaths)
            for (var i = 0; i + 1 < path.Count; i++)
            {
                Hint(path[i], path[i + 1]);
                Hint(path[i + 1], path[i]);
            }
    }

    public NavTripNode? NodeOf(string navmesh) => _nodes.GetValueOrDefault(navmesh);

    public IReadOnlyList<string> DoorsOf(string navmesh) => _nodes.TryGetValue(navmesh, out var node) ? node.Doors : [];

    public IReadOnlyList<NavTripHop>? Route(string start, string goal, Func<string, string?> doorDestination)
    {
        if (!_nodes.ContainsKey(start) || !_nodes.ContainsKey(goal)) return null;
        var best = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { [start] = 0f };
        var came = new Dictionary<string, NavTripHop>(StringComparer.OrdinalIgnoreCase);
        var settled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new PriorityQueue<string, float>();
        queue.Enqueue(start, 0f);
        while (queue.TryDequeue(out var at, out var cost))
        {
            if (!settled.Add(at)) continue;
            if (string.Equals(at, goal, StringComparison.OrdinalIgnoreCase)) return Unwind(came, start, goal);
            var node = _nodes[at];
            _hinted.TryGetValue(at, out var hinted);
            foreach (var next in hinted == null ? node.Neighbours : node.Neighbours.Concat(hinted))
                Relax(at, next, null, cost + Distance(node, next));
            foreach (var gate in node.Doors)
                if (doorDestination(gate) is { } across)
                    Relax(at, across, gate, cost + DoorCost);
        }
        return null;

        void Relax(string source, string target, string? via, float total)
        {
            if (!float.IsFinite(total) || !_nodes.ContainsKey(target) || settled.Contains(target)) return;
            if (best.TryGetValue(target, out var known) && known <= total) return;
            best[target] = total;
            came[target] = new NavTripHop(source, target, via);
            queue.Enqueue(target, total);
        }
    }

    public static IReadOnlyList<NavTripSegment> Split(string start, string goal, IReadOnlyList<NavTripHop> hops)
    {
        var segments = new List<NavTripSegment>();
        var entry = start;
        foreach (var hop in hops)
        {
            if (hop.Door == null) continue;
            segments.Add(new NavTripSegment(entry, hop.From, hop.Door));
            entry = hop.To;
        }
        segments.Add(new NavTripSegment(entry, goal, null));
        return segments;
    }

    private void Hint(string source, string target)
    {
        if (!_hinted.TryGetValue(source, out var set)) _hinted[source] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.Add(target);
    }

    private float Distance(NavTripNode origin, string target)
    {
        if (!_nodes.TryGetValue(target, out var other)) return DoorCost;
        var dx = origin.X - other.X;
        var dy = origin.Y - other.Y;
        var dz = origin.Z - other.Z;
        var dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        return float.IsFinite(dist) ? dist : DoorCost;
    }

    private static List<NavTripHop> Unwind(Dictionary<string, NavTripHop> came, string start, string goal)
    {
        var hops = new List<NavTripHop>();
        for (var at = goal; !string.Equals(at, start, StringComparison.OrdinalIgnoreCase);)
        {
            var hop = came[at];
            hops.Add(hop);
            at = hop.From;
        }
        hops.Reverse();
        return hops;
    }
}

public readonly record struct NavTriangleHit(int Triangle, float VerticalGap, float HorizontalDistanceSq, bool IsExact)
{
    public static readonly NavTriangleHit None = new(-1, float.MaxValue, float.MaxValue, false);
    public bool Found => Triangle >= 0;
}

public enum NavTripStatus
{
    Idle,
    WalkingLeg,
    WaitingForDoor,
    Completed,
    Failed,
}

public sealed class NavTripExecutor
{
    public NavTripStatus Status { get; private set; } = NavTripStatus.Idle;
    public NavTrip? Trip { get; private set; }
    public int CurrentLegIndex { get; private set; } = -1;
    public int LegRetries { get; private set; }
    public int MaxRetriesPerLeg { get; private set; } = 2;
    public string? PendingExitDoor { get; private set; }
    public int TotalLegs => Trip?.Legs.Count ?? 0;
    public int CompletedLegs => Status == NavTripStatus.Completed ? TotalLegs : Math.Max(0, CurrentLegIndex);

    public NavTripLeg? CurrentLeg =>
        Trip is { } trip && CurrentLegIndex >= 0 && CurrentLegIndex < trip.Legs.Count
            ? trip.Legs[CurrentLegIndex]
            : null;

    public bool Start(NavTrip? trip, int maxRetriesPerLeg = 2)
    {
        PendingExitDoor = null;
        LegRetries = 0;
        MaxRetriesPerLeg = Math.Max(0, maxRetriesPerLeg);
        if (trip is null)
        {
            Trip = null;
            CurrentLegIndex = -1;
            Status = NavTripStatus.Failed;
            return false;
        }
        Trip = trip;
        CurrentLegIndex = 0;
        Status = trip.Legs.Count == 0 ? NavTripStatus.Completed : NavTripStatus.WalkingLeg;
        return true;
    }

    public NavTripStatus OnLegReached()
    {
        if (Status != NavTripStatus.WalkingLeg || CurrentLeg is not { } leg) return Status;
        LegRetries = 0;
        if (!string.IsNullOrWhiteSpace(leg.ExitDoor))
        {
            PendingExitDoor = leg.ExitDoor;
            Status = NavTripStatus.WaitingForDoor;
            return Status;
        }
        CurrentLegIndex++;
        Status = CurrentLegIndex >= TotalLegs ? NavTripStatus.Completed : NavTripStatus.WalkingLeg;
        return Status;
    }

    public bool OnDoorCrossed(string doorFormKey)
    {
        if (Status != NavTripStatus.WaitingForDoor || Trip is null || string.IsNullOrWhiteSpace(doorFormKey)) return false;
        if (!string.Equals(PendingExitDoor, doorFormKey, StringComparison.OrdinalIgnoreCase))
            return false;
        PendingExitDoor = null;
        LegRetries = 0;
        CurrentLegIndex++;
        Status = CurrentLegIndex >= Trip.Legs.Count ? NavTripStatus.Completed : NavTripStatus.WalkingLeg;
        return true;
    }

    public bool OnLegFailed()
    {
        if (Status != NavTripStatus.WalkingLeg) return false;
        LegRetries++;
        if (LegRetries <= MaxRetriesPerLeg) return true;
        PendingExitDoor = null;
        Status = NavTripStatus.Failed;
        return false;
    }

    public void Abort()
    {
        if (Status == NavTripStatus.Completed || Status == NavTripStatus.Idle) return;
        PendingExitDoor = null;
        Status = NavTripStatus.Failed;
    }

    public void Reset()
    {
        Trip = null;
        CurrentLegIndex = -1;
        LegRetries = 0;
        PendingExitDoor = null;
        Status = NavTripStatus.Idle;
    }
}

public static class NavTriangleCentroid
{
    public static bool TryGet(NavmeshData mesh, int triangle, out float x, out float y, out float z)
    {
        x = y = z = 0f;
        if (triangle < 0 || triangle * 3 + 2 >= mesh.Triangles.Length) return false;
        var v = mesh.Vertices;
        var sx = 0f;
        var sy = 0f;
        var sz = 0f;
        for (var i = 0; i < 3; i++)
        {
            var at = mesh.Triangles[triangle * 3 + i];
            if (at < 0 || at * 3 + 2 >= v.Length) return false;
            sx += v[at * 3];
            sy += v[at * 3 + 1];
            sz += v[at * 3 + 2];
        }
        x = sx / 3f;
        y = sy / 3f;
        z = sz / 3f;
        return float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);
    }
}

public static class NavDoorKeyPolicy
{
    public static bool ActorHasRequiredKey<TKey>(
        bool hasLockData,
        TKey? lockKey,
        IReadOnlySet<TKey>? actorItems)
        where TKey : struct =>
        hasLockData
        && lockKey is { } requiredKey
        && actorItems is { Count: > 0 }
        && actorItems.Contains(requiredKey);
}

public static class NavTriangleLocator
{
    public const float MaxVerticalMetres = 2.5f;
    public const float MaxEdgeFallbackMetres = 1.5f;
    private const float EdgeSlack = 1e-3f;

    public static int Find(NavmeshData mesh, float x, float y, float z) => FindBest(mesh, x, y, z, 0f).Triangle;

    public static bool IsBetterHit(NavTriangleHit candidate, NavTriangleHit current)
    {
        if (!candidate.Found) return false;
        if (!current.Found) return true;
        if (candidate.IsExact != current.IsExact) return candidate.IsExact;
        if (candidate.IsExact) return candidate.VerticalGap < current.VerticalGap;
        if (MathF.Abs(candidate.HorizontalDistanceSq - current.HorizontalDistanceSq) > 1e-6f)
            return candidate.HorizontalDistanceSq < current.HorizontalDistanceSq;
        return candidate.VerticalGap < current.VerticalGap;
    }

    public static NavTriangleHit FindBest(
        NavmeshData mesh,
        float x,
        float y,
        float z,
        float maxEdgeFallbackMetres = MaxEdgeFallbackMetres)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            return NavTriangleHit.None;
        var best = NavTriangleHit.None;
        var allowFallback = float.IsFinite(maxEdgeFallbackMetres) && maxEdgeFallbackMetres > 0f;
        var maxFallbackSq = allowFallback ? maxEdgeFallbackMetres * maxEdgeFallbackMetres : 0f;
        var v = mesh.Vertices;
        for (var t = 0; t < mesh.Triangles.Length / 3; t++)
        {
            int a = mesh.Triangles[t * 3], b = mesh.Triangles[t * 3 + 1], c = mesh.Triangles[t * 3 + 2];
            if (a == b || b == c || a == c || a < 0 || b < 0 || c < 0 || Math.Max(a, Math.Max(b, c)) * 3 + 2 >= v.Length) continue;
            float ax = v[a * 3], ay = v[a * 3 + 1], az = v[a * 3 + 2];
            float bx = v[b * 3], by = v[b * 3 + 1], bz = v[b * 3 + 2];
            float cx = v[c * 3], cy = v[c * 3 + 1], cz = v[c * 3 + 2];
            var det = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
            if (MathF.Abs(det) < 1e-9f) continue;
            var wa = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / det;
            var wb = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / det;
            var wc = 1f - wa - wb;
            if (wa >= -EdgeSlack && wb >= -EdgeSlack && wc >= -EdgeSlack)
            {
                var gap = MathF.Abs(wa * ay + wb * by + wc * cy - y);
                if (gap <= MaxVerticalMetres)
                {
                    var exactHit = new NavTriangleHit(t, gap, 0f, true);
                    if (IsBetterHit(exactHit, best)) best = exactHit;
                }
                continue;
            }
            if (!allowFallback || best.IsExact) continue;
            ClosestBarycentricXz(x, z, ax, az, bx, bz, cx, cz, out var cu, out var cv, out var cw);
            var qx = cu * ax + cv * bx + cw * cx;
            var qy = cu * ay + cv * by + cw * cy;
            var qz = cu * az + cv * bz + cw * cz;
            var dx = x - qx;
            var dz = z - qz;
            var distSq = dx * dx + dz * dz;
            if (distSq > maxFallbackSq) continue;
            var fallbackGap = MathF.Abs(qy - y);
            if (fallbackGap > MaxVerticalMetres) continue;
            var fallbackHit = new NavTriangleHit(t, fallbackGap, distSq, false);
            if (IsBetterHit(fallbackHit, best)) best = fallbackHit;
        }
        return best;
    }

    private static void ClosestBarycentricXz(
        float px, float pz,
        float ax, float az,
        float bx, float bz,
        float cx, float cz,
        out float u, out float v, out float w)
    {
        float abx = bx - ax, abz = bz - az;
        float acx = cx - ax, acz = cz - az;
        float apx = px - ax, apz = pz - az;
        float d1 = abx * apx + abz * apz;
        float d2 = acx * apx + acz * apz;
        if (d1 <= 0f && d2 <= 0f) { u = 1f; v = 0f; w = 0f; return; }

        float bpx = px - bx, bpz = pz - bz;
        float d3 = abx * bpx + abz * bpz;
        float d4 = acx * bpx + acz * bpz;
        if (d3 >= 0f && d4 <= d3) { u = 0f; v = 1f; w = 0f; return; }

        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0f && d1 >= 0f && d3 <= 0f)
        {
            v = d1 / (d1 - d3);
            u = 1f - v;
            w = 0f;
            return;
        }

        float cpx = px - cx, cpz = pz - cz;
        float d5 = abx * cpx + abz * cpz;
        float d6 = acx * cpx + acz * cpz;
        if (d6 >= 0f && d5 <= d6) { u = 0f; v = 0f; w = 1f; return; }

        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0f && d2 >= 0f && d6 <= 0f)
        {
            w = d2 / (d2 - d6);
            u = 1f - w;
            v = 0f;
            return;
        }

        float va = d3 * d6 - d5 * d4;
        if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
        {
            w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            u = 0f;
            v = 1f - w;
            return;
        }

        float denom = va + vb + vc;
        if (MathF.Abs(denom) < 1e-9f) { u = 1f; v = 0f; w = 0f; return; }
        float inv = 1f / denom;
        v = vb * inv;
        w = vc * inv;
        u = 1f - v - w;
    }
}
