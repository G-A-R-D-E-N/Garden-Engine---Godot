using System;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.Hlod;

public interface ITriangleFilter
{
    bool Accept(int triangle);
}

public struct AcceptAllTriangles : ITriangleFilter
{
    public readonly bool Accept(int triangle) => true;
}

public interface IPointPenalty
{
    double Of(int triangle);
}

public struct NoPenalty : IPointPenalty
{
    public readonly double Of(int triangle) => 0;
}

public struct RayHit
{
    public double T;
    public int Triangle;
    public double U, V;
    public bool BackFace;
}

public struct PointHit
{
    public double DistanceSq;
    public int Triangle;
    public double U, V;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BvhNode
{
    public float MinX, MinY, MinZ;
    public int First;
    public float MaxX, MaxY, MaxZ;
    public int Count;
}

internal static class TriangleBvhMath
{
    internal const double MinHitDistance = 1e-6;

    internal static bool RayHitsTriangle(double ox, double oy, double oz, double dx, double dy, double dz, double maxT,
                                         double[] t, int o) =>
        Intersect(t, o, ox, oy, oz, dx, dy, dz, MinHitDistance, maxT, out _, out _, out _, out _);

    internal static bool Intersect(double[] t, int o, double ox, double oy, double oz, double dx, double dy, double dz,
                                   double tMin, double tMax, out double dist, out double u, out double v, out bool back,
                                   double slack = 0)
    {
        double ax = t[o], ay = t[o + 1], az = t[o + 2];
        double e1x = t[o + 3] - ax, e1y = t[o + 4] - ay, e1z = t[o + 5] - az;
        double e2x = t[o + 6] - ax, e2y = t[o + 7] - ay, e2z = t[o + 8] - az;
        double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
        double det = e1x * px + e1y * py + e1z * pz;
        dist = u = v = 0;
        back = det > 0;
        if (Math.Abs(det) < 1e-12) return false;
        double inv = 1 / det;
        double sx = ox - ax, sy = oy - ay, sz = oz - az;
        u = (sx * px + sy * py + sz * pz) * inv;
        if (u < 0 || u > 1) return false;
        double qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
        v = (dx * qx + dy * qy + dz * qz) * inv;
        if (v < 0 || u + v > 1) return false;
        dist = (e2x * qx + e2y * qy + e2z * qz) * inv;
        return dist > (back ? tMin + slack : tMin - slack) && dist <= tMax;
    }

    internal static double BoxDistanceSq(ref BvhNode n, double x, double y, double z)
    {
        double dx = n.MinX - x, dy = n.MinY - y, dz = n.MinZ - z;
        if (dx < 0) { dx = x - n.MaxX; if (dx < 0) dx = 0; }
        if (dy < 0) { dy = y - n.MaxY; if (dy < 0) dy = 0; }
        if (dz < 0) { dz = z - n.MaxZ; if (dz < 0) dz = 0; }
        return dx * dx + dy * dy + dz * dz;
    }

    internal static double PointTriangleDistanceSq(double px, double py, double pz, double[] t, int o) =>
        ClosestOnTriangle(px, py, pz, t, o, out _, out _);

    internal static double ClosestOnTriangle(double px, double py, double pz, double[] t, int o, out double u, out double v)
    {
        double ax = t[o], ay = t[o + 1], az = t[o + 2];
        double bx = t[o + 3], by = t[o + 4], bz = t[o + 5];
        double cx = t[o + 6], cy = t[o + 7], cz = t[o + 8];
        double abx = bx - ax, aby = by - ay, abz = bz - az;
        double acx = cx - ax, acy = cy - ay, acz = cz - az;
        double apx = px - ax, apy = py - ay, apz = pz - az;
        double d1 = abx * apx + aby * apy + abz * apz, d2 = acx * apx + acy * apy + acz * apz;
        if (d1 <= 0 && d2 <= 0) { u = 0; v = 0; return Sq(px - ax, py - ay, pz - az); }

        double bpx = px - bx, bpy = py - by, bpz = pz - bz;
        double d3 = abx * bpx + aby * bpy + abz * bpz, d4 = acx * bpx + acy * bpy + acz * bpz;
        if (d3 >= 0 && d4 <= d3) { u = 1; v = 0; return Sq(px - bx, py - by, pz - bz); }

        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            double s = d1 / (d1 - d3);
            u = s; v = 0;
            return Sq(px - (ax + s * abx), py - (ay + s * aby), pz - (az + s * abz));
        }

        double cpx = px - cx, cpy = py - cy, cpz = pz - cz;
        double d5 = abx * cpx + aby * cpy + abz * cpz, d6 = acx * cpx + acy * cpy + acz * cpz;
        if (d6 >= 0 && d5 <= d6) { u = 0; v = 1; return Sq(px - cx, py - cy, pz - cz); }

        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            double w = d2 / (d2 - d6);
            u = 0; v = w;
            return Sq(px - (ax + w * acx), py - (ay + w * acy), pz - (az + w * acz));
        }

        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            u = 1 - w; v = w;
            return Sq(px - (bx + w * (cx - bx)), py - (by + w * (cy - by)), pz - (bz + w * (cz - bz)));
        }

        double denom = va + vb + vc;
        if (denom == 0)
        {
            double da = Sq(px - ax, py - ay, pz - az), db = Sq(px - bx, py - by, pz - bz), dc = Sq(px - cx, py - cy, pz - cz);
            if (da <= db && da <= dc) { u = 0; v = 0; return da; }
            if (db <= dc) { u = 1; v = 0; return db; }
            u = 0; v = 1;
            return dc;
        }
        double vv = vb / denom, ww = vc / denom;
        u = vv; v = ww;
        return Sq(px - (ax + abx * vv + acx * ww), py - (ay + aby * vv + acy * ww), pz - (az + abz * vv + acz * ww));
    }

    private static double Sq(double x, double y, double z) => x * x + y * y + z * z;
}

internal sealed class BvhBinSet
{
    internal const int Bins = 16;

    public readonly int[] Counts = new int[3 * Bins];
    public readonly float[] Bounds = new float[3 * Bins * 6];
    public readonly float[] Box = new float[6];
    public readonly float[] Centres = new float[6];

    public BvhBinSet() => Clear();

    public void Clear()
    {
        Array.Clear(Counts);
        for (int b = 0; b < 3 * Bins; b++) Reset(Bounds, b * 6);
        Reset(Box, 0);
        Reset(Centres, 0);
    }

    public static void Reset(float[] into, int at)
    {
        into[at] = into[at + 1] = into[at + 2] = float.MaxValue;
        into[at + 3] = into[at + 4] = into[at + 5] = float.MinValue;
    }

    public static void GrowPoint(float[] into, int at, float[] from, int f)
    {
        for (int k = 0; k < 3; k++)
        {
            if (from[f + k] < into[at + k]) into[at + k] = from[f + k];
            if (from[f + k] > into[at + 3 + k]) into[at + 3 + k] = from[f + k];
        }
    }

    public static void Grow(float[] into, int at, float[] from, int f)
    {
        for (int k = 0; k < 3; k++)
        {
            if (from[f + k] < into[at + k]) into[at + k] = from[f + k];
            if (from[f + 3 + k] > into[at + 3 + k]) into[at + 3 + k] = from[f + 3 + k];
        }
    }

    public void Merge(BvhBinSet other)
    {
        for (int b = 0; b < 3 * Bins; b++)
        {
            Counts[b] += other.Counts[b];
            Grow(Bounds, b * 6, other.Bounds, b * 6);
        }
        Grow(Box, 0, other.Box, 0);
        Grow(Centres, 0, other.Centres, 0);
    }
}
