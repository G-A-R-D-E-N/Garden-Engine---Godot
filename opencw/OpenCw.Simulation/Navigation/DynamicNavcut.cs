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

    public static bool IsMovingPlatformSignature(string? signature) => string.Equals(signature, "MSTT", StringComparison.OrdinalIgnoreCase);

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
        if (!footprint.Blocks)
        {
            Remove(footprint.RefKey);
            return;
        }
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
        if (cut.IntersectsSegment(a, b) || cut.IntersectsSegment(b, c) || cut.IntersectsSegment(c, a)) return true;
        return TrianglePlaneOverlapsCutY(cut, a, b, c);
    }

    private static bool TrianglePlaneOverlapsCutY(NavAabb cut, NavPoint3 a, NavPoint3 b, NavPoint3 c)
    {
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        AccumulateVertexInCutXz(cut, a, ref minY, ref maxY);
        AccumulateVertexInCutXz(cut, b, ref minY, ref maxY);
        AccumulateVertexInCutXz(cut, c, ref minY, ref maxY);
        AccumulateCornerOnTriangle(a, b, c, cut.MinX, cut.MinZ, ref minY, ref maxY);
        AccumulateCornerOnTriangle(a, b, c, cut.MaxX, cut.MinZ, ref minY, ref maxY);
        AccumulateCornerOnTriangle(a, b, c, cut.MaxX, cut.MaxZ, ref minY, ref maxY);
        AccumulateCornerOnTriangle(a, b, c, cut.MinX, cut.MaxZ, ref minY, ref maxY);
        AccumulateEdgeCutXz(cut, a, b, ref minY, ref maxY);
        AccumulateEdgeCutXz(cut, b, c, ref minY, ref maxY);
        AccumulateEdgeCutXz(cut, c, a, ref minY, ref maxY);
        return minY <= maxY && maxY >= cut.MinY && minY <= cut.MaxY;
    }

    private static void AccumulateVertexInCutXz(NavAabb cut, NavPoint3 p, ref float minY, ref float maxY)
    {
        if (!cut.ContainsXz(p.X, p.Z)) return;
        if (p.Y < minY) minY = p.Y;
        if (p.Y > maxY) maxY = p.Y;
    }

    private static void AccumulateCornerOnTriangle(NavPoint3 a, NavPoint3 b, NavPoint3 c, float x, float z, ref float minY, ref float maxY)
    {
        if (!TryTrianglePlaneY(a, b, c, x, z, out float y)) return;
        if (y < minY) minY = y;
        if (y > maxY) maxY = y;
    }

    private static void AccumulateEdgeCutXz(NavAabb cut, NavPoint3 p, NavPoint3 q, ref float minY, ref float maxY)
    {
        float dx = q.X - p.X;
        float dz = q.Z - p.Z;
        if (MathF.Abs(dx) > 1e-6f)
        {
            SampleEdgeAtT(p, q, (cut.MinX - p.X) / dx, cut, useZ: true, ref minY, ref maxY);
            SampleEdgeAtT(p, q, (cut.MaxX - p.X) / dx, cut, useZ: true, ref minY, ref maxY);
        }
        if (MathF.Abs(dz) > 1e-6f)
        {
            SampleEdgeAtT(p, q, (cut.MinZ - p.Z) / dz, cut, useZ: false, ref minY, ref maxY);
            SampleEdgeAtT(p, q, (cut.MaxZ - p.Z) / dz, cut, useZ: false, ref minY, ref maxY);
        }
    }

    private static void SampleEdgeAtT(NavPoint3 p, NavPoint3 q, float t, NavAabb cut, bool useZ, ref float minY, ref float maxY)
    {
        if (t < 0f || t > 1f) return;
        float other = useZ ? p.Z + (q.Z - p.Z) * t : p.X + (q.X - p.X) * t;
        float minOther = useZ ? cut.MinZ : cut.MinX;
        float maxOther = useZ ? cut.MaxZ : cut.MaxX;
        if (other < minOther - 1e-4f || other > maxOther + 1e-4f) return;
        float y = p.Y + (q.Y - p.Y) * t;
        if (y < minY) minY = y;
        if (y > maxY) maxY = y;
    }

    private static bool EdgeIntersects(NavAabb cut, NavmeshData mesh, int triangle, int edge)
    {
        int first = edge;
        int second = edge == 2 ? 0 : edge + 1;
        if (!TryVertex(mesh, triangle, first, out var a)) return false;
        if (!TryVertex(mesh, triangle, second, out var b)) return false;
        return cut.IntersectsSegment(a, b);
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

    private static bool TryTrianglePlaneY(NavPoint3 a, NavPoint3 b, NavPoint3 c, float x, float z, out float y)
    {
        y = 0f;
        float denom = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
        if (MathF.Abs(denom) < 1e-6f) return false;
        float w1 = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / denom;
        float w2 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / denom;
        float w3 = 1f - w1 - w2;
        if (w1 < -1e-4f || w2 < -1e-4f || w3 < -1e-4f) return false;
        y = w1 * a.Y + w2 * b.Y + w3 * c.Y;
        return true;
    }

    private static bool IsFinite(NavPoint3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}

/// <summary>Dynamic moving-platform / elevator state tracked for MSTT actors riding and link updates.</summary>
public readonly record struct MovingPlatformState(
    string RefKey,
    NavAabb WorldBounds,
    float DeltaX,
    float DeltaY,
    float DeltaZ,
    bool Moving);

/// <summary>Tracks active MSTT moving platforms and computes actor displacement deltas when riding them.</summary>
public sealed class MovingPlatformRegistry
{
    private readonly Dictionary<string, MovingPlatformState> _platforms = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _platforms.Count;

    public void Update(string refKey, NavAabb worldBounds, float deltaX, float deltaY, float deltaZ)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        bool moving = MathF.Abs(deltaX) > 1e-4f || MathF.Abs(deltaY) > 1e-4f || MathF.Abs(deltaZ) > 1e-4f;
        _platforms[refKey] = new MovingPlatformState(refKey, worldBounds, deltaX, deltaY, deltaZ, moving);
    }

    public bool Remove(string refKey) => !string.IsNullOrWhiteSpace(refKey) && _platforms.Remove(refKey);

    public void Clear() => _platforms.Clear();

    public bool TryFindSupportingPlatform(float actorX, float actorY, float actorZ, out MovingPlatformState platform, float surfaceToleranceMeters = 0.45f)
    {
        platform = default;
        float tol = Math.Max(0.05f, surfaceToleranceMeters);
        foreach (var candidate in _platforms.Values)
        {
            var b = candidate.WorldBounds;
            if (actorX < b.MinX || actorX > b.MaxX || actorZ < b.MinZ || actorZ > b.MaxZ) continue;
            if (actorY >= b.MaxY - tol && actorY <= b.MaxY + tol)
            {
                platform = candidate;
                return true;
            }
        }
        return false;
    }

    public bool TryApplyRideDelta(ref float actorX, ref float actorY, ref float actorZ, out string? platformRefKey)
    {
        platformRefKey = null;
        if (!TryFindSupportingPlatform(actorX, actorY, actorZ, out var platform) || !platform.Moving)
            return false;
        actorX += platform.DeltaX;
        actorY += platform.DeltaY;
        actorZ += platform.DeltaZ;
        platformRefKey = platform.RefKey;
        return true;
    }
}
