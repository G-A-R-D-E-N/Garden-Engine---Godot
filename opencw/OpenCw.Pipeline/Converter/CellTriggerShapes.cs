using System;
using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Services;

public static class CellTriggerShapes
{
    private const int EllipsoidRings = 6;
    private const int EllipsoidSegments = 12;

    public static (string Type, string Body) TriggerShape(string? primitiveType, double x, double y, double z)
    {
        static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        switch (primitiveType)
        {
            case "Sphere":
                return ("SphereShape3D", $"radius = {F(Math.Max(x, Math.Max(y, z)) / 2)}\n");
            case "Ellipsoid" when x > 0 && y > 0 && z > 0:
                var points = new StringBuilder();
                void Point(double px, double py, double pz)
                {
                    if (points.Length > 0) points.Append(", ");
                    points.Append(F(px)).Append(", ").Append(F(py)).Append(", ").Append(F(pz));
                }
                Point(0, y / 2, 0);
                Point(0, -y / 2, 0);
                for (var ring = 1; ring < EllipsoidRings; ring++)
                {
                    var polar = Math.PI * ring / EllipsoidRings;
                    for (var segment = 0; segment < EllipsoidSegments; segment++)
                    {
                        var azimuth = 2 * Math.PI * segment / EllipsoidSegments;
                        Point(x / 2 * Math.Sin(polar) * Math.Cos(azimuth), y / 2 * Math.Cos(polar), z / 2 * Math.Sin(polar) * Math.Sin(azimuth));
                    }
                }
                return ("ConvexPolygonShape3D", $"points = PackedVector3Array({points})\n");
            default:
                return ("BoxShape3D", $"size = Vector3({F(x)}, {F(y)}, {F(z)})\n");
        }
    }
}
