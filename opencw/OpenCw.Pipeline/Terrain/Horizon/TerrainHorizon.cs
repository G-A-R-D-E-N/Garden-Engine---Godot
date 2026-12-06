using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System;

namespace OpenCommonwealth.Services.Terrain.Horizon;

public sealed record HorizonPlacement(double AnchorLat, double AnchorLon, double AnchorFo4X, double AnchorFo4Y)
{
    public const double MetresPerUnit = 0.0142875;
    public const double WaterPlaneUnits = 450;

    private const double SemiMajor = 6378137.0;
    private const double Flattening = 1 / 298.257222101;
    private const double E2 = Flattening * (2 - Flattening);

    public static HorizonPlacement Commonwealth() =>
        new(42.3555, -71.0605, 5.5 * TerrainLodConstants.CellSizeFo4, -2.5 * TerrainLodConstants.CellSizeFo4);

    public double Radius
    {
        get
        {
            double s = Math.Sin(AnchorLat * Math.PI / 180);
            double w = 1 - E2 * s * s;
            double meridian = SemiMajor * (1 - E2) / Math.Pow(w, 1.5);
            double normal = SemiMajor / Math.Sqrt(w);
            return Math.Sqrt(meridian * normal);
        }
    }

    public (double Lat, double Lon) Geo(double east, double north)
    {
        double up = -(east * east + north * north) / (2 * Radius);
        var (sp, cp, sl, cl) = Trig(AnchorLat, AnchorLon);
        var (ox, oy, oz) = Ecef(AnchorLat, AnchorLon);
        double x = ox - sl * east - sp * cl * north + cp * cl * up;
        double y = oy + cl * east - sp * sl * north + cp * sl * up;
        double z = oz + cp * north + sp * up;
        double p = Math.Sqrt(x * x + y * y);
        double lat = Math.Atan2(z, p * (1 - E2));
        for (int n = 0; n < 6; n++)
        {
            double s = Math.Sin(lat), nu = SemiMajor / Math.Sqrt(1 - E2 * s * s);
            double h = p / Math.Cos(lat) - nu;
            lat = Math.Atan2(z, p * (1 - E2 * nu / (nu + h)));
        }
        return (lat * 180 / Math.PI, Math.Atan2(y, x) * 180 / Math.PI);
    }

    internal static (double SinLat, double CosLat, double SinLon, double CosLon) Trig(double lat, double lon)
    {
        double p = lat * Math.PI / 180, l = lon * Math.PI / 180;
        return (Math.Sin(p), Math.Cos(p), Math.Sin(l), Math.Cos(l));
    }

    internal static (double X, double Y, double Z) Ecef(double lat, double lon)
    {
        var (sp, cp, sl, cl) = Trig(lat, lon);
        double nu = SemiMajor / Math.Sqrt(1 - E2 * sp * sp);
        return (nu * cp * cl, nu * cp * sl, nu * (1 - E2) * sp);
    }

    public (double Lat, double Lon) GeoOfFo4(double fo4X, double fo4Y) =>
        Geo((fo4X - AnchorFo4X) * MetresPerUnit, (fo4Y - AnchorFo4Y) * MetresPerUnit);

    public static double Fo4Height(double metres) => metres / MetresPerUnit + WaterPlaneUnits;
}

public static class HorizonDistance
{
    public static float[] Metres(bool[] seed, int width, int height, double spacing) => Metres(seed, width, height, spacing, out _);

    public static float[] Metres(bool[] seed, int width, int height, double spacing, out int[] nearest)
    {
        if (seed.Length != width * height) throw new ArgumentException($"expected {width * height} points, got {seed.Length}", nameof(seed));
        double inf = 4.0 * (width + height) * (double)(width + height);
        var g = new double[seed.Length];
        var rows = new int[seed.Length];
        for (int k = 0; k < g.Length; k++) g[k] = seed[k] ? 0 : inf;

        Parallel.For(0, width, x =>
        {
            var f = new double[height];
            for (int y = 0; y < height; y++) f[y] = g[(long)y * width + x];
            var d = Squared(f, out var at);
            for (int y = 0; y < height; y++) (g[(long)y * width + x], rows[(long)y * width + x]) = (d[y], at[y]);
        });
        var near = new int[seed.Length];
        Parallel.For(0, height, y =>
        {
            var f = new double[width];
            Array.Copy(g, (long)y * width, f, 0, width);
            var d = Squared(f, out var at);
            Array.Copy(d, 0, g, (long)y * width, width);
            for (int x = 0; x < width; x++)
                near[y * width + x] = d[x] >= inf ? -1 : rows[y * width + at[x]] * width + at[x];
        });
        nearest = near;

        var metres = new float[g.Length];
        for (int k = 0; k < g.Length; k++) metres[k] = g[k] >= inf ? float.PositiveInfinity : (float)(Math.Sqrt(g[k]) * spacing);
        return metres;
    }

    private static double[] Squared(double[] f, out int[] at)
    {
        int n = f.Length;
        var d = new double[n];
        at = new int[n];
        var v = new int[n];
        var z = new double[n + 1];
        int k = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double s = Meet(f, q, v[k]);
            while (s <= z[k]) s = Meet(f, q, v[--k]);
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            d[q] = (double)(q - v[k]) * (q - v[k]) + f[v[k]];
            at[q] = v[k];
        }
        return d;
    }

    private static double Meet(double[] f, int q, int p) => (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);
}
