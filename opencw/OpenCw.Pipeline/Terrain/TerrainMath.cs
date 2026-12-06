using System;

namespace OpenCommonwealth.Services.Terrain;

public readonly record struct Vec3d(double X, double Y, double Z)
{
    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3d operator *(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    public double Dot(Vec3d o) => X * o.X + Y * o.Y + Z * o.Z;
    public Vec3d Cross(Vec3d o) => new(Y * o.Z - Z * o.Y, Z * o.X - X * o.Z, X * o.Y - Y * o.X);
    public double Length => Math.Sqrt(Dot(this));
    public Vec3d Normalized() { double l = Length; return l > 0 ? this * (1.0 / l) : this; }
}

public readonly record struct Aabb(Vec3d Min, Vec3d Max)
{
    public double DistanceTo(Vec3d p)
    {
        double dx = Math.Max(Math.Max(Min.X - p.X, 0), p.X - Max.X);
        double dy = Math.Max(Math.Max(Min.Y - p.Y, 0), p.Y - Max.Y);
        double dz = Math.Max(Math.Max(Min.Z - p.Z, 0), p.Z - Max.Z);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

public readonly record struct Plane(Vec3d Normal, double D)
{
    public double SignedDistance(Vec3d p) => Normal.Dot(p) + D;
}

public sealed class Frustum
{
    public Plane[] Planes { get; }

    public Frustum(Plane[] planes) { Planes = planes; }

    public bool Intersects(Aabb box)
    {
        foreach (var p in Planes)
        {
            var n = p.Normal;
            var positive = new Vec3d(n.X >= 0 ? box.Max.X : box.Min.X,
                                     n.Y >= 0 ? box.Max.Y : box.Min.Y,
                                     n.Z >= 0 ? box.Max.Z : box.Min.Z);
            if (p.SignedDistance(positive) < 0) return false;
        }
        return true;
    }

    public static Plane FromGodotPlane(double nx, double ny, double nz, double d, double fo4ToGodot) =>
        new(new Vec3d(-nx, nz, -ny), d / fo4ToGodot);
}
