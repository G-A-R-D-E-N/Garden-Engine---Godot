using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Services.Hkx;

public static class Fo4TangentFrame
{
    private const float SeamPositionScale = 10000f;
    private const float SeamMaxNormalCos = 0.9396926f;

    public static (Vector3 Tangent, float Sign) FromNif(Vector3 normal, Vector3 nifTangent, Vector3? nifBitangent)
    {
        var n = normal.LengthSquared() > 1e-12f ? normal.Normalized() : Vector3.Up;
        var alongU = nifTangent - n * n.Dot(nifTangent);
        if (alongU.LengthSquared() < 1e-12f && nifBitangent is { } fallbackB)
        {
            alongU = n.Cross(fallbackB);
            alongU -= n * n.Dot(alongU);
        }
        if (alongU.LengthSquared() < 1e-12f)
            alongU = MathF.Abs((float)n.Y) < 0.99f ? n.Cross(Vector3.Up) : n.Cross(Vector3.Right);
        var tangent = alongU.Normalized();
        float sign = nifBitangent is { } b && b.LengthSquared() >= 1e-12f && n.Cross(tangent).Dot(b) < 0f ? -1f : 1f;
        return (tangent, sign);
    }

    public static bool AlignTangentsToUvBasis(Vector3[] verts, Vector3[] normals, Vector2[]? uvs, int[] tris, float[]? tangents)
    {
        if (uvs == null || tangents == null || uvs.Length != verts.Length || normals.Length != verts.Length || tangents.Length != verts.Length * 4)
            return false;
        if (!IsTangentBitangentSwapped(verts, normals, uvs, tris, tangents))
            return false;
        SwapTangentAndBitangent(normals, tangents);
        return true;
    }

    public static void WeldMirroredSeamNormals(Vector3[] verts, Vector3[] normals, float[]? tangents)
    {
        if (tangents == null || tangents.Length != verts.Length * 4 || normals.Length != verts.Length) return;
        var buckets = BuildPositionBuckets(verts);
        foreach (var group in buckets.Values)
            if (group.Count >= 2 && HasOppositeSigns(group, tangents))
                WeldGroupNormals(group, normals, tangents);
    }

    private static bool IsTangentBitangentSwapped(Vector3[] verts, Vector3[] normals, Vector2[] uvs, int[] tris, float[] tangents)
    {
        float alignSame = 0f, alignSwapped = 0f;
        int sampled = 0;
        int triCount = tris.Length / 3;
        int step = Math.Max(1, triCount / 512);
        for (int t = 0; t < triCount && sampled < 512; t += step)
        {
            if (!TryTriangleUvBasis(verts, uvs, tris[t * 3], tris[t * 3 + 1], tris[t * 3 + 2], out var dPdu, out var dPdv))
                continue;
            int i0 = tris[t * 3];
            var n = normals[i0].Normalized();
            var uRef = dPdu - n * n.Dot(dPdu);
            if (uRef.LengthSquared() < 1e-10f) continue;
            uRef = uRef.Normalized();
            var vRef = dPdv - n * n.Dot(dPdv);
            vRef -= uRef * uRef.Dot(vRef);
            if (vRef.LengthSquared() < 1e-10f) continue;
            vRef = vRef.Normalized();
            var tv = new Vector3(tangents[i0 * 4], tangents[i0 * 4 + 1], tangents[i0 * 4 + 2]).Normalized();
            var bv = (n.Cross(tv) * tangents[i0 * 4 + 3]).Normalized();
            alignSame += (float)(tv.Dot(uRef) + bv.Dot(vRef));
            alignSwapped += (float)(tv.Dot(vRef) + bv.Dot(uRef));
            sampled++;
        }
        return sampled > 0 && alignSwapped > alignSame + 0.5f * sampled;
    }

    private static bool TryTriangleUvBasis(Vector3[] verts, Vector2[] uvs, int i0, int i1, int i2, out Vector3 dPdu, out Vector3 dPdv)
    {
        dPdu = Vector3.Zero;
        dPdv = Vector3.Zero;
        var dp1 = verts[i1] - verts[i0];
        var dp2 = verts[i2] - verts[i0];
        double du1 = uvs[i1].X - uvs[i0].X, dv1 = uvs[i1].Y - uvs[i0].Y;
        double du2 = uvs[i2].X - uvs[i0].X, dv2 = uvs[i2].Y - uvs[i0].Y;
        double det = du1 * dv2 - du2 * dv1;
        if (Math.Abs(det) < 1e-8) return false;
        double inv = 1.0 / det;
        var u = (dp1 * (float)dv2 - dp2 * (float)dv1) * (float)inv;
        var v = (dp2 * (float)du1 - dp1 * (float)du2) * (float)inv;
        if (u.LengthSquared() < 1e-10f || v.LengthSquared() < 1e-10f) return false;
        dPdu = u.Normalized();
        dPdv = v.Normalized();
        return true;
    }

    private static void SwapTangentAndBitangent(Vector3[] normals, float[] tangents)
    {
        for (int i = 0; i < normals.Length; i++)
        {
            var n = normals[i].Normalized();
            var t = new Vector3(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2]);
            float w = tangents[i * 4 + 3];
            var b = n.Cross(t) * w;
            b -= n * n.Dot(b);
            if (b.LengthSquared() < 1e-12f) continue;
            b = b.Normalized();
            tangents[i * 4] = (float)b.X;
            tangents[i * 4 + 1] = (float)b.Y;
            tangents[i * 4 + 2] = (float)b.Z;
            tangents[i * 4 + 3] = -w;
        }
    }

    private static Dictionary<(int, int, int), List<int>> BuildPositionBuckets(Vector3[] verts)
    {
        var buckets = new Dictionary<(int, int, int), List<int>>(verts.Length);
        for (int i = 0; i < verts.Length; i++)
        {
            var key = (
                (int)MathF.Round((float)verts[i].X * SeamPositionScale),
                (int)MathF.Round((float)verts[i].Y * SeamPositionScale),
                (int)MathF.Round((float)verts[i].Z * SeamPositionScale));
            if (!buckets.TryGetValue(key, out var list))
            {
                list = new List<int>(2);
                buckets[key] = list;
            }
            list.Add(i);
        }
        return buckets;
    }

    private static bool HasOppositeSigns(List<int> group, float[] tangents)
    {
        bool pos = false, neg = false;
        foreach (int i in group)
        {
            if (tangents[i * 4 + 3] < 0f) neg = true;
            else pos = true;
            if (pos && neg) return true;
        }
        return false;
    }

    private static void WeldGroupNormals(List<int> group, Vector3[] normals, float[] tangents)
    {
        var visited = new bool[group.Count];
        for (int a = 0; a < group.Count; a++)
        {
            if (visited[a]) continue;
            int ia = group[a];
            int partner = FindOppositePartner(group, visited, a, normals, tangents);
            if (partner < 0) continue;
            int ip = group[partner];
            var sum = normals[ia] + normals[ip];
            var clusterIndices = new List<int> { a, partner };
            var clusterVerts = new List<int> { ia, ip };
            for (int b = a + 1; b < group.Count; b++)
            {
                if (visited[b] || b == partner) continue;
                int ib = group[b];
                if (!FitsCluster(clusterVerts, normals, normals[ib])) continue;
                clusterIndices.Add(b);
                clusterVerts.Add(ib);
                sum += normals[ib];
            }
            if (sum.LengthSquared() < 1e-12f) continue;
            foreach (int idx in clusterIndices) visited[idx] = true;
            ApplyWeldedNormal(clusterVerts, sum.Normalized(), normals, tangents);
        }
    }

    private static int FindOppositePartner(List<int> group, bool[] visited, int seed, Vector3[] normals, float[] tangents)
    {
        int ia = group[seed];
        var na = normals[ia];
        bool negA = tangents[ia * 4 + 3] < 0f;
        int best = -1;
        double bestDot = SeamMaxNormalCos;
        for (int b = seed + 1; b < group.Count; b++)
        {
            if (visited[b]) continue;
            int ib = group[b];
            if ((tangents[ib * 4 + 3] < 0f) == negA) continue;
            double d = na.Dot(normals[ib]);
            if (d >= bestDot)
            {
                bestDot = d;
                best = b;
            }
        }
        return best;
    }

    private static bool FitsCluster(List<int> clusterVerts, Vector3[] normals, Vector3 candidate)
    {
        foreach (int idx in clusterVerts)
            if (normals[idx].Dot(candidate) < SeamMaxNormalCos) return false;
        return true;
    }

    private static void ApplyWeldedNormal(List<int> cluster, Vector3 welded, Vector3[] normals, float[] tangents)
    {
        foreach (int i in cluster)
        {
            normals[i] = welded;
            var t = new Vector3(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2]);
            t -= welded * welded.Dot(t);
            if (t.LengthSquared() >= 1e-12f)
            {
                t = t.Normalized();
                tangents[i * 4] = (float)t.X;
                tangents[i * 4 + 1] = (float)t.Y;
                tangents[i * 4 + 2] = (float)t.Z;
            }
        }
    }
}
