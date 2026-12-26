using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Audio;

public readonly record struct AcousticTriangle(
    Vector3 A,
    Vector3 B,
    Vector3 C,
    AcousticMaterialKind Material);

public sealed class AcousticBvh
{
    private const int LeafSize = 4;
    private const int MaxDepth = 40;
    private const float Pad = 1e-3f;

    private struct Node
    {
        public Vector3 Min;
        public Vector3 Max;
        public int Start;
        public int Count;
        public int Right;
    }

    private readonly Vector3[] _a;
    private readonly Vector3[] _e1;
    private readonly Vector3[] _e2;
    private readonly Vector3[] _normals;
    private readonly AcousticMaterialKind[] _materials;
    private readonly int[] _order;
    private readonly Node[] _nodes;

    public int TriangleCount => _a.Length;

    public AcousticBvh(IReadOnlyList<AcousticTriangle> triangles)
    {
        ArgumentNullException.ThrowIfNull(triangles);
        int count = triangles.Count;
        _a = new Vector3[count];
        _e1 = new Vector3[count];
        _e2 = new Vector3[count];
        _normals = new Vector3[count];
        _materials = new AcousticMaterialKind[count];
        _order = new int[count];
        var centroids = new Vector3[count];

        for (int i = 0; i < count; i++)
        {
            var tri = triangles[i];
            _a[i] = tri.A;
            _e1[i] = tri.B - tri.A;
            _e2[i] = tri.C - tri.A;
            Vector3 n = Vector3.Cross(_e1[i], _e2[i]);
            float len = n.Length();
            _normals[i] = len > 1e-6f ? n / len : Vector3.UnitY;
            _materials[i] = tri.Material;
            _order[i] = i;
            centroids[i] = (tri.A + tri.B + tri.C) * (1f / 3f);
        }

        var nodes = new List<Node>(Math.Max(1, count));
        if (count > 0) Build(nodes, centroids, 0, count, 0);
        else nodes.Add(new Node { Min = Vector3.Zero, Max = Vector3.Zero });
        _nodes = nodes.ToArray();
    }

    public bool TraceClosest(Vector3 origin, Vector3 direction, float tMin, float tMax, out AcousticRayHit hit)
    {
        hit = default;
        if (_a.Length == 0) return false;
        float bestT = tMax;
        int bestTri = -1;
        var inv = new Vector3(1f / NonZero(direction.X), 1f / NonZero(direction.Y), 1f / NonZero(direction.Z));
        Span<int> stack = stackalloc int[MaxDepth + 4];
        int sp = 0;
        stack[sp++] = 0;

        while (sp > 0)
        {
            int idx = stack[--sp];
            ref readonly Node node = ref _nodes[idx];
            if (!Slab(node.Min, node.Max, origin, inv, tMin, bestT)) continue;
            if (node.Count > 0)
            {
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    int tri = _order[i];
                    if (IntersectTriangle(tri, origin, direction, tMin, bestT, out float t))
                    {
                        bestT = t;
                        bestTri = tri;
                    }
                }
                continue;
            }
            stack[sp++] = node.Right;
            stack[sp++] = idx + 1;
        }

        if (bestTri < 0) return false;
        Vector3 n = _normals[bestTri];
        if (Vector3.Dot(n, direction) > 0f) n = -n;
        hit = new AcousticRayHit(origin + direction * bestT, n, bestT, AcousticMaterialTable.Get(_materials[bestTri]), false, direction.Y > 0.12f);
        return true;
    }

    public int TraceAllHits(Vector3 from, Vector3 to, Span<AcousticRayHit> hitsOut)
    {
        if (_a.Length == 0 || hitsOut.IsEmpty) return 0;
        Vector3 delta = to - from;
        float maxDist = delta.Length();
        if (maxDist <= 1e-4f) return 0;
        Vector3 dir = delta / maxDist;
        int count = 0;
        float tCursor = 0.02f;

        while (count < hitsOut.Length && tCursor < maxDist - 0.02f)
        {
            if (!TraceClosest(from, dir, tCursor, maxDist - 0.02f, out var hit))
                break;
            if (count > 0 && hit.Material.Kind == hitsOut[count - 1].Material.Kind && hit.Distance - hitsOut[count - 1].Distance < 0.45f)
            {
                tCursor = hit.Distance + 0.05f;
                continue;
            }
            hitsOut[count++] = hit;
            tCursor = hit.Distance + 0.05f;
        }
        return count;
    }

    public int ProbeDiffractionPaths(Vector3 listener, Vector3 source, Vector3 blockerPoint, float offsetMeters, Span<DiffractionPath> pathsOut)
    {
        if (pathsOut.IsEmpty) return 0;
        Vector3 forward = source - listener;
        float dist = forward.Length();
        if (dist <= 0.1f) return 0;
        forward /= dist;
        Vector3 up = MathF.Abs(forward.Y) > 0.95f ? Vector3.UnitX : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(forward, up));
        Vector3 trueUp = Vector3.Normalize(Vector3.Cross(right, forward));

        Span<Vector3> probes = stackalloc Vector3[5];
        probes[0] = blockerPoint + right * offsetMeters;
        probes[1] = blockerPoint - right * offsetMeters;
        probes[2] = blockerPoint + right * (offsetMeters * 1.75f);
        probes[3] = blockerPoint - right * (offsetMeters * 1.75f);
        probes[4] = blockerPoint + trueUp * offsetMeters;

        int count = Math.Min(probes.Length, pathsOut.Length);
        Span<AcousticRayHit> scratch = stackalloc AcousticRayHit[1];
        for (int i = 0; i < count; i++)
        {
            Vector3 p = probes[i];
            bool leg1Clear = TraceAllHits(listener, p, scratch) == 0;
            bool leg2Clear = leg1Clear && TraceAllHits(p, source, scratch) == 0;
            pathsOut[i] = new DiffractionPath(p, Vector3.Distance(listener, p), Vector3.Distance(p, source), leg2Clear);
        }
        return count;
    }

    public static void AddBox(List<AcousticTriangle> list, Vector3 min, Vector3 max, AcousticMaterialKind material)
    {
        Vector3 p000 = new(min.X, min.Y, min.Z);
        Vector3 p100 = new(max.X, min.Y, min.Z);
        Vector3 p010 = new(min.X, max.Y, min.Z);
        Vector3 p110 = new(max.X, max.Y, min.Z);
        Vector3 p001 = new(min.X, min.Y, max.Z);
        Vector3 p101 = new(max.X, min.Y, max.Z);
        Vector3 p011 = new(min.X, max.Y, max.Z);
        Vector3 p111 = new(max.X, max.Y, max.Z);

        AddQuad(list, p000, p100, p110, p010, material);
        AddQuad(list, p101, p001, p011, p111, material);
        AddQuad(list, p001, p000, p010, p011, material);
        AddQuad(list, p100, p101, p111, p110, material);
        AddQuad(list, p010, p110, p111, p011, material);
        AddQuad(list, p001, p101, p100, p000, material);
    }

    public static void AddQuad(List<AcousticTriangle> list, Vector3 a, Vector3 b, Vector3 c, Vector3 d, AcousticMaterialKind material)
    {
        list.Add(new AcousticTriangle(a, b, c, material));
        list.Add(new AcousticTriangle(a, c, d, material));
    }

    private int Build(List<Node> nodes, Vector3[] centroids, int start, int count, int depth)
    {
        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        Vector3 cmin = min;
        Vector3 cmax = max;
        for (int i = start; i < start + count; i++)
        {
            int t = _order[i];
            Vector3 a = _a[t];
            Vector3 b = a + _e1[t];
            Vector3 c = a + _e2[t];
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
            cmin = Vector3.Min(cmin, centroids[t]);
            cmax = Vector3.Max(cmax, centroids[t]);
        }
        int index = nodes.Count;
        min -= new Vector3(Pad);
        max += new Vector3(Pad);
        nodes.Add(new Node { Min = min, Max = max, Start = start, Count = count });
        if (count <= LeafSize || depth >= MaxDepth) return index;

        Vector3 extent = cmax - cmin;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        float split = (Axis(cmin, axis) + Axis(cmax, axis)) * 0.5f;
        int mid = start;
        for (int i = start; i < start + count; i++)
        {
            if (Axis(centroids[_order[i]], axis) < split)
                (_order[i], _order[mid]) = (_order[mid++], _order[i]);
        }
        if (mid == start || mid == start + count) mid = start + count / 2;

        Build(nodes, centroids, start, mid - start, depth + 1);
        int right = Build(nodes, centroids, mid, start + count - mid, depth + 1);
        nodes[index] = new Node { Min = min, Max = max, Start = start, Count = 0, Right = right };
        return index;
    }

    private bool IntersectTriangle(int tri, Vector3 o, Vector3 d, float tMin, float tMax, out float t)
    {
        t = 0f;
        Vector3 e1 = _e1[tri];
        Vector3 e2 = _e2[tri];
        Vector3 p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-8f) return false;
        float invDet = 1f / det;
        Vector3 s = o - _a[tri];
        float u = Vector3.Dot(s, p) * invDet;
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * invDet;
        if (v < 0f || u + v > 1f) return false;
        t = Vector3.Dot(e2, q) * invDet;
        return t > tMin && t <= tMax;
    }

    private static float Axis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static float NonZero(float v) => MathF.Abs(v) < 1e-20f ? (v < 0f ? -1e-20f : 1e-20f) : v;

    private static bool Slab(Vector3 min, Vector3 max, Vector3 o, Vector3 inv, float tMin, float tMax)
    {
        Vector3 t0 = (min - o) * inv;
        Vector3 t1 = (max - o) * inv;
        Vector3 near = Vector3.Min(t0, t1);
        Vector3 far = Vector3.Max(t0, t1);
        float enter = MathF.Max(tMin, MathF.Max(near.X, MathF.Max(near.Y, near.Z)));
        float exit = MathF.Min(tMax, MathF.Min(far.X, MathF.Min(far.Y, far.Z)));
        return enter <= exit;
    }
}

public readonly record struct AudioRayTraceSnapshot(
    Vector3 ListenerPos,
    Vector3 LastListenerPos,
    Vector3 SourcePos,
    Vector3 LastSourcePos,
    bool HasCachedResult);

public static class AudioRayScheduler
{
    public static bool NeedsTrace(
        AudioRayPriority priority,
        float elapsedSinceLastTrace,
        in AudioRayTraceSnapshot state,
        in AudioRayBudget budget)
    {
        if (!state.HasCachedResult) return true;
        float interval = AudioSpatialPolicy.IntervalSeconds(priority, in budget);
        if (elapsedSinceLastTrace < interval) return false;
        if (priority == AudioRayPriority.Tier1Critical) return true;
        float threshSq = budget.CacheMoveThresholdMeters * budget.CacheMoveThresholdMeters;
        if (Vector3.DistanceSquared(state.ListenerPos, state.LastListenerPos) >= threshSq) return true;
        if (Vector3.DistanceSquared(state.SourcePos, state.LastSourcePos) >= threshSq) return true;
        return elapsedSinceLastTrace >= interval * 4f;
    }

    public static float PriorityScore(AudioRayPriority priority, float elapsedSeconds, float distanceMeters, in AudioRayBudget budget)
    {
        float interval = AudioSpatialPolicy.IntervalSeconds(priority, in budget);
        float urgency = elapsedSeconds / MathF.Max(0.01f, interval);
        float tierBonus = priority switch
        {
            AudioRayPriority.Tier1Critical => 100f,
            AudioRayPriority.Tier2Standard => 40f,
            _ => 10f,
        };
        float distFactor = 1f / (1f + MathF.Max(0f, distanceMeters) * 0.05f);
        return tierBonus + urgency * 15f + distFactor * 10f;
    }
}
