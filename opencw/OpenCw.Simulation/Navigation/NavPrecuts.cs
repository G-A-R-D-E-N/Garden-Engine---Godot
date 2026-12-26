using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Vector3 = System.Numerics.Vector3;

namespace OpenCommonwealth.Services.Navigation;

public readonly record struct NavPrecut(string Reference, int[] Triangles);

public sealed record NavPrecutMesh(string Navmesh, Vector3[] Corners, IReadOnlyList<NavPrecut> Cuts)
{
    public ReadOnlySpan<Vector3> Triangle(int index) => Corners.AsSpan(index * 3, 3);
}

public static class NavPrecuts
{
    public const float CornerTolerance = 0.05f;

    public static HashSet<string> WorkshopBases(IRecordReader reader)
    {
        var bases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(reader.Winners("COBJ")
            .Select(recipe => RecordRows.Link(reader, recipe, RecordRows.RecipeCreatedPath)).OfType<string>());
        while (pending.TryPop(out var form))
        {
            if (!bases.Add(form) || reader.Signature(form) != "FLST") continue;
            foreach (var member in reader.FormLinks(form, "LNAM"))
                if (RecordRows.Format(member) is { } listed) pending.Push(listed);
        }
        return bases;
    }

    public static bool Qualifies(IRecordReader reader, IReadOnlySet<string> bases, string reference) =>
        reader.Signature(reference) == "REFR" && reader.PlacedBase(reference) is { } placed && bases.Contains(placed);

    public static NavPrecutMesh? Mesh(string navmesh, NavmeshGeometry geometry, Func<FormKey, bool> cutting)
    {
        var cuts = new List<NavPrecut>();
        foreach (var precut in geometry.Precut ?? [])
        {
            var triangles = precut.Triangles.Select(triangle => (int)triangle).Where(triangle => triangle < geometry.Triangles.Count).ToArray();
            if (precut.Reference is { } reference && triangles.Length > 0 && cutting(reference))
                cuts.Add(new NavPrecut(RecordKey.Format(reference), triangles));
        }
        if (cuts.Count == 0) return null;
        var corners = geometry.Triangles.SelectMany(triangle => triangle.Vertices.Take(3))
            .Select(vertex => vertex < geometry.Vertices.Count ? Point(geometry.Vertices[vertex]) : new Vector3(float.NaN)).ToArray();
        return new NavPrecutMesh(navmesh, corners, cuts);
    }

    public static IEnumerable<int> Disabled(NavPrecutMesh mesh, Func<string, bool> present) =>
        mesh.Cuts.Where(cut => present(cut.Reference)).SelectMany(cut => cut.Triangles).Distinct();

    public static bool SameTriangle(ReadOnlySpan<Vector3> triangle, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 p = triangle[0], q = triangle[1], r = triangle[2];
        static bool At(Vector3 corner, Vector3 point) => Vector3.DistanceSquared(corner, point) <= CornerTolerance * CornerTolerance;
        return At(p, a) && (At(q, b) && At(r, c) || At(q, c) && At(r, b))
            || At(p, b) && (At(q, a) && At(r, c) || At(q, c) && At(r, a))
            || At(p, c) && (At(q, a) && At(r, b) || At(q, b) && At(r, a));
    }

    public static bool Covers(ReadOnlySpan<Vector3> triangle, Vector3 point)
    {
        Vector3 a = triangle[0], b = triangle[1], c = triangle[2];
        float area = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        if (MathF.Abs(area) < 1e-6f) return false;
        float u = ((b.Z - c.Z) * (point.X - c.X) + (c.X - b.X) * (point.Z - c.Z)) / area;
        float v = ((c.Z - a.Z) * (point.X - c.X) + (a.X - c.X) * (point.Z - c.Z)) / area;
        float w = 1f - u - v;
        return u >= 0f && v >= 0f && w >= 0f
            && MathF.Abs(u * a.Y + v * b.Y + w * c.Y - point.Y) <= NavLinkRules.MaxBidirectionalStepMeters;
    }

    public static NavmeshData Embedded(string form, StaticNavmeshGeometry geometry) => new(form,
        geometry.Vertices.Select(Point).SelectMany(point => new[] { point.X, point.Y, point.Z }).ToArray(),
        geometry.Triangles.SelectMany(triangle => triangle.Vertices.Take(3)).Select(vertex => (int)vertex).ToArray(),
        [],
        TriangleFlags: geometry.Triangles.Select(triangle => triangle.Flags).ToArray());

    private static Vector3 Point(NavmeshVertex vertex) => new Vector3(vertex.X, vertex.Z, -vertex.Y) * WorldScale.Fo4ToGodot;
}
