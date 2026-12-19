using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public static class NavGeometryHarvest
{
    public const int DefaultRadialSegments = 8;

    public static NavPoint3[] FilterFiniteTriangles(ReadOnlySpan<NavPoint3> faces)
    {
        int usable = faces.Length - (faces.Length % 3);
        if (usable < 3)
            return Array.Empty<NavPoint3>();

        var valid = new List<NavPoint3>(usable);
        for (int i = 0; i < usable; i += 3)
        {
            var a = faces[i];
            var b = faces[i + 1];
            var c = faces[i + 2];
            if (!IsFinitePoint(a) || !IsFinitePoint(b) || !IsFinitePoint(c))
                continue;
            if (a == b || b == c || c == a)
                continue;
            valid.Add(a);
            valid.Add(b);
            valid.Add(c);
        }
        return valid.Count == 0 ? Array.Empty<NavPoint3>() : valid.ToArray();
    }

    private static bool IsFinitePoint(NavPoint3 p) =>
        float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    public static NavPoint3[] BuildCylinderFaces(float radius, float height, int segments = DefaultRadialSegments)
    {
        if (!float.IsFinite(radius) || !float.IsFinite(height) || radius <= 0f || height <= 0f)
            return Array.Empty<NavPoint3>();
        int n = Math.Clamp(segments, 4, 24);
        float halfH = height * 0.5f;
        var topCenter = new NavPoint3(0f, halfH, 0f);
        var botCenter = new NavPoint3(0f, -halfH, 0f);
        var ringTop = new NavPoint3[n];
        var ringBot = new NavPoint3[n];
        for (int i = 0; i < n; i++)
        {
            float angle = (2f * MathF.PI * i) / n;
            float x = MathF.Cos(angle) * radius;
            float z = MathF.Sin(angle) * radius;
            ringTop[i] = new NavPoint3(x, halfH, z);
            ringBot[i] = new NavPoint3(x, -halfH, z);
        }

        var tris = new NavPoint3[n * 12];
        int k = 0;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            tris[k++] = topCenter;
            tris[k++] = ringTop[i];
            tris[k++] = ringTop[next];

            tris[k++] = botCenter;
            tris[k++] = ringBot[next];
            tris[k++] = ringBot[i];

            tris[k++] = ringBot[i];
            tris[k++] = ringTop[next];
            tris[k++] = ringTop[i];

            tris[k++] = ringBot[i];
            tris[k++] = ringBot[next];
            tris[k++] = ringTop[next];
        }
        return tris;
    }

    public static NavPoint3[] BuildCapsuleFaces(float radius, float height, int segments = DefaultRadialSegments)
    {
        if (!float.IsFinite(radius) || !float.IsFinite(height) || radius <= 0f || height <= 0f)
            return Array.Empty<NavPoint3>();
        float clampedHeight = MathF.Max(height, radius * 2f);
        return BuildCylinderFaces(radius, clampedHeight, segments);
    }

    public static NavPoint3[] BuildSphereFaces(float radius, int segments = DefaultRadialSegments)
    {
        if (!float.IsFinite(radius) || radius <= 0f)
            return Array.Empty<NavPoint3>();
        int n = Math.Clamp(segments, 4, 24);
        var north = new NavPoint3(0f, radius, 0f);
        var south = new NavPoint3(0f, -radius, 0f);
        var equator = new NavPoint3[n];
        for (int i = 0; i < n; i++)
        {
            float angle = (2f * MathF.PI * i) / n;
            equator[i] = new NavPoint3(MathF.Cos(angle) * radius, 0f, MathF.Sin(angle) * radius);
        }

        var tris = new NavPoint3[n * 6];
        int k = 0;
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            tris[k++] = north;
            tris[k++] = equator[i];
            tris[k++] = equator[next];

            tris[k++] = south;
            tris[k++] = equator[next];
            tris[k++] = equator[i];
        }
        return tris;
    }

    public static NavPoint3[] BuildHeightMapFaces(int width, int depth, ReadOnlySpan<float> mapData)
    {
        if (width < 2 || depth < 2 || (long)width * depth > mapData.Length)
            return Array.Empty<NavPoint3>();
        var list = new List<NavPoint3>((width - 1) * (depth - 1) * 6);
        float halfW = (width - 1) * 0.5f;
        float halfD = (depth - 1) * 0.5f;
        for (int z = 0; z < depth - 1; z++)
        {
            int row0 = z * width;
            int row1 = (z + 1) * width;
            for (int x = 0; x < width - 1; x++)
            {
                float h00 = mapData[row0 + x];
                float h10 = mapData[row0 + x + 1];
                float h01 = mapData[row1 + x];
                float h11 = mapData[row1 + x + 1];
                if (!float.IsFinite(h00) || !float.IsFinite(h10) || !float.IsFinite(h01) || !float.IsFinite(h11))
                    continue;
                var p00 = new NavPoint3(x - halfW, h00, z - halfD);
                var p10 = new NavPoint3(x + 1 - halfW, h10, z - halfD);
                var p01 = new NavPoint3(x - halfW, h01, z + 1 - halfD);
                var p11 = new NavPoint3(x + 1 - halfW, h11, z + 1 - halfD);
                list.Add(p00);
                list.Add(p10);
                list.Add(p11);
                list.Add(p00);
                list.Add(p11);
                list.Add(p01);
            }
        }
        return list.ToArray();
    }

    public static NavPoint3[] BuildHeightMapFaces(int width, int depth, ReadOnlySpan<double> mapData)
    {
        if (width < 2 || depth < 2 || (long)width * depth > mapData.Length)
            return Array.Empty<NavPoint3>();
        var list = new List<NavPoint3>((width - 1) * (depth - 1) * 6);
        float halfW = (width - 1) * 0.5f;
        float halfD = (depth - 1) * 0.5f;
        for (int z = 0; z < depth - 1; z++)
        {
            int row0 = z * width;
            int row1 = (z + 1) * width;
            for (int x = 0; x < width - 1; x++)
            {
                float h00 = (float)mapData[row0 + x];
                float h10 = (float)mapData[row0 + x + 1];
                float h01 = (float)mapData[row1 + x];
                float h11 = (float)mapData[row1 + x + 1];
                if (!float.IsFinite(h00) || !float.IsFinite(h10) || !float.IsFinite(h01) || !float.IsFinite(h11))
                    continue;
                var p00 = new NavPoint3(x - halfW, h00, z - halfD);
                var p10 = new NavPoint3(x + 1 - halfW, h10, z - halfD);
                var p01 = new NavPoint3(x - halfW, h01, z + 1 - halfD);
                var p11 = new NavPoint3(x + 1 - halfW, h11, z + 1 - halfD);
                list.Add(p00);
                list.Add(p10);
                list.Add(p11);
                list.Add(p00);
                list.Add(p11);
                list.Add(p01);
            }
        }
        return list.ToArray();
    }

    public static bool IsStructuralBuild(NavAabb worldBounds)
    {
        if (NavEditClassifier.Classify(NavEditKind.ObstacleAdded, worldBounds) == NavUpdateMode.TileRebake)
            return true;
        float maxSpan = MathF.Max(worldBounds.SizeX, worldBounds.SizeZ);
        return worldBounds.SizeY >= 2.2f && maxSpan >= 2.0f;
    }

    public static bool IntersectsXz(NavAabb worldShapeBounds, NavAabb target) =>
        worldShapeBounds.MaxX >= target.MinX
        && worldShapeBounds.MinX <= target.MaxX
        && worldShapeBounds.MaxZ >= target.MinZ
        && worldShapeBounds.MinZ <= target.MaxZ;
}
