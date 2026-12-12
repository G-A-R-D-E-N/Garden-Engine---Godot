using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Navigation;

public static class NavcutRecords
{
    private static readonly Dictionary<string, bool> Signatures = new(StringComparer.Ordinal)
    {
        ["STAT"] = true,
        ["FURN"] = true,
        ["CONT"] = true,
        ["ACTI"] = true,
    };

    public static bool IsNavcutSignature(string? signature) => signature is not null && Signatures.ContainsKey(signature);

    public static bool TryReadLocalBounds(IRecordReader reader, string baseKey, out NavAabb bounds)
    {
        bounds = default;
        if (string.IsNullOrWhiteSpace(baseKey)) return false;
        if (!IsNavcutSignature(reader.Signature(baseKey))) return false;
        if (!TryReadFo4Bounds(reader, baseKey, out var fo4)) return false;
        bounds = FromFo4Obnd(fo4);
        return true;
    }

    public static NavAabb FromFo4Obnd(NavAabb fo4)
    {
        float scale = WorldScale.Fo4ToGodot;
        float minX = fo4.MinX * scale;
        float minY = fo4.MinZ * scale;
        float minZ = -fo4.MaxY * scale;
        float maxX = fo4.MaxX * scale;
        float maxY = fo4.MaxZ * scale;
        float maxZ = -fo4.MinY * scale;
        return new NavAabb(minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static bool TryReadFo4Bounds(IRecordReader reader, string baseKey, out NavAabb bounds)
    {
        bounds = default;
        var raw = reader.List(baseKey, "OBND");
        if (raw is not { Count: >= 6 } || ClutterBounds.FromScalarList(raw).IsEmpty) return false;
        if (!ClutterBounds.TryNumber(raw[0], out var minX)
            || !ClutterBounds.TryNumber(raw[1], out var minY)
            || !ClutterBounds.TryNumber(raw[2], out var minZ)
            || !ClutterBounds.TryNumber(raw[3], out var maxX)
            || !ClutterBounds.TryNumber(raw[4], out var maxY)
            || !ClutterBounds.TryNumber(raw[5], out var maxZ)) return false;
        bounds = new NavAabb(
            (float)Math.Min(minX, maxX),
            (float)Math.Min(minY, maxY),
            (float)Math.Min(minZ, maxZ),
            (float)Math.Max(minX, maxX),
            (float)Math.Max(minY, maxY),
            (float)Math.Max(minZ, maxZ));
        return true;
    }
}

public readonly record struct NavcutFootprint(string RefKey, string CellKey, NavAabb Bounds, float YawRadians, bool Blocks)
{
    public static NavcutFootprint WorldFromLocal(string refKey, string cellKey, NavAabb local, float posX, float posY, float posZ, float yawRadians)
    {
        var cos = MathF.Cos(yawRadians);
        var sin = MathF.Sin(yawRadians);
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float minZ = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;
        float maxZ = float.MinValue;
        for (int ix = 0; ix < 2; ix++)
        {
            for (int iy = 0; iy < 2; iy++)
            {
                for (int iz = 0; iz < 2; iz++)
                {
                    float lx = ix == 0 ? local.MinX : local.MaxX;
                    float ly = iy == 0 ? local.MinY : local.MaxY;
                    float lz = iz == 0 ? local.MinZ : local.MaxZ;
                    float wx = posX + lx * cos + lz * sin;
                    float wz = posZ - lx * sin + lz * cos;
                    float wy = posY + ly;
                    if (wx < minX) minX = wx;
                    if (wy < minY) minY = wy;
                    if (wz < minZ) minZ = wz;
                    if (wx > maxX) maxX = wx;
                    if (wy > maxY) maxY = wy;
                    if (wz > maxZ) maxZ = wz;
                }
            }
        }
        var bounds = new NavAabb(minX, minY, minZ, maxX, maxY, maxZ);
        return new NavcutFootprint(refKey, cellKey, bounds, yawRadians, true);
    }

    public NavcutFootprint WithBounds(NavAabb worldBounds) => this with { Bounds = worldBounds };

    public NavcutFootprint WithYaw(float yawRadians) => this with { YawRadians = yawRadians, Blocks = true };
}

public sealed class DynamicNavcutRegistry
{
    private readonly Dictionary<string, NavcutFootprint> _byRef = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _byRef.Count;

    public long Revision { get; private set; }

    public void Register(NavcutFootprint footprint)
    {
        if (string.IsNullOrWhiteSpace(footprint.RefKey)) return;
        if (!footprint.Blocks) return;
        if (!IsFinite(footprint.Bounds)) return;
        _byRef[footprint.RefKey] = footprint;
        Revision++;
    }

    public bool Move(string refKey, NavAabb worldBounds, float yawRadians)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (!IsFinite(worldBounds)) return false;
        if (!_byRef.TryGetValue(refKey, out var existing)) return false;
        _byRef[refKey] = existing.WithBounds(worldBounds).WithYaw(yawRadians);
        Revision++;
        return true;
    }

    public bool Remove(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (!_byRef.Remove(refKey)) return false;
        Revision++;
        return true;
    }

    public bool TryGet(string refKey, out NavcutFootprint footprint)
    {
        footprint = default;
        if (refKey is null) return false;
        return _byRef.TryGetValue(refKey, out footprint);
    }

    public IReadOnlyList<NavcutFootprint> InCell(string cellKey)
    {
        var list = new List<NavcutFootprint>();
        foreach (var item in _byRef.Values)
            if (string.Equals(item.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) list.Add(item);
        return list;
    }

    public IReadOnlyList<NavcutFootprint> Overlapping(NavAabb query)
    {
        var list = new List<NavcutFootprint>();
        if (!IsFinite(query)) return list;
        foreach (var item in _byRef.Values)
            if (item.Blocks && item.Bounds.Intersects(query)) list.Add(item);
        return list;
    }

    public int RemoveCell(string cellKey)
    {
        var removed = new List<string>();
        foreach (var kvp in _byRef)
            if (string.Equals(kvp.Value.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) removed.Add(kvp.Key);
        foreach (var key in removed) _byRef.Remove(key);
        if (removed.Count > 0) Revision++;
        return removed.Count;
    }

    public void Clear()
    {
        if (_byRef.Count == 0) return;
        _byRef.Clear();
        Revision++;
    }

    private static bool IsFinite(NavAabb b) =>
        float.IsFinite(b.MinX) && float.IsFinite(b.MinY) && float.IsFinite(b.MinZ)
        && float.IsFinite(b.MaxX) && float.IsFinite(b.MaxY) && float.IsFinite(b.MaxZ)
        && b.MaxX >= b.MinX && b.MaxY >= b.MinY && b.MaxZ >= b.MinZ;
}

public static class NavcutBlocking
{
    public static bool IsBlocked(NavmeshData mesh, int triangle, DynamicNavcutRegistry registry, string cellKey)
    {
        if (mesh is null || registry is null || triangle < 0) return false;
        if (!TryTriangleBounds(mesh, triangle, out var bounds)) return false;
        foreach (var cut in registry.Overlapping(bounds))
        {
            if (!string.Equals(cut.CellKey, cellKey, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(cellKey)) continue;
            if (TriangleIntersects(cut.Bounds, mesh, triangle)) return true;
        }
        return false;
    }

    public static bool IsEdgeBlocked(NavmeshData mesh, int triangle, int edge, DynamicNavcutRegistry registry, string cellKey)
    {
        if (mesh is null || registry is null || triangle < 0 || edge < 0 || edge > 2) return false;
        if (!TryTriangleBounds(mesh, triangle, out var bounds)) return false;
        foreach (var cut in registry.Overlapping(bounds))
        {
            if (!string.Equals(cut.CellKey, cellKey, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(cellKey)) continue;
            if (EdgeIntersects(cut.Bounds, mesh, triangle, edge)) return true;
        }
        return false;
    }

    public static IReadOnlyList<int> BlockedTriangles(NavmeshData mesh, DynamicNavcutRegistry registry, string cellKey)
    {
        var blocked = new List<int>();
        if (mesh is null || registry is null) return blocked;
        int count = mesh.Triangles.Length / 3;
        for (int t = 0; t < count; t++)
            if (IsBlocked(mesh, t, registry, cellKey)) blocked.Add(t);
        return blocked;
    }

    public static bool SegmentBlocked(NavPoint3 from, NavPoint3 to, DynamicNavcutRegistry registry, string cellKey, bool ignoreContainingStart = false)
    {
        if (registry is null) return false;
        if (!IsFinite(from) || !IsFinite(to)) return false;
        var bounds = NavAabb.FromPoints(from.X, from.Y, from.Z, to.X, to.Y, to.Z);
        foreach (var cut in registry.Overlapping(bounds))
        {
            if (!string.Equals(cut.CellKey, cellKey, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(cellKey)) continue;
            if (ignoreContainingStart && ContainsXZ(cut.Bounds, from)) continue;
            if (cut.Bounds.IntersectsSegment(from, to)) return true;
        }
        return false;
    }

    private static bool TriangleIntersects(NavAabb cut, NavmeshData mesh, int triangle)
    {
        if (!TryVertex(mesh, triangle, 0, out var a)) return false;
        if (!TryVertex(mesh, triangle, 1, out var b)) return false;
        if (!TryVertex(mesh, triangle, 2, out var c)) return false;
        if (MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) < cut.MinY || MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > cut.MaxY) return false;
        if (ContainsXZ(cut, a) || ContainsXZ(cut, b) || ContainsXZ(cut, c)) return true;
        if (cut.ContainsXz(cut.CenterX, cut.CenterZ) && TriangleContainsXZ(a, b, c, cut.CenterX, cut.CenterZ)) return true;
        if (SegmentIntersectsXZ(a, b, cut) || SegmentIntersectsXZ(b, c, cut) || SegmentIntersectsXZ(c, a, cut)) return true;
        return EdgesCrossXZ(a, b, c, cut) || EdgesCrossXZ(b, c, a, cut) || EdgesCrossXZ(c, a, b, cut);
    }

    private static bool EdgeIntersects(NavAabb cut, NavmeshData mesh, int triangle, int edge)
    {
        int first = edge;
        int second = edge == 2 ? 0 : edge + 1;
        if (!TryVertex(mesh, triangle, first, out var a)) return false;
        if (!TryVertex(mesh, triangle, second, out var b)) return false;
        return SegmentIntersectsXZ(a, b, cut);
    }

    private static bool TryTriangleBounds(NavmeshData mesh, int triangle, out NavAabb bounds)
    {
        bounds = default;
        if (mesh.Vertices.Length == 0 || mesh.Triangles.Length < (triangle + 1) * 3) return false;
        if (!TryVertex(mesh, triangle, 0, out var a)) return false;
        if (!TryVertex(mesh, triangle, 1, out var b)) return false;
        if (!TryVertex(mesh, triangle, 2, out var c)) return false;
        float minX = MathF.Min(a.X, MathF.Min(b.X, c.X));
        float minY = MathF.Min(a.Y, MathF.Min(b.Y, c.Y));
        float minZ = MathF.Min(a.Z, MathF.Min(b.Z, c.Z));
        float maxX = MathF.Max(a.X, MathF.Max(b.X, c.X));
        float maxY = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
        float maxZ = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
        bounds = new NavAabb(minX, minY, minZ, maxX, maxY, maxZ);
        return true;
    }

    private static bool TryVertex(NavmeshData mesh, int triangle, int corner, out NavPoint3 point)
    {
        point = default;
        int vertexIndex = triangle * 3 + corner;
        if (vertexIndex < 0 || vertexIndex >= mesh.Triangles.Length) return false;
        int v = mesh.Triangles[vertexIndex];
        if (v < 0 || v * 3 + 2 >= mesh.Vertices.Length) return false;
        point = new NavPoint3(mesh.Vertices[v * 3], mesh.Vertices[v * 3 + 1], mesh.Vertices[v * 3 + 2]);
        return IsFinite(point);
    }

    private static bool ContainsXZ(NavAabb cut, NavPoint3 p) => cut.ContainsXz(p.X, p.Z) && p.Y >= cut.MinY && p.Y <= cut.MaxY;

    private static bool SegmentIntersectsXZ(NavPoint3 a, NavPoint3 b, NavAabb cut)
    {
        if (ContainsXZ(cut, a) || ContainsXZ(cut, b)) return true;
        if (!RangesOverlap(a.X, b.X, cut.MinX, cut.MaxX)) return false;
        if (!RangesOverlap(a.Z, b.Z, cut.MinZ, cut.MaxZ)) return false;
        if (!RangesOverlap(a.Y, b.Y, cut.MinY, cut.MaxY)) return false;
        if (SegmentCrossesBoxXZ(a, b, cut.MinX, cut.MinZ, cut.MaxX, cut.MinZ)) return true;
        if (SegmentCrossesBoxXZ(a, b, cut.MaxX, cut.MinZ, cut.MaxX, cut.MaxZ)) return true;
        if (SegmentCrossesBoxXZ(a, b, cut.MaxX, cut.MaxZ, cut.MinX, cut.MaxZ)) return true;
        return SegmentCrossesBoxXZ(a, b, cut.MinX, cut.MaxZ, cut.MinX, cut.MinZ);
    }

    private static bool EdgesCrossXZ(NavPoint3 a, NavPoint3 b, NavPoint3 c, NavAabb cut)
    {
        var corners = new[]
        {
            new NavPoint3(cut.MinX, cut.MinY, cut.MinZ),
            new NavPoint3(cut.MaxX, cut.MinY, cut.MinZ),
            new NavPoint3(cut.MaxX, cut.MinY, cut.MaxZ),
            new NavPoint3(cut.MinX, cut.MinY, cut.MaxZ),
        };
        bool ab = RangesOverlap(a.Y, b.Y, cut.MinY, cut.MaxY);
        bool bc = RangesOverlap(b.Y, c.Y, cut.MinY, cut.MaxY);
        bool ca = RangesOverlap(c.Y, a.Y, cut.MinY, cut.MaxY);
        for (int i = 0; i < corners.Length; i++)
        {
            var p = corners[i];
            var q = corners[(i + 1) % corners.Length];
            if (ab && SegmentsCrossXZ(a, b, p, q)) return true;
            if (bc && SegmentsCrossXZ(b, c, p, q)) return true;
            if (ca && SegmentsCrossXZ(c, a, p, q)) return true;
        }
        return false;
    }

    private static bool SegmentCrossesBoxXZ(NavPoint3 a, NavPoint3 b, float x1, float z1, float x2, float z2)
    {
        var p = new NavPoint3(x1, 0f, z1);
        var q = new NavPoint3(x2, 0f, z2);
        return SegmentsCrossXZ(a, b, p, q);
    }

    private static bool SegmentsCrossXZ(NavPoint3 a, NavPoint3 b, NavPoint3 c, NavPoint3 d)
    {
        float d1 = CrossXZ(c, d, a);
        float d2 = CrossXZ(c, d, b);
        float d3 = CrossXZ(a, b, c);
        float d4 = CrossXZ(a, b, d);
        if (((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f))) return true;
        if (MathF.Abs(d1) < 1e-6f && OnSegmentXZ(c, d, a)) return true;
        if (MathF.Abs(d2) < 1e-6f && OnSegmentXZ(c, d, b)) return true;
        if (MathF.Abs(d3) < 1e-6f && OnSegmentXZ(a, b, c)) return true;
        return MathF.Abs(d4) < 1e-6f && OnSegmentXZ(a, b, d);
    }

    private static float CrossXZ(NavPoint3 a, NavPoint3 b, NavPoint3 p) => (b.X - a.X) * (p.Z - a.Z) - (b.Z - a.Z) * (p.X - a.X);

    private static bool OnSegmentXZ(NavPoint3 a, NavPoint3 b, NavPoint3 p)
    {
        return p.X >= MathF.Min(a.X, b.X) - 1e-6f && p.X <= MathF.Max(a.X, b.X) + 1e-6f
            && p.Z >= MathF.Min(a.Z, b.Z) - 1e-6f && p.Z <= MathF.Max(a.Z, b.Z) + 1e-6f;
    }

    private static bool TriangleContainsXZ(NavPoint3 a, NavPoint3 b, NavPoint3 c, float x, float z)
    {
        var p = new NavPoint3(x, 0f, z);
        float d1 = CrossXZ(a, b, p);
        float d2 = CrossXZ(b, c, p);
        float d3 = CrossXZ(c, a, p);
        bool neg = d1 < -1e-6f || d2 < -1e-6f || d3 < -1e-6f;
        bool pos = d1 > 1e-6f || d2 > 1e-6f || d3 > 1e-6f;
        return !(neg && pos);
    }

    private static bool RangesOverlap(float a, float b, float min, float max) => MathF.Max(MathF.Min(a, b), min) <= MathF.Min(MathF.Max(a, b), max);

    private static bool IsFinite(NavPoint3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}
