using System;

namespace OpenCommonwealth.Services.Hlod;

public sealed class TriangleBvh
{
    public const int MaxLeafSize = TriangleBvhBuilder.MaxLeafSize;
    public const int MaxDepth = TriangleBvhBuilder.MaxDepth;
    private const int StackSize = MaxDepth + 4;

    private sealed class Scratch
    {
        public readonly int[] Nodes = new int[StackSize];
        public readonly double[] Keys = new double[StackSize];
    }

    [ThreadStatic] private static Scratch? _scratch;

    private readonly BvhNode[] _nodes;
    private readonly double[] _tris;
    private readonly int[] _ids;

    public TriangleBvh(double[] triangles, bool reorderInPlace = false)
    {
        (_nodes, _tris, _ids) = TriangleBvhBuilder.Build(triangles, reorderInPlace);
        TriangleCount = triangles.Length / 9;
    }

    public int TriangleCount { get; }

    public int NodeCount => _nodes.Length;

    public double Distance(double px, double py, double pz) =>
        Closest(px, py, pz, out var hit) ? Math.Sqrt(hit.DistanceSq) : double.PositiveInfinity;

    public bool Closest(double px, double py, double pz, out PointHit hit)
    {
        var none = new NoPenalty();
        return Closest(px, py, pz, ref none, out hit);
    }

    public bool Closest<TPenalty>(double px, double py, double pz, ref TPenalty penalty, out PointHit hit)
        where TPenalty : struct, IPointPenalty
    {
        hit = new PointHit { DistanceSq = double.MaxValue, Triangle = -1 };
        if (TriangleCount == 0) return false;
        var scratch = _scratch ??= new Scratch();
        int[] stack = scratch.Nodes;
        double[] keys = scratch.Keys;
        BvhNode[] nodes = _nodes;
        int sp = 0, ni = 0;
        double best = double.MaxValue;
        while (true)
        {
            ref BvhNode n = ref nodes[ni];
            if (n.Count > 0)
            {
                for (int i = n.First, end = n.First + n.Count; i < end; i++)
                {
                    double d = TriangleBvhMath.ClosestOnTriangle(px, py, pz, _tris, i * 9, out double u, out double v);
                    if (d >= best) continue;
                    double score = d + penalty.Of(_ids[i]);
                    if (score >= best) continue;
                    best = score;
                    hit.DistanceSq = d;
                    hit.Triangle = _ids[i];
                    hit.U = u;
                    hit.V = v;
                }
            }
            else
            {
                int near = n.First, far = near + 1;
                double d0 = TriangleBvhMath.BoxDistanceSq(ref nodes[near], px, py, pz);
                double d1 = TriangleBvhMath.BoxDistanceSq(ref nodes[far], px, py, pz);
                if (d1 < d0)
                {
                    double swap = d0;
                    d0 = d1;
                    d1 = swap;
                    near = far;
                    far = n.First;
                }
                if (d0 < best)
                {
                    if (d1 < best) { stack[sp] = far; keys[sp] = d1; sp++; }
                    ni = near;
                    continue;
                }
            }
            bool popped = false;
            while (sp > 0)
            {
                sp--;
                if (keys[sp] < best) { ni = stack[sp]; popped = true; break; }
            }
            if (!popped) return true;
        }
    }

    public bool Occluded(double ox, double oy, double oz, double dx, double dy, double dz, double maxT)
    {
        var all = new AcceptAllTriangles();
        return Trace(ox, oy, oz, dx, dy, dz, TriangleBvhMath.MinHitDistance, maxT, 0, ref all, true, out _);
    }

    public bool Occluded<TFilter>(double ox, double oy, double oz, double dx, double dy, double dz, double maxT, ref TFilter filter)
        where TFilter : struct, ITriangleFilter =>
        Trace(ox, oy, oz, dx, dy, dz, TriangleBvhMath.MinHitDistance, maxT, 0, ref filter, true, out _);

    public bool Intersect(double ox, double oy, double oz, double dx, double dy, double dz, double tMin, double tMax, out RayHit hit)
    {
        var all = new AcceptAllTriangles();
        return Trace(ox, oy, oz, dx, dy, dz, tMin, tMax, 0, ref all, false, out hit);
    }

    public bool Intersect<TFilter>(double ox, double oy, double oz, double dx, double dy, double dz, double tMin, double tMax,
                                   ref TFilter filter, out RayHit hit, double slack = 0)
        where TFilter : struct, ITriangleFilter =>
        Trace(ox, oy, oz, dx, dy, dz, tMin, tMax, slack, ref filter, false, out hit);

    private bool Trace<TFilter>(double ox, double oy, double oz, double dx, double dy, double dz, double tMin, double tMax,
                                double slack, ref TFilter filter, bool anyHit, out RayHit hit)
        where TFilter : struct, ITriangleFilter
    {
        hit = new RayHit { T = double.PositiveInfinity, Triangle = -1 };
        if (TriangleCount == 0) return false;
        double ix = 1 / NonZero(dx), iy = 1 / NonZero(dy), iz = 1 / NonZero(dz);
        bool nx = ix < 0, ny = iy < 0, nz = iz < 0;
        var scratch = _scratch ??= new Scratch();
        int[] stack = scratch.Nodes;
        double[] keys = scratch.Keys;
        BvhNode[] nodes = _nodes;
        double[] t = _tris;
        double best = tMax;
        double frontMin = tMin - slack, backMin = tMin + slack, start = frontMin < 0 ? frontMin : 0;
        bool found = false;
        int sp = 0, ni = 0;

        ref BvhNode root = ref nodes[0];
        double lo = ((nx ? root.MaxX : root.MinX) - ox) * ix, hi = ((nx ? root.MinX : root.MaxX) - ox) * ix;
        double a = ((ny ? root.MaxY : root.MinY) - oy) * iy, b = ((ny ? root.MinY : root.MaxY) - oy) * iy;
        if (a > lo) lo = a;
        if (b < hi) hi = b;
        a = ((nz ? root.MaxZ : root.MinZ) - oz) * iz; b = ((nz ? root.MinZ : root.MaxZ) - oz) * iz;
        if (a > lo) lo = a;
        if (b < hi) hi = b;
        if (lo < start) lo = start;
        if (hi + 1e-9 * (hi < 0 ? -hi : hi) < lo || lo > best) return false;

        while (true)
        {
            ref BvhNode n = ref nodes[ni];
            if (n.Count > 0)
            {
                for (int i = n.First, end = n.First + n.Count; i < end; i++)
                {
                    int o = i * 9;
                    double ax = t[o], ay = t[o + 1], az = t[o + 2];
                    double e1x = t[o + 3] - ax, e1y = t[o + 4] - ay, e1z = t[o + 5] - az;
                    double e2x = t[o + 6] - ax, e2y = t[o + 7] - ay, e2z = t[o + 8] - az;
                    double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
                    double det = e1x * px + e1y * py + e1z * pz;
                    if (det > -1e-12 && det < 1e-12) continue;
                    double inv = 1 / det;
                    double sx = ox - ax, sy = oy - ay, sz = oz - az;
                    double u = (sx * px + sy * py + sz * pz) * inv;
                    if (u < 0 || u > 1) continue;
                    double qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
                    double v = (dx * qx + dy * qy + dz * qz) * inv;
                    if (v < 0 || u + v > 1) continue;
                    double dist = (e2x * qx + e2y * qy + e2z * qz) * inv;
                    if (dist > best || dist <= (det > 0 ? backMin : frontMin)) continue;
                    if (!filter.Accept(_ids[i])) continue;
                    found = true;
                    if (anyHit) return true;
                    best = dist;
                    hit.T = dist;
                    hit.Triangle = _ids[i];
                    hit.U = u;
                    hit.V = v;
                    hit.BackFace = det > 0;
                }
            }
            else
            {
                int c = n.First;
                ref BvhNode l = ref nodes[c];
                double lLo = ((nx ? l.MaxX : l.MinX) - ox) * ix, lHi = ((nx ? l.MinX : l.MaxX) - ox) * ix;
                a = ((ny ? l.MaxY : l.MinY) - oy) * iy; b = ((ny ? l.MinY : l.MaxY) - oy) * iy;
                if (a > lLo) lLo = a;
                if (b < lHi) lHi = b;
                a = ((nz ? l.MaxZ : l.MinZ) - oz) * iz; b = ((nz ? l.MinZ : l.MaxZ) - oz) * iz;
                if (a > lLo) lLo = a;
                if (b < lHi) lHi = b;
                if (lLo < start) lLo = start;
                bool lHit = lHi + 1e-9 * (lHi < 0 ? -lHi : lHi) >= lLo && lLo <= best;

                ref BvhNode r = ref nodes[c + 1];
                double rLo = ((nx ? r.MaxX : r.MinX) - ox) * ix, rHi = ((nx ? r.MinX : r.MaxX) - ox) * ix;
                a = ((ny ? r.MaxY : r.MinY) - oy) * iy; b = ((ny ? r.MinY : r.MaxY) - oy) * iy;
                if (a > rLo) rLo = a;
                if (b < rHi) rHi = b;
                a = ((nz ? r.MaxZ : r.MinZ) - oz) * iz; b = ((nz ? r.MinZ : r.MaxZ) - oz) * iz;
                if (a > rLo) rLo = a;
                if (b < rHi) rHi = b;
                if (rLo < start) rLo = start;
                bool rHit = rHi + 1e-9 * (rHi < 0 ? -rHi : rHi) >= rLo && rLo <= best;

                if (lHit && rHit)
                {
                    if (lLo <= rLo) { stack[sp] = c + 1; keys[sp] = rLo; ni = c; }
                    else { stack[sp] = c; keys[sp] = lLo; ni = c + 1; }
                    sp++;
                    continue;
                }
                if (lHit) { ni = c; continue; }
                if (rHit) { ni = c + 1; continue; }
            }
            bool popped = false;
            while (sp > 0)
            {
                sp--;
                if (keys[sp] <= best) { ni = stack[sp]; popped = true; break; }
            }
            if (!popped) return found;
        }
    }

    private static double NonZero(double v) => v > -1e-12 && v < 1e-12 ? (v < 0 ? -1e-12 : 1e-12) : v;

    public static bool RayHitsTriangle(double ox, double oy, double oz, double dx, double dy, double dz, double maxT,
                                       double[] t, int o) =>
        TriangleBvhMath.RayHitsTriangle(ox, oy, oz, dx, dy, dz, maxT, t, o);

    public static bool Intersect(double[] t, int o, double ox, double oy, double oz, double dx, double dy, double dz,
                                 double tMin, double tMax, out double dist, out double u, out double v, out bool back,
                                 double slack = 0) =>
        TriangleBvhMath.Intersect(t, o, ox, oy, oz, dx, dy, dz, tMin, tMax, out dist, out u, out v, out back, slack);

    public static double PointTriangleDistanceSq(double px, double py, double pz, double[] t, int o) =>
        TriangleBvhMath.PointTriangleDistanceSq(px, py, pz, t, o);

    public static double ClosestOnTriangle(double px, double py, double pz, double[] t, int o, out double u, out double v) =>
        TriangleBvhMath.ClosestOnTriangle(px, py, pz, t, o, out u, out v);
}
